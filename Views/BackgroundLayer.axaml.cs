using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Views;

/// <summary>
/// 大屏背景层：壁纸 / 纯色 / 自定义图片 / 当前画面 / 网页五档都在这一层里画。
///
/// 为什么单独成层：这套背景要在「开屏」和「运行中换背景」两个时机演过渡——
/// 旧画面淡出、新画面淡入；壁纸与当前画面还多一步：先给用户看一眼压暗的当前屏幕，
/// 再把「放大 + 模糊」的底图推近，让人感觉镜头从屏幕外面推进去。
/// 如果直接塞进窗口 Background，这些都没法做。
///
/// 分工：
/// - <see cref="Apply"/>：套静态值（类型、图、缩放、明暗），用于设置页预览和运行中改设置；
/// - <see cref="PlayIntroAsync"/>：开屏那一套完整过渡（压暗截图 → 背景 → 由调用方淡入组件）。
///
/// 1.4.10 修订：第 3 档不再是动态模糊，而是「当前画面」——取图时截屏、烘成固定模糊位图，
/// 配 CurrentScreenZoom（景深放大）与 CurrentScreenDim（压暗）。丙烯材质与 DWM 那两套动态实现
/// 已整套删除，本层不再有「透明/实时」分支。
///
/// 壁纸与当前画面的取图/降采样/模糊全部收口到 <see cref="WallpaperService"/>，本层只负责
/// 「按槽位取图 + 上屏 + 过渡」。改模糊半径、切背景档都不再自己解码。
/// 位图的生命周期也在这里做安全释放：先把 Image.Source 置空，再在 Background 优先级里
/// Dispose（绝不直接 Dispose 还挂在视觉树上的位图，那是 1.4.0.1 修过的空引用崩溃）。
/// </summary>
public partial class BackgroundLayer : UserControl
{
    // 过渡时长（毫秒）
    private const int FadeMs = 520;             // 旧画面 → 新画面
    private const int VeilFadeMs = 360;         // 明暗遮罩变化
    private const int IntroDimFadeMs = 280;     // 开屏：「压暗」淡入的时长
    private const double IntroDimOpacity = 0.45; // 开屏时压暗截图的程度（与原截图压暗系数一致）
    private const double IntroOverlapRatio = 0.75; // 压暗演到 75% 就开始换背景，两段动画重叠

    /// <summary>背景层圆角：全屏时 0，设置页预览时是预览卡片的圆角。</summary>
    public new CornerRadius CornerRadius
    {
        get => ClipBorder.CornerRadius;
        set => ClipBorder.CornerRadius = value;
    }

    /// <summary>
    /// 当前背景是否需要「窗口本身透明」。1.4.10 修订后只有网页背景需要：
    /// WebView2 在更下面一层窗口画，背景层自己不铺底，组件直接叠在透明层上。
    /// 壁纸/纯色/自定义图片/当前画面都是本层自己铺的本地内容，窗口透明与否不影响观感。
    /// </summary>
    public bool NeedsTransparentWindow { get; private set; }

    /// <summary>壁纸的景深放大用：挂在 TargetImage.RenderTransform 上（XAML 里不建，见 axaml 注释）。</summary>
    private readonly ScaleTransform _targetScale = new(1, 1);

    // ===== 1.4.3.0：II filter / III anime 两层的运行时状态 =====

    /// <summary>anime 层的「大小」（c）：挂在 PriorImage 的 RenderTransform 上。</summary>
    private readonly ScaleTransform _animeScale = new(1, 1);

    /// <summary>filter 层的「大小」（c）。</summary>
    private readonly ScaleTransform _filterScale = new(1, 1);

    private Bitmap? _filterBitmap;
    private string? _filterFile;
    /// <summary>filter 图片是按哪个模糊半径烘的（e）：改半径要重烘，单纯改透明度不用。</summary>
    private double _filterBlurRadius = double.NaN;
    private Bitmap? _textureBitmap;
    private string? _textureFile;

    /// <summary>filter 层的目标透明度（b）：开屏时间线从 0 拉到它，动画结束时由 CompleteIntro 落定。</summary>
    private double _filterRuntimeOpacity = 1;

    private bool _attached;
    private bool _appliedOnce;
    private bool _disposed;

    /// <summary>开屏时间线的取消令牌：中途换设置/离开视觉树时停掉旧的那一轮。</summary>
    private CancellationTokenSource? _introCts;

    /// <summary>
    /// 开屏过渡是否正在进行（从 <see cref="PlayIntroAsync"/> 起跑到 <see cref="CompleteIntro"/> 收尾）。
    /// 期间 <see cref="Apply"/> 只能更新「用什么图 / 缩放 / 遮罩」，绝不能落最终透明度、也不做起交叉淡入：
    /// 「当前画面」的截屏完成会在这段时间里再触发一次 Apply，以前那一次会把背景直接落成最终态，
    /// 观众先看到最终背景闪一下、时间线随后才从 0 重演——这就是「进入时钟先闪一帧模糊背景」的根因。
    /// </summary>
    private bool _introActive;

    /// <summary>
    /// 开屏期间收到「获取完成」触发的 Apply：先挂起，等 <see cref="CompleteIntro"/> 落到最终态后再补一次，
    /// 既不打断时间线，也不会把新图/明暗在演到一半时硬切上去。
    /// </summary>
    private bool _pendingApply;

    /// <summary>
    /// 开屏代数：每次 <see cref="PlayIntroAsync"/> 起跑、以及 PrepareForIntro / ReleaseBitmaps 都 +1。
    /// 等挂接 / 等时间线的那段 await 里可能已经被 Hide→Show 的新一轮取代：
    /// 旧轮醒过来凭代数立即退出，绝不能再去改透明度，更不能停掉新一轮的时间线。
    /// </summary>
    private int _introGeneration;

    private Bitmap? _targetBitmap;
    private Bitmap? _priorBitmap;
    private Bitmap? _fadingBitmap;

    // 「当前目标图是怎么来的」这几个值用来避免拖动滑块时重复解码/模糊整张壁纸
    private int _lastKind = -1;
    private string? _appliedImageSourceToken;
    private string? _appliedImageModeKey;
    private double _appliedBlurRadius = double.NaN;
    private string? _appliedImageFile;
    private bool _appliedIsPreview;

    // 正在请求中的那次取图：同样的来源/半径/预览标记还没回来时不要再发一次
    private string? _pendingImageToken;
    private string? _pendingImageModeKey;
    private double _pendingImageRadius = double.NaN;
    private bool _pendingImagePreview;
    private int _wallpaperRequestId;

    // 画刷缓存：拖滑块时 Apply 会被高频调用，颜色没变就不该每次 new 一个 SolidColorBrush
    private SolidColorBrush? _solidBrush;
    private string? _solidBrushHex;
    private SolidColorBrush? _veilBrush;
    private Color _veilColor = Colors.Transparent;

    // 全局事件的挂线状态（进视觉树才挂、离开就摘，见 OnAttachedToVisualTree）
    private bool _settingsHooked;

    public BackgroundLayer()
    {
        InitializeComponent();
        ClipToBounds = true;
        IsHitTestVisible = false;
        TargetImage.RenderTransform = _targetScale;
        TargetImage.RenderTransformOrigin = RelativePoint.Center;
        PriorImage.RenderTransform = _animeScale;
        PriorImage.RenderTransformOrigin = RelativePoint.Center;
        FilterImage.RenderTransform = _filterScale;
        FilterImage.RenderTransformOrigin = RelativePoint.Center;
    }

    /// <summary>
    /// 套用设置里的静态值。预览（<paramref name="isPreview"/>）下不截屏、不播动画，直接出结果。
    /// 运行中调用会做一次旧背景 → 新背景的交叉淡入。
    /// </summary>
    public void Apply(PluginSettings settings, bool isPreview)
    {
        if (_disposed) return;

        // 开屏时间线正在演：这次 Apply 只更新「用什么图、缩放多少、遮罩多深」，
        // 不打断时间线、也不落最终透明度（见字段 _introActive 的说明）。
        // 开屏入口的那次 Apply 也走这里：时间线接着从 0 开始演，而不是先亮出最终背景。
        if (_introActive)
        {
            ApplyCore(settings, isPreview, introPass: true);
            return;
        }

        // 设置一变就停掉正在进行的开屏时间线，静态值以这次 Apply 为准
        StopIntroTimeline();
        ApplyCore(settings, isPreview, introPass: false);
    }

    /// <summary>
    /// <see cref="Apply"/> 的主体。<paramref name="introPass"/> = true 表示这是开屏期间的「同步静态值」：
    /// 透明度一律留给时间线，这里一个都不写，也不做交叉淡入 / 立即落最终态。
    /// </summary>
    private void ApplyCore(PluginSettings settings, bool isPreview, bool introPass)
    {
        var kind = (BackgroundKind)settings.BackgroundKind;
        var animate = !introPass && _appliedOnce && !isPreview && _attached;
        var oldSource = TargetImage.Source as Bitmap;

        _appliedIsPreview = isPreview;

        // 先算好窗口要不要透明：后面的 ApplyXxx 只管画自己的东西。
        // 1.4.10 修订后只有网页背景需要窗口透明（背景由下层 WebView2 提供）；
        // 「当前画面」是本地模糊位图，和其它本地绘制的档一样不需要。
        NeedsTransparentWindow = kind == BackgroundKind.WebPage;

        switch (kind)
        {
            case BackgroundKind.Wallpaper:
                // 壁纸与当前画面共用同一套「位图 + 景深放大」，只是倍率范围不同
                ApplyImageBackground(settings, isPreview, Math.Clamp(settings.WallpaperZoom, 1.0, 1.6) * BaseScaleFactor(settings), kind, introPass);
                break;
            case BackgroundKind.CustomImage:
                ApplyCustomImage(settings, introPass);
                break;
            case BackgroundKind.CurrentScreen:
                ApplyImageBackground(settings, isPreview, Math.Clamp(settings.CurrentScreenZoom, 1.0, 1.8) * BaseScaleFactor(settings), kind, introPass);
                break;
            case BackgroundKind.WebPage:
                ApplyPassThrough(introPass);
                break;
            default:
                ApplySolidColor(settings, introPass);
                break;
        }

        // 1.4.3.0：三层堆叠（I base / II filter / III anime）的亮度、透明度、大小、颜色附加，
        // 以及 filter 层的来源与纹理叠加。base 的来源与过渡仍由上面那一套负责。
        ApplyLayerDecorations(settings, introPass);

        // 1.5.0：明暗统一由「图层 → 基础层 → 亮度」控制（BaseBrightness 那层薄膜），
        // 单独的「背景明暗」设置项已经删掉。这里把旧遮罩层收成透明，避免与图层亮度叠成双重压暗。
        ApplyVeil(0, animate: false);

        // 开屏期间：只同步了 Source / 缩放 / 遮罩，透明度与「旧画面 → 新画面」的过渡都归时间线，
        // 这里绝不能 FinishImmediately（否则就是那「先闪一下最终背景」）。
        if (introPass)
        {
            _lastKind = (int)kind;
            _appliedOnce = true;
            return;
        }

        var sourceChanged = !ReferenceEquals(oldSource, TargetImage.Source)
            || kind != (BackgroundKind)_lastKind;
        if (animate && oldSource is not null && sourceChanged)
            CrossFadeFrom(oldSource);
        else
            FinishImmediately();

        _lastKind = (int)kind;
        _appliedOnce = true;
    }

    /// <summary>
    /// 窗口显示之前调用：把三层背景瞬时收掉（包括上一轮留下的过渡），
    /// 再把调用方在 Show 前拍好的干净截图垫在最底下——窗口是透明窗口，
    /// 若各层全收成 0，Show 之后到时间线起跑之间（冷启动要等视觉树挂接）第一帧就是黑的。
    /// </summary>
    public void PrepareForIntro(Bitmap? priorScreenshot = null)
    {
        // 上一轮开屏可能被中途打断（Hide / 又 Show）：开屏标记与挂起的 Apply 一起作废。
        // 不在这里清的话，残留的 _introActive 会让下一轮 Apply 一直走「不落最终态」的分支，
        // 背景就会永远停在半透明。
        _introActive = false;
        _pendingApply = false;
        // 上一轮 PlayIntroAsync 可能还等在挂接循环里：作废它，避免它醒来后又起一条时间线。
        _introGeneration++;
        StopIntroTimeline();

        _wallpaperRequestId++;
        _pendingImageToken = null;

        // 上一次 Hide 时位图已经投递释放，这里把 Source 也清空：
        // 首轮布局不该再去量一张可能已经被回收的图（PlayIntroAsync 会重新 Apply 出目标画面）。
        ClearImageSource(TargetImage);
        ClearImageSource(PriorImage);
        _targetBitmap = null;
        _priorBitmap = null;
        _fadingBitmap = null;

        TargetImage.Transitions = null;
        SolidFill.Transitions = null;
        PriorImage.Transitions = null;
        IntroVeil.Transitions = null;
        TargetImage.Opacity = 0;
        SolidFill.Opacity = 0;
        IntroVeil.Opacity = 0;
        FilterGroup.Opacity = 0;

        // 首帧垫底：这张截图就是开屏的起点，直接铺上正好无缝接上时间线。
        if (priorScreenshot is not null)
        {
            _priorBitmap = priorScreenshot;
            PriorImage.Source = priorScreenshot;
            PriorImage.Opacity = 1;

            // 截图不「盖」上来，而是从稍小一圈逐渐放大铺满：窗口第一帧就摆好起始缩放，
            // 时间线接手后一路放到 1，观感是镜头推近而不是突然盖一层。
            if (Plugin.Settings is { } introSettings
                && (BackgroundKind)introSettings.BackgroundKind == BackgroundKind.CurrentScreen)
            {
                var introZoom = Math.Clamp(introSettings.CurrentScreenZoom, 1.0, 1.8) * BaseScaleFactor(introSettings);
                var shotStart = Math.Clamp(1.0 / Math.Max(1.0, introZoom), 0.7, 1.0);
                _animeScale.ScaleX = shotStart;
                _animeScale.ScaleY = shotStart;
            }
        }
        else
        {
            // 截屏失败（远程桌面、锁屏、显存不足）时也给一层不透明的背景色垫底：
            // 透明窗口若各层全透明，Show 后的第一帧仍然会露黑。
            SolidFill.Background = GetSolidBrush(Plugin.Settings?.BackgroundColor);
            SolidFill.Opacity = 1;
            PriorImage.Opacity = 0;
        }
    }

    /// <summary>
    /// 开屏第一拍的保险：把背景三层的透明度瞬时收掉（不动位图、不动目标图）。
    ///
    /// 为什么要有它：窗口 Show 之后到 <see cref="PlayIntroAsync"/> 真正起跑之间可能已经渲染过一帧
    /// （视觉树挂接、布局都是异步的），那一帧不该看到上一轮留下的「完整界面」，
    /// 否则开屏看起来就是先闪一下完整画面、再重演过渡。
    /// </summary>
    private void HideLayersForIntro()
    {
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;
        PriorImage.Transitions = null;
        IntroVeil.Transitions = null;
        TargetImage.Opacity = 0;
        SolidFill.Opacity = 0;
        // PriorImage 不清：PrepareForIntro 已经垫了干净截图（见那里的注释），
        // 清掉它等于把窗口显示后的第一帧退回黑色；没有截图时它本来就是 0。
        IntroVeil.Opacity = 0;
        FilterGroup.Opacity = 0;
    }

    /// <summary>
    /// 开屏过渡。
    /// <list type="bullet">
    /// <item>纯色 / 自定义图片：压暗截图淡出，背景同时淡入（交叉淡入）；</item>
    /// <item>壁纸 / 当前画面：先停在压暗截图上，再交叉淡入「推近 + 模糊」好的底图。</item>
    /// </list>
    /// <paramref name="onTargetReveal"/> 在「新背景开始淡入」那一刻回调，调用方用它让组件跟着淡入。
    /// <paramref name="priorScreenshot"/> 是「大屏还没出现时」的屏幕截图（调用方在 Show 窗口之前拍好）。
    /// **这里不再补拍**：Show 期间任何截图都会把大屏自己拍进去，而且第 10 条不允许窗口 Show 重新截屏。
    /// </summary>
    public async Task PlayIntroAsync(PluginSettings settings, Action? onTargetReveal,
        Bitmap? priorScreenshot = null, Action<double>? onIntroFrame = null)
    {
        if (_disposed) return;

        // 整个开屏期间（包括下面等挂接、以及 Apply 里的静态同步）都算 _introActive：
        // 期间来的 Apply 只能更新图 / 缩放，不能把透明度落成最终态。
        _introActive = true;
        _pendingApply = false;

        // 这次 await 链可能被 Hide→Show 的新一轮取代：记下代数，醒过来先验证，旧轮立即退出。
        var generation = ++_introGeneration;

        try
        {
            await PlayIntroCoreAsync(settings, generation, onTargetReveal, priorScreenshot, onIntroFrame);
        }
        catch (Exception ex)
        {
            // 开屏里任何一步抛异常都不能崩 UI 线程，也不能让背景停在 0 透明度（透明窗口会露桌面）。
            BackgroundDiagnostics.Write("intro-error", "play-intro", ex);
            if (generation == _introGeneration)
                RecoverFromFailedIntro();
        }
        finally
        {
            // 异常 / 被取代 / 提前 return：兜底把「开屏中」清掉，
            // 否则之后所有 Apply 都会走 introPass（不落最终透明度），背景永远停在透明。
            // 只有仍属于这一轮时才动状态：被取代的旧轮不能停掉新一轮的时间线。
            if (generation == _introGeneration && _introActive)
                StopIntroTimeline();
        }
    }

    /// <summary><see cref="PlayIntroAsync"/> 的主体：等挂接 → 同步静态值 → 起时间线。</summary>
    private async Task PlayIntroCoreAsync(PluginSettings settings, int generation, Action? onTargetReveal,
        Bitmap? priorScreenshot, Action<double>? onIntroFrame)
    {
        // 第一拍的保险：窗口可能已经渲染过一帧了，先把背景收干净，绝不让「完整界面」先闪一下。
        HideLayersForIntro();

        // 窗口刚 Show 时视觉树可能还没接上（_attached 要等 layout）。
        // 这里最多等约 1.5 秒：CI 冷启动 / 上课提醒那一拍 UI 线程很忙，等太短就会让这次开屏
        // 退化成「直接显示」——那正是用户反复报的「动画又丢失了」。
        for (var i = 0; i < 90 && !_attached && !_disposed; i++)
            await Task.Delay(16);

        // 等挂接的这段时间里可能已经被 Hide / 新一次 Show 取代：旧轮醒来立即退出，
        // 不能再去改透明度或启动 / 停掉时间线（那已经是新一轮的事）。
        if (generation != _introGeneration) return;

        // 只有控件真的已释放才放弃。「还没挂上视觉树」不再跳过时间线：
        // 各层透明度照样先设好、时间线照常起跑，挂上后自然从中间帧继续演；
        // 以前这里直接 FinishImmediately，等于把开屏变成「先闪一下最终背景」。
        if (_disposed) return;

        var kind = (BackgroundKind)settings.BackgroundKind;
        var speed = Math.Clamp(settings.AnimationSpeed, 0.5, 2.0);

        // 1.4.3.0：只有 base 来源 = C（截屏）才演「截屏 → 1K 重采样模糊 → 放大交叉淡入」这一整套。
        // 其它来源（A/B/D/E）只做 I/II/IV 的简单淡入：不显示截图、也不压暗。
        var screenshotIntro = kind == BackgroundKind.CurrentScreen && priorScreenshot is not null;
        var dimMs = Scaled(IntroDimFadeMs, speed);
        var fadeMs = Scaled(FadeMs, speed);
        var zoom = kind switch
        {
            BackgroundKind.Wallpaper => Math.Clamp(settings.WallpaperZoom, 1.0, 1.6) * BaseScaleFactor(settings),
            BackgroundKind.CurrentScreen => Math.Clamp(settings.CurrentScreenZoom, 1.0, 1.8) * BaseScaleFactor(settings),
            _ => BaseScaleFactor(settings),
        };

        // 先套静态值（保证目标图已经烘好），但暂时不显示。
        // 和内容层同理：上一轮留下的淡入过渡会让「设为 0」变成慢慢淡出，所以先摘掉过渡再置 0。
        // 这次 Apply 在 _introActive 下走 introPass：只把目标图 / 缩放 / 遮罩同步好，
        // 透明度留在这里手动归零，随后交给时间线。
        Apply(settings, isPreview: false);

        // 1.4.3.0：非截屏来源（A/B/D/E）没有「截图压暗」可演，直接落到最终态。
        // 以前这类档也照样跑时间线，前半段 TargetImage 还是 0 —— 观众看到的是
        // 「组件先出现 → 黑屏 → 画面才来」。现在背景立即就位，只让组件层淡入。
        if (!screenshotIntro)
        {
            PriorImage.Opacity = 0;
            IntroVeil.Opacity = 0;
            CompleteIntro(kind, zoom);
            onTargetReveal?.Invoke();
            // 背景已就位，内容层（IV）单独淡入；进度由这里驱动，组件层不再自己起定时器。
            await DriveContentFadeAsync(fadeMs, onIntroFrame);
            return;
        }

        StopIntroTimeline();
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;
        TargetImage.Opacity = 0;
        SolidFill.Opacity = 0;
        // 截图垫底在 PrepareForIntro 里已经铺好：这里再清零就是「进入黑一下」的那一帧。
        if (PriorImage.Source is null) PriorImage.Opacity = 0;

        // 壁纸 / 自定义图 / 当前画面的底色从第一帧就垫着（被截图 PriorImage 盖住，看不见），
        // 截图淡出时正好露出底色 + 目标图；纯色类型才需要让底色参与淡入。
        if (kind is BackgroundKind.Wallpaper or BackgroundKind.CustomImage or BackgroundKind.CurrentScreen)
            SolidFill.Opacity = 1;
        PriorImage.Transitions = null;
        IntroVeil.Transitions = null;
        IntroVeil.Opacity = 0;

        // 开屏遮罩之前若还有正在淡出的旧图，先收掉
        DisposeFadingFrame();

        // ① 当前屏幕截图原样垫在最底下（调用方在 Show 之前拍的干净截图）。
        //    没有就跳过截图过渡，直接显示背景 + 组件淡入。
        var shot = screenshotIntro
            ? await PrepareIntroScreenshotAsync(priorScreenshot!, settings)
            : null;
        if (shot is null)
        {
            // 没有截图（截屏失败 / 系统不支持）：**不要**直接 FinishImmediately ——
            // 那等于把开屏变成硬切。照样跑时间线：少演「截图压暗」这一段，
            // 但目标图的淡入 + 推近与内容层淡入都保留，观感仍是一次过渡。
            // 手里若还有 PrepareForIntro 垫的那张截图，就继续留着它，别退回黑屏。
            if (PriorImage.Source is null) PriorImage.Opacity = 0;
            if (kind is BackgroundKind.Wallpaper or BackgroundKind.CustomImage or BackgroundKind.CurrentScreen)
                TargetImage.Opacity = 0;
        }
        else
        {
            _priorBitmap = shot;
            PriorImage.Source = shot;
            PriorImage.Opacity = 1;
        }

        // ② 压暗与后续渲染重叠执行：压暗演到 75% 就开始换背景 / 淡入组件，
        //    两段动画叠在一起跑，总时长更短，也不会出现「压暗演完才动」的卡顿感。
        var revealAt = Math.Max(1, (int)Math.Round(dimMs * IntroOverlapRatio));
        var total = revealAt + fadeMs;

        RunIntroTimeline(kind, dimMs, revealAt, fadeMs, zoom, onTargetReveal, screenshotIntro, onIntroFrame);

        await Task.Delay(total);
    }

    /// <summary>
    /// 启动动画的截图预处理（1.4.3.0）：长边超过 1024 先重采样到 1K，再按设置里的模糊半径
    /// 生成一张模糊位图。重活全在线程池上，UI 线程只等结果 —— 大屏出现的第一拍就有东西盖着。
    /// 任何一步失败都退回原图：动画可以糊得不理想，但不能没有。
    /// </summary>
    /// <summary>
    /// 开屏截图预处理。1.4.11 起不再缩放/模糊：
    /// - 调用方已经在 Show 之前按半屏宽抓图（像素量 1/4），再缩放收益很小；
    /// - 预处理期间那段 await 会让 PriorImage 失去内容（冷启动时会看到黑帧），
    ///   而且缩放/模糊后释放原图，会和「原图已经被 PrepareForIntro 挂到 PriorImage 上」相撞
    ///   （原实现只能等替换后再释放，稍有不慎就是释放正在显示的位图）。
    /// 直接把原图交回去：首帧即截图，时间线照常压暗、推近、淡出。
    /// </summary>
    private static Task<Bitmap?> PrepareIntroScreenshotAsync(Bitmap shot, PluginSettings settings)
        => Task.FromResult<Bitmap?>(shot);

    /// <summary>
    /// 非截屏来源：背景已经就位，只把内容层（IV）从 0 淡到 1。
    /// 进度仍由背景层驱动 —— 组件层不再自己起定时器，两边不会错拍。
    /// </summary>
    private static async Task DriveContentFadeAsync(int fadeMs, Action<double>? onIntroFrame)
    {
        if (onIntroFrame is null) return;

        var total = Math.Max(16, fadeMs);
        var ease = new CubicEaseOut();
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var progress = Math.Clamp(sw.Elapsed.TotalMilliseconds / total, 0, 1);
            onIntroFrame(progress >= 1 ? 1 : ease.Ease(progress));
            if (progress >= 1) return;
            await Task.Delay(16);
        }
    }

    /// <summary>
    /// 开屏动画时间线：手写 16ms 定时器插值，不用 Transitions——
    /// 之前用 Transitions 时「压暗」在部分环境下根本不演（只看得到硬切），
    /// 改成手写后节奏完全可控，而且能把「压暗 → 换背景」这两段重叠起来。
    ///
    /// 1.4.10 修订：插值一律走 Avalonia 的缓动曲线（QuadraticEaseOut / CubicEaseOut），
    /// 不再用线性推进——线性在起跑时最陡、收尾时还在动，看起来像「先闪一下再演」；
    /// 缓动两端收敛，第一拍才是从全黑/全透明里慢慢出来。
    /// </summary>
    private void RunIntroTimeline(BackgroundKind kind, int dimMs, int revealAt, int fadeMs, double zoom,
        Action? onTargetReveal, bool screenshotIntro, Action<double>? onIntroFrame)
    {
        StopIntroTimeline();
        // StopIntroTimeline 会把 _introActive 清掉（它是「开屏被打断/放弃」的统一入口）；
        // 这是一条新时间线，从这一拍起重新算「开屏中」，一直持续到 CompleteIntro。
        _introActive = true;

        var cts = new CancellationTokenSource();
        _introCts = cts;

        // 壁纸 / 当前画面：都是「位图 + 景深放大 + 推近」的同一套演法，只是缩放倍率来源不同。
        var imageBackground = kind is BackgroundKind.Wallpaper or BackgroundKind.CurrentScreen;
        var zoomBackground = imageBackground;
        // 网页：背景层不铺任何东西，时间线只演「截图 + 压暗淡出」，露出下层网页窗口
        var passThrough = kind == BackgroundKind.WebPage;
        // f（景深比例）只在这里用：开屏时的放大倍率 = base 层的 DepthZoom。
        // 起始比最终状态再推近一点，随淡入收敛到 c 决定的大小 —— 这就是「同步放大」那一段。
        var depth = Math.Clamp((Plugin.Settings?.BaseLayer?.DepthZoom ?? 100) / 100.0, 1.0, 1.8);
        var fromZoom = zoomBackground ? Math.Max(1.0, zoom * depth) : 1.0;
        _targetScale.ScaleX = fromZoom;
        _targetScale.ScaleY = fromZoom;

        // 开屏截图（III）的「逐渐放大」：从稍小一圈收到铺满，和压暗淡出同步进行。
        var shotStart = Math.Clamp(1.0 / Math.Max(1.0, zoom), 0.7, 1.0);
        _animeScale.ScaleX = shotStart;
        _animeScale.ScaleY = shotStart;

        var dimEase = new QuadraticEaseOut();
        var fadeEase = new CubicEaseOut();

        var revealed = false;
        var total = revealAt + fadeMs;
        var sw = Stopwatch.StartNew();

        DispatcherTimer? timer = null;
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {
            // 这一拍里会调 onTargetReveal / CompleteIntro（可能间接触发 Apply），任何异常都不能
            // 从 Render 优先级冒到 UI 线程：抛出去就是整个应用崩溃。
            try
            {
                if (cts.IsCancellationRequested)
                {
                    timer?.Stop();
                    return;
                }

                var elapsed = sw.Elapsed.TotalMilliseconds;

                // 压暗淡入（QuadraticEaseOut）：0 → IntroDimOpacity
                var dimProgress = Math.Clamp(elapsed / Math.Max(1.0, dimMs), 0, 1);
                var dimOpacity = IntroDimOpacity * dimEase.Ease(dimProgress);

                if (elapsed < revealAt)
                {
                    // 非截屏来源没有截图可压暗：这一段什么都不做，等价于直接开始淡入
                    IntroVeil.Opacity = screenshotIntro ? dimOpacity : 0;
                    // 还没到换背景那一刻：内容层保持全透明，等 revealAt 之后跟着同一条曲线淡入。
                    onIntroFrame?.Invoke(0);
                    return;
                }

                // 压暗走到 75%：不再等它演完，立刻开始换背景 + 淡入组件（两段动画重叠）
                if (!revealed)
                {
                    revealed = true;
                    onTargetReveal?.Invoke();
                }

                // 背景淡入 / 推近（CubicEaseOut）：起手柔和、落点稳，不会在最后一拍还在动
                var fadeProgress = Math.Clamp((elapsed - revealAt) / Math.Max(1.0, fadeMs), 0, 1);
                var eased = fadeEase.Ease(fadeProgress);

                // 内容层（IV）：和 I/II 同一条缓动、同一段时长 —— 放大与透明度都跟着走，不会各演各的。
                onIntroFrame?.Invoke(eased);

                IntroVeil.Opacity = screenshotIntro ? dimOpacity * (1 - eased) : 0;
                PriorImage.Opacity = screenshotIntro ? 1 - eased : 0;

                // III：从小一圈放大到铺满（与淡出叠加）。
                if (screenshotIntro)
                {
                    var shotZoom = shotStart + (1 - shotStart) * eased;
                    _animeScale.ScaleX = shotZoom;
                    _animeScale.ScaleY = shotZoom;
                }

                if (imageBackground)
                {
                    if (zoomBackground)
                    {
                        var currentZoom = fromZoom + (zoom - fromZoom) * eased;
                        _targetScale.ScaleX = currentZoom;
                        _targetScale.ScaleY = currentZoom;
                    }

                    TargetImage.Opacity = eased;
                }
                else if (!passThrough)
                {
                    SolidFill.Opacity = eased;
                }

                // filter（II）与 base（I）同一拍淡入：开屏演到换背景那一刻起，从 0 拉到目标值
                if (FilterGroup.IsVisible)
                    FilterGroup.Opacity = _filterRuntimeOpacity * eased;

                if (elapsed < total) return;

                timer?.Stop();
                if (ReferenceEquals(_introCts, cts)) _introCts = null;
                cts.Dispose();
                CompleteIntro(kind, zoom);
            }
            catch (Exception ex)
            {
                // 停表 + 落到最终态；万一 CompleteIntro 也失败，走 RecoverFromFailedIntro 保证不是全透明背景。
                BackgroundDiagnostics.Write("intro-error", "timeline-tick", ex);
                timer?.Stop();
                if (ReferenceEquals(_introCts, cts)) _introCts = null;
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
                try
                {
                    CompleteIntro(kind, zoom);
                }
                catch (Exception completeEx)
                {
                    BackgroundDiagnostics.Write("intro-error", "complete-intro", completeEx);
                    RecoverFromFailedIntro();
                }
            }
        });

        timer.Start();
    }

    /// <summary>开屏时间线落到最终状态，并释放垫底的截图。</summary>
    private void CompleteIntro(BackgroundKind kind, double zoom)
    {
        PriorImage.Transitions = null;
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;
        IntroVeil.Transitions = null;

        // 截图先摘引用再释放：渲染线程可能还在读这一帧，在 Background 优先级里 Dispose 才安全
        ClearImageSource(PriorImage);
        _priorBitmap = null;
        IntroVeil.Opacity = 0;

        // 底色（SolidFill）对壁纸/自定义图/当前画面/纯色都是「垫满整窗」的底：
        // 窗口本身是透明的，留白和位图还没解出来的瞬间都应该看到设置里的背景色，
        // 而不是透出桌面。只有网页类型才完全不铺（交给下层窗口画）。
        var passThrough = kind == BackgroundKind.WebPage;
        TargetImage.Opacity = kind == BackgroundKind.SolidColor || passThrough ? 0 : 1;
        SolidFill.Opacity = passThrough ? 0 : 1;
        var finalZoom = kind is BackgroundKind.Wallpaper or BackgroundKind.CurrentScreen ? zoom : 1;
        _targetScale.ScaleX = finalZoom;
        _targetScale.ScaleY = finalZoom;

        FilterGroup.Opacity = FilterGroup.IsVisible ? _filterRuntimeOpacity : 0;

        // 时间线已落到最终态，开屏到此结束。中途被挂起的那次 Apply（典型是「获取」完成）
        // 现在补上：让目标图 / 明暗与最新设置一致，又不会在演到一半时把背景直接亮成最终态。
        _introActive = false;
        if (_pendingApply)
        {
            _pendingApply = false;
            if (Plugin.Settings is { } settings)
                Apply(settings, _appliedIsPreview);
        }
    }

    private void StopIntroTimeline()
    {
        // 凡是走到「开屏被放弃/被打断」的路径都从这里过：标记必须一起清掉，
        // 否则后面的 Apply 会永远走 introPass（不落最终透明度），背景停在半透明。
        // 挂起的 Apply 也一并作废：这一轮没演完就结束了，下次开屏（PrepareForIntro）会重新同步，
        // 留到下一次 CompleteIntro 再补反而会用旧设置。 
        _introActive = false;
        _pendingApply = false;

        var cts = _introCts;
        _introCts = null;
        if (cts is null) return;
        cts.Cancel();
        cts.Dispose();
    }

    /// <summary>
    /// 开屏失败兜底：背景层绝不能在开屏出错后停在 0 透明度。
    /// 窗口是透明的，各层都透就等于把桌面 / 壁纸直接露在大屏上；宁可硬切到最终背景。
    /// </summary>
    private void RecoverFromFailedIntro()
    {
        // 先清标记与时间线：不然后面所有 Apply 都走 introPass，永远不落最终透明度。
        StopIntroTimeline();

        try
        {
            PriorImage.Transitions = null;
            TargetImage.Transitions = null;
            SolidFill.Transitions = null;
            IntroVeil.Transitions = null;

            ClearImageSource(PriorImage);
            _priorBitmap = null;
            IntroVeil.Opacity = 0;

            // 时间线没有正常演完：按当前背景档直接把最终可见状态摆好。
            var kind = Plugin.Settings is { } settings
                ? (BackgroundKind)settings.BackgroundKind
                : BackgroundKind.SolidColor;
            var passThrough = kind == BackgroundKind.WebPage;
            TargetImage.Opacity = kind == BackgroundKind.SolidColor || passThrough
                ? 0
                : (_targetBitmap is not null ? 1 : 0);
            SolidFill.Opacity = passThrough ? 0 : 1;
        }
        catch
        {
            // 兜底本身失败（控件正在拆）也只能吞掉：已经不在开屏状态，后续 Apply 会再修正。
        }
    }

    /// <summary>把基准时长按用户设定的动画速率换算成实际毫秒（速率越大越快）。</summary>
    private static int Scaled(int baseMs, double speed)
        => Math.Max(16, (int)Math.Round(baseMs / Math.Clamp(speed, 0.5, 2.0)));

    /// <summary>
    /// 壁纸 / 当前画面：从 <see cref="WallpaperService"/> 取「最终使用图」——壁纸是已按当前模糊半径
    /// 烘好的壁纸；当前画面是获取时截下的固定图，同样在这里按半径烘。
    /// 只有来源代数、背景档、模糊半径、预览标记都没变时才复用手里那张，否则重新要一张。
    /// </summary>
    private void ApplyImageBackground(PluginSettings settings, bool isPreview, double zoom, BackgroundKind kind,
        bool introPass)
    {
        var token = WallpaperService.SnapshotToken;
        var radius = settings.WallpaperBlurRadius;
        var modeKey = ((int)kind).ToString();

        var reusable = _targetBitmap is not null
            && string.Equals(token, _appliedImageSourceToken, StringComparison.Ordinal)
            && string.Equals(modeKey, _appliedImageModeKey, StringComparison.Ordinal)
            && Math.Abs(radius - _appliedBlurRadius) < 0.01
            && _appliedIsPreview == isPreview;

        var pending = string.Equals(token, _pendingImageToken, StringComparison.Ordinal)
            && string.Equals(modeKey, _pendingImageModeKey, StringComparison.Ordinal)
            && Math.Abs(radius - _pendingImageRadius) < 0.01
            && _pendingImagePreview == isPreview;

        if (!reusable && !pending)
            _ = LoadImageBackgroundAsync(settings, isPreview, token, modeKey, radius, (int)kind);

        ApplyImagePresentation(settings, zoom, introPass);
    }

    /// <summary>
    /// 异步取图（模糊在线程池里做）。用递增的请求号丢弃过期结果：
    /// 用户快速拖半径/切档时只认最后一次，迟到的图直接释放，不会盖住新背景。
    /// </summary>
    private async Task LoadImageBackgroundAsync(PluginSettings settings, bool isPreview, string token,
        string modeKey, double radius, int kind)
    {
        var requestId = ++_wallpaperRequestId;
        _pendingImageToken = token;
        _pendingImageModeKey = modeKey;
        _pendingImageRadius = radius;
        _pendingImagePreview = isPreview;

        Bitmap? bitmap;
        try
        {
            bitmap = isPreview
                ? await WallpaperService.PreparePreviewAsync(settings)
                : await WallpaperService.PrepareForDisplayAsync(settings);
        }
        catch
        {
            bitmap = null;
        }

        if (requestId != _wallpaperRequestId || _disposed)
        {
            // 请求已过期：图没人要了，同样先摘引用再释放（这里还没上屏，直接丢即可）
            DisposeBitmapLater(bitmap);
            return;
        }

        _pendingImageToken = null;

        if (bitmap is null)
        {
            // 取图失败（还没获取完 / 解码失败）：退回纯色底，至少不是一片黑
            if (Plugin.Settings is { } fallback) ApplySolidColor(fallback, _introActive);
            return;
        }

        ReplaceTarget(bitmap);
        _appliedImageSourceToken = token;
        _appliedImageModeKey = modeKey;
        _appliedBlurRadius = radius;
        _appliedImageFile = null;
        _lastKind = kind;

        // 开屏过渡正在演的时候别动透明度和垫底截图：时间线正在控制 TargetImage.Opacity，
        // PriorImage 里是调用方在 Show 之前拍的干净截图（提前置 0/释放会把开屏演成硬切）。
        // 除了 _introCts，还要看 _introActive：等挂接 / 时间线起跑之前的窗口里 _introCts 还是 null。
        if (!_introActive && _introCts is null)
        {
            TargetImage.Opacity = 1;

            // 异步换图不做淡入：上一帧只是过渡用的旧画面，立即断引用并投递释放
            PriorImage.Opacity = 0;
            DisposeFadingFrame();
        }
    }

    /// <summary>
    /// 套用壁纸/当前画面的呈现方式：底色垫底 + 铺满 + 景深缩放（zoom 由 WallpaperZoom / CurrentScreenZoom 传入）。
    /// </summary>
    private void ApplyImagePresentation(PluginSettings settings, double zoom, bool introPass)
    {
        _targetScale.ScaleX = zoom;
        _targetScale.ScaleY = zoom;
        TargetImage.Stretch = Stretch.UniformToFill;
        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);

        // 开屏时间线期间透明度全归时间线，这里一个都不写：
        // 初始 Apply 时时间线还没起跑（_introCts 还是 null），照常写 1 就会先亮一帧最终背景。
        if (introPass) return;

        SolidFill.Opacity = 1;

        // 开屏时间线会自己控制 TargetImage.Opacity，这里只在没演过渡时才直接显示
        if (_introCts is null)
            TargetImage.Opacity = _targetBitmap is not null ? 1 : 0;
    }

    /// <summary>自定义图片：按设置里的填充方式显示；文件缺失时退回纯色底。逻辑与 1.4.0.0 一致。</summary>
    private void ApplyCustomImage(PluginSettings settings, bool introPass)
    {
        _wallpaperRequestId++;
        _pendingImageToken = null;
        _appliedImageSourceToken = null;
        _appliedImageModeKey = null;
        _appliedBlurRadius = double.NaN;

        var fileChanged = !string.Equals(settings.BackgroundImageFile, _appliedImageFile,
            StringComparison.OrdinalIgnoreCase);
        var reusable = _targetBitmap is not null
            && _lastKind == (int)BackgroundKind.CustomImage
            && !fileChanged;

        if (!reusable)
        {
            var path = BackgroundImageStore.ResolvePath(settings.BackgroundImageFile);
            Bitmap? bitmap = null;
            if (!string.IsNullOrWhiteSpace(path))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    bitmap = Bitmap.DecodeToWidth(stream, GetScreenPixelWidth(),
                        BitmapInterpolationMode.HighQuality);
                }
                catch
                {
                    bitmap = null;
                }
            }

            if (bitmap is null)
            {
                ApplySolidColor(settings, introPass);
                return;
            }

            ReplaceTarget(bitmap);
            _appliedImageFile = settings.BackgroundImageFile;
        }

        // 自定义图片也吃 base 的「大小」（c），景深放大仍只对壁纸/当前画面有意义
        _targetScale.ScaleX = BaseScaleFactor(settings);
        _targetScale.ScaleY = BaseScaleFactor(settings);
        TargetImage.Stretch = settings.BackgroundImageStretch switch
        {
            1 => Stretch.Uniform,       // 完整显示（留白）
            2 => Stretch.Fill,          // 拉伸
            _ => Stretch.UniformToFill, // 铺满裁切
        };
        // 「完整显示」会留出左右/上下空白：窗口透明时露出的应该是设置的背景色
        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);
        if (introPass) return;   // 开屏期间透明度归时间线，这里一个都不写

        SolidFill.Opacity = 1;
        TargetImage.Opacity = 1;
    }

    /// <summary>纯色背景：一条底色，颜色取设置里的 BackgroundColor。</summary>
    private void ApplySolidColor(PluginSettings settings, bool introPass)
    {
        _wallpaperRequestId++;
        _pendingImageToken = null;
        _appliedImageSourceToken = null;
        _appliedImageModeKey = null;
        _appliedBlurRadius = double.NaN;

        ReplaceTarget(null);
        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);
        if (!introPass)
        {
            // 开屏期间透明度归时间线：纯色底由时间线从 0 淡到 1
            TargetImage.Opacity = 0;
            SolidFill.Opacity = 1;
        }

        _targetScale.ScaleX = 1;
        _targetScale.ScaleY = 1;
        _appliedImageFile = null;
    }

    /// <summary>
    /// 网页背景：背景层自己什么都不画。窗口保持透明，画面由下层 WebView2 窗口提供。
    ///
    /// 这里必须把之前烘好的整屏位图放掉并让在途的壁纸取图作废：
    /// 否则切到网页背景后，一次迟到的取图结果会突然把网页盖掉。
    /// </summary>
    private void ApplyPassThrough(bool introPass)
    {
        _wallpaperRequestId++;
        _pendingImageToken = null;
        _appliedImageSourceToken = null;
        _appliedImageModeKey = null;
        _appliedBlurRadius = double.NaN;
        _appliedImageFile = null;

        ReplaceTarget(null);
        DisposeFadingFrame();
        if (!introPass)
        {
            SolidFill.Opacity = 0;
            TargetImage.Opacity = 0;
        }

        _targetScale.ScaleX = 1;
        _targetScale.ScaleY = 1;
    }

    // ===== 1.4.3.0：三层背景的装饰（亮度 / 透明度 / 大小 / 颜色附加）与 filter 层渲染 =====

    /// <summary>base 的大小倍率（c）：叠加在壁纸 / 当前画面原有的景深放大之上。</summary>
    private static double BaseScaleFactor(PluginSettings settings)
        => Math.Clamp((settings.BaseLayer?.Scale ?? 100) / 100.0, 0.5, 2.0);

    /// <summary>
    /// 套三层（I base / II filter / III anime）的 a~d：
    /// b 透明度作用在整组上（组内还有动画控制的图层透明度，两者相乘，正是方案要的「设置值 × 运行时值」）；
    /// a 亮度用一层白/黑薄膜等效；d 颜色附加是一层带强度的纯色；c 大小挂在各自的 ScaleTransform 上。
    /// f 景深比例**不在这里用**：它只喂给开屏动画的放大倍率。
    /// </summary>
    private void ApplyLayerDecorations(PluginSettings settings, bool introPass)
    {
        var baseLayer = settings.BaseLayer;
        if (baseLayer is not null)
        {
            BaseGroup.Opacity = baseLayer.Opacity / 100.0;
            ApplyBrightnessOverlay(BaseBrightness, baseLayer.Brightness);
            ApplyTintOverlay(BaseTint, baseLayer.TintColor, baseLayer.TintStrength);
        }

        // anime 只套用户给的样式：显隐与内部透明度由开屏时间线控制
        var anime = settings.AnimeLayer;
        if (anime is not null)
        {
            AnimeGroup.Opacity = anime.Opacity / 100.0;
            ApplyBrightnessOverlay(AnimeBrightness, anime.Brightness);
            ApplyTintOverlay(AnimeTint, anime.TintColor, anime.TintStrength);
            // 开屏期间 III 的大小由时间线控制（截图从小逐渐放大），这里不能覆盖 ——
            // 否则 Apply 会把截图先拉回 1 倍再被时间线缩小，观感就是「闪一下再放大」。
            if (!introPass)
            {
                var animeScale = Math.Clamp(anime.Scale / 100.0, 0.5, 2.0);
                _animeScale.ScaleX = animeScale;
                _animeScale.ScaleY = animeScale;
            }
        }

        ApplyFilterLayer(settings, introPass);
    }

    /// <summary>
    /// filter 层：来源 B（图片）或 A（颜色），再叠一层可选的纹理（来源 B）。
    /// 没开时整组隐藏，不占解码与渲染成本。
    /// </summary>
    private void ApplyFilterLayer(PluginSettings settings, bool introPass)
    {
        var layer = settings.FilterLayer;
        if (layer is null || !layer.Enabled)
        {
            FilterGroup.IsVisible = false;
            FilterGroup.Opacity = 0;
            return;
        }

        FilterGroup.IsVisible = true;
        _filterRuntimeOpacity = Math.Clamp(layer.Opacity / 100.0, 0, 1);
        // 开屏那段由时间线从 0 拉到目标值，这里先归零；运行中直接落到目标值
        FilterGroup.Opacity = introPass ? 0 : _filterRuntimeOpacity;

        var scale = Math.Clamp(layer.Scale / 100.0, 0.5, 2.0);
        _filterScale.ScaleX = scale;
        _filterScale.ScaleY = scale;

        ApplyBrightnessOverlay(FilterBrightness, layer.Brightness);
        ApplyTintOverlay(FilterTint, layer.TintColor, layer.TintStrength);

        if ((BackdropSourceKind)layer.SourceKind == BackdropSourceKind.SolidColor)
        {
            FilterColor.Background = GetSolidBrush(layer.Color);
            FilterColor.Opacity = 1;
            ClearImageSource(FilterImage);
            _filterBitmap = null;
            _filterFile = null;
        }
        else
        {
            FilterColor.Opacity = 0;
            EnsureFilterBitmap(layer);
        }

        EnsureTextureBitmap(layer.TextureFile, layer.TextureOpacity);
    }

    /// <summary>
    /// 滤镜底图：文件 = <see cref="BackdropLayerSettings.ImageFile"/>，模糊半径 = e。
    /// 文件没变就复用位图；换了文件或半径才重新解码 / 重烘（模糊与壁纸同一套 CPU StackBlur）。
    /// </summary>
    private void EnsureFilterBitmap(BackdropLayerSettings layer)
    {
        var file = layer.ImageFile;
        var radius = Math.Clamp(layer.BlurRadius, 0, 64);
        if (string.Equals(file, _filterFile, StringComparison.OrdinalIgnoreCase)
            && Math.Abs(radius - _filterBlurRadius) < 0.5
            && (string.IsNullOrWhiteSpace(file) || _filterBitmap is not null))
            return;

        _filterFile = file;
        _filterBlurRadius = radius;
        ClearImageSource(FilterImage);
        var decoded = DecodeBackdropFile(file);
        _filterBitmap = decoded;
        if (decoded is not null && radius >= 0.5)
        {
            // 模糊出来的是新位图：原图只在这里用一次，烘完立刻释放，避免切层时累积。
            var blurred = ImageBlur.Blur(decoded, radius);
            if (blurred is not null)
            {
                _filterBitmap = blurred;
                decoded.Dispose();
            }
        }
        FilterImage.Source = _filterBitmap;
        FilterImage.Opacity = _filterBitmap is null ? 0 : 1;
    }

    /// <summary>纹理叠加：只改透明度时不重新解码，换图才解码一次。</summary>
    private void EnsureTextureBitmap(string? file, double opacity)
    {
        if (!string.Equals(file, _textureFile, StringComparison.OrdinalIgnoreCase))
        {
            _textureFile = file;
            ClearImageSource(FilterTexture);
            _textureBitmap = DecodeBackdropFile(file);
            FilterTexture.Source = _textureBitmap;
        }

        FilterTexture.Opacity = _textureBitmap is null
            ? 0
            : Math.Clamp(opacity / 100.0, 0, 1);
    }

    /// <summary>按屏宽解码一张背景文件；路径为空 / 文件缺失 / 解码失败都返回 null，绝不让背景起不来。</summary>
    private Bitmap? DecodeBackdropFile(string? file)
    {
        var path = BackgroundImageStore.ResolvePath(file);
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            using var stream = File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, GetScreenPixelWidth(), BitmapInterpolationMode.HighQuality);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>a 亮度：负值压暗、正值提亮。0 时整层透明不收任何渲染成本。</summary>
    private static void ApplyBrightnessOverlay(Border overlay, double brightness)
    {
        if (Math.Abs(brightness) < 0.5)
        {
            overlay.Opacity = 0;
            overlay.Background = null;
            return;
        }

        var dark = brightness < 0;
        var strength = dark
            ? Math.Min(0.85, -brightness / 100.0 * 0.85)
            : Math.Min(0.55, brightness / 100.0 * 0.55);

        overlay.Background = new SolidColorBrush(dark ? Colors.Black : Colors.White);
        overlay.Opacity = strength;
    }

    /// <summary>d 颜色附加：纯色薄膜，强度 = TintStrength/100。空色 / 0 强度时整层透明。</summary>
    private static void ApplyTintOverlay(Border overlay, string? hex, double strength)
    {
        var color = ParseColorOrDefault(hex, Colors.Transparent);
        if (color.A == 0 || strength < 0.5)
        {
            overlay.Opacity = 0;
            overlay.Background = null;
            return;
        }

        overlay.Background = new SolidColorBrush(color);
        overlay.Opacity = Math.Clamp(strength / 100.0, 0, 1);
    }

    /// <summary>
    /// 明暗遮罩：负值压暗、正值提亮；0 = 完全透明。
    /// 壁纸等档用 BackgroundDim，当前画面用 CurrentScreenDim（两套参数互不影响，见 Apply）。
    /// </summary>
    private void ApplyVeil(double dim, bool animate)
    {
        var (color, opacity) = dim switch
        {
            < -0.5 => (Colors.Black, Math.Min(0.85, -dim / 100.0 * 0.85)),
            > 0.5 => (Colors.White, Math.Min(0.55, dim / 100.0 * 0.55)),
            _ => (Colors.Transparent, 0.0),
        };
        Veil.Background = GetVeilBrush(color);
        if (animate) SetFade(Veil, VeilFadeMs);
        Veil.Opacity = opacity;
    }

    /// <summary>
    /// 换目标图：上一张挪到 PriorImage，留作交叉淡入的「旧画面」。
    /// 置换时**不** Dispose 旧图：它刚交给 PriorImage，还可能被渲染线程读（见 DisposeBitmapLater）。
    /// </summary>
    private void ReplaceTarget(Bitmap? next)
    {
        var previous = _targetBitmap;
        if (ReferenceEquals(previous, next))
        {
            TargetImage.Source = next;
            return;
        }

        if (previous is not null)
        {
            if (_introActive)
            {
                // 开屏期间 PriorImage 里垫着调用方在 Show 前拍的干净截图，是时间线的起点：
                // 这里绝不能把上一张目标图挪进去（会顶掉截图、画面跳一下）。
                // 上一张目标图可能还被渲染线程读，投递释放即可。
                DisposeBitmapLater(previous);
            }
            else
            {
                // 先把上一轮正在淡出的旧帧收掉，再把 previous 挪到 PriorImage
                DisposeFadingFrame();
                if (!ReferenceEquals(PriorImage.Source, previous)) ClearImageSource(PriorImage);
                _fadingBitmap = previous;
                PriorImage.Source = previous;
                PriorImage.Opacity = 1;
            }
        }

        TargetImage.Source = next;
        _targetBitmap = next;
    }

    private void CrossFadeFrom(IImage oldSource)
    {
        if (ReferenceEquals(oldSource, TargetImage.Source))
        {
            // 目标图其实没换（只是背景档变了）：没有可淡入的对象，直接落最终状态
            FinishImmediately();
            return;
        }

        if (oldSource is Bitmap bitmap)
        {
            if (_fadingBitmap is not null && !ReferenceEquals(_fadingBitmap, bitmap)) DisposeFadingFrame();
            _fadingBitmap = bitmap;
        }

        if (!ReferenceEquals(PriorImage.Source, oldSource)) ClearImageSource(PriorImage);

        PriorImage.Source = oldSource;
        PriorImage.Opacity = 1;
        SetFade(PriorImage, FadeMs);
        SetFade(TargetImage, FadeMs);
        SetFade(SolidFill, FadeMs);
        PriorImage.Opacity = 0;
        _ = DisposeAfterFadeAsync(FadeMs + 60);
    }

    private async Task DisposeAfterFadeAsync(int ms)
    {
        try
        {
            await Task.Delay(ms);
        }
        catch
        {
            // 忽略取消/关闭时的异常
        }

        if (_disposed) return;
        DisposeFadingFrame();
    }

    /// <summary>
    /// 释放正在淡出的旧帧：先把 PriorImage.Source 摘掉，再在 Background 优先级里 Dispose
    /// （渲染优先级高于 Background，这个回调一定落在下一帧渲染之后）。
    /// </summary>
    private void DisposeFadingFrame()
    {
        var fading = _fadingBitmap;
        if (fading is null) return;

        _fadingBitmap = null;
        if (ReferenceEquals(PriorImage.Source, fading)) PriorImage.Source = null;
        DisposeBitmapLater(fading);
    }

    /// <summary>立即落到最终状态（无动画），并释放上一帧的旧画面。</summary>
    private void FinishImmediately()
    {
        PriorImage.Transitions = null;
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;
        Veil.Transitions = null;
        IntroVeil.Transitions = null;

        var prior = PriorImage.Source;
        if (prior is not null) ClearImageSource(PriorImage);

        // _fadingBitmap 正常就是 PriorImage 当前那张；极端时序下两者可能不同，分开释放
        var fading = _fadingBitmap;
        _fadingBitmap = null;
        if (fading is not null && !ReferenceEquals(fading, prior)) DisposeBitmapLater(fading);

        PriorImage.Opacity = 0;
        IntroVeil.Opacity = 0;
        FilterGroup.Opacity = FilterGroup.IsVisible ? _filterRuntimeOpacity : 0;
    }

    /// <summary>清空 Image.Source 并把旧位图投递释放（绝不在仍被引用时 Dispose）。</summary>
    private static void ClearImageSource(Image image)
    {
        var source = image.Source;
        image.Source = null;
        DisposeBitmapLater(source);
    }

    private static void DisposeBitmapLater(IImage? image)
    {
        if (image is not IDisposable disposable) return;

        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                try { disposable.Dispose(); } catch { }
            }, DispatcherPriority.Background);
        }
        catch
        {
            // 没有 UI 线程（极端关闭路径）：直接释放，异常吞掉
            try { disposable.Dispose(); } catch { }
        }
    }

    private static void SetFade(Control control, int ms)
        => control.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(ms),
                Easing = new CubicEaseOut(),
            },
        };

    /// <summary>屏幕物理宽度（拿不到时给 1920 兜底）。</summary>
    private int GetScreenPixelWidth()
    {
        var top = TopLevel.GetTopLevel(this);
        var screen = top?.Screens?.Primary;
        if (screen is not null && screen.Bounds.Width > 0)
        {
            // 1.4.3.0：解码宽度上限 2560。背景图最终要么被模糊、要么被放大铺满，
            // 4K 屏上按 3840 解码等于多占一倍内存（3840×2160 一张 33MB），视觉上却看不出来。
            var width = (int)Math.Round(screen.Bounds.Width * screen.Scaling);
            return Math.Clamp(width, 640, 2560);
        }
        return 1920;
    }

    /// <summary>取纯色底画刷：颜色没变就复用，避免拖动滑块时每次 Apply 都新建画刷。</summary>
    private SolidColorBrush GetSolidBrush(string? hex)
    {
        if (_solidBrush is not null && string.Equals(hex, _solidBrushHex, StringComparison.Ordinal))
            return _solidBrush;

        _solidBrushHex = hex;
        _solidBrush = new SolidColorBrush(ParseColorOrDefault(hex, Colors.Black));
        return _solidBrush;
    }

    /// <summary>取明暗遮罩画刷：按颜色复用，透明度变化只改 Opacity，不重建画刷。</summary>
    private SolidColorBrush GetVeilBrush(Color color)
    {
        if (_veilBrush is not null && _veilColor == color) return _veilBrush;
        _veilColor = color;
        _veilBrush = new SolidColorBrush(color);
        return _veilBrush;
    }

    private static Color ParseColorOrDefault(string? hex, Color fallback)
    {
        try { return string.IsNullOrWhiteSpace(hex) ? fallback : Color.Parse(hex); }
        catch { return fallback; }
    }

    // ===== 生命周期与全局事件 =====

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        // 窗口 Hide 再 Show 时是同一棵视觉树重新挂回来：把「已释放」复位，
        // 否则 Apply/PlayIntro 会在第一行就 return，背景再也不刷新。
        _disposed = false;
        HookSignals();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        UnhookSignals();
        ReleaseBitmaps();
        // 真正离开视觉树才算「这次会话结束」；窗口只是 Hide（没有脱离可视树）时不能置这个标记，
        // 否则下次显示时 OnAttachedToVisualTree 不会再触发，Apply/PlayIntro 会一直 early-return。
        _disposed = true;
    }

    private void HookSignals()
    {
        if (!_settingsHooked && Plugin.Settings is { } settings)
        {
            settings.PropertyChanged += OnSettingsChanged;
            _settingsHooked = true;
        }

        WallpaperService.SnapshotChanged -= OnWallpaperSnapshotChanged;
        WallpaperService.SnapshotChanged += OnWallpaperSnapshotChanged;
    }

    private void UnhookSignals()
    {
        if (_settingsHooked && Plugin.Settings is { } settings)
            settings.PropertyChanged -= OnSettingsChanged;
        _settingsHooked = false;

        WallpaperService.SnapshotChanged -= OnWallpaperSnapshotChanged;
    }

    /// <summary>
    /// 「当前画面」的景深放大 / 压暗不在 ClockSurface 的监听列表里，由本层自己接住：
    /// 这两项只影响显示（缩放倍率、遮罩透明度），重跑一次 Apply 即可，不会重新截屏。
    /// </summary>
    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if ((e.PropertyName is nameof(PluginSettings.CurrentScreenZoom)
                or nameof(PluginSettings.CurrentScreenDim))
            && Plugin.Settings is { } settings)
        {
            Dispatcher.UIThread.Post(() => Apply(settings, _appliedIsPreview), DispatcherPriority.Background);
        }
    }

    /// <summary>一次新的「获取」完成：大屏/预览都用新图重来一遍（旧图会在替换时安全释放）。</summary>
    private void OnWallpaperSnapshotChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_appliedOnce || Plugin.Settings is not { } settings) return;

        // 「获取」完成通常正好撞在开屏中途：这时不能立刻重套——时间线正在控制透明度，
        // 一旦把新图 / 明暗落成最终态，观众就会先看到最终背景闪一下、时间线再从头演。
        // 先挂起，等 CompleteIntro 落到最终态后再补这一次 Apply。
        if (_introActive)
        {
            _pendingApply = true;
            // 同步更新「用哪张图」：Apply 在 _introActive 下走 introPass，只换 Source / 缩放，
            // 不碰透明度，时间线照旧在演；最终态等 CompleteIntro 再用 _pendingApply 补一次。
            // 这样新图能在开屏中途就开始淡入，而不是等开屏演完才硬切出来。
            Apply(settings, _appliedIsPreview);
            return;
        }

        Apply(settings, _appliedIsPreview);
    }

    /// <summary>
    /// 把整屏位图释放掉（大屏隐藏/关闭都不该占着几十 MB）。
    /// 先摘 Image.Source，再在 Background 优先级里 Dispose；只释放资源，**不**把对象标记成已释放：
    /// 窗口 Hide 不脱离可视树，之后还要接着用。
    /// </summary>
    public void ReleaseBitmaps()
    {
        // 窗口隐藏 / 离开视觉树 = 这一轮开屏彻底结束：标记与挂起的 Apply 一起清掉，
        // 下次 Show 的 PrepareForIntro 才能从干净状态开始。
        _introActive = false;
        _pendingApply = false;
        _introGeneration++;
        StopIntroTimeline();
        _wallpaperRequestId++;
        _pendingImageToken = null;

        ClearImageSource(TargetImage);
        ClearImageSource(PriorImage);
        ClearImageSource(FilterImage);
        ClearImageSource(FilterTexture);
        _targetBitmap = null;
        _priorBitmap = null;
        _fadingBitmap = null;
        _filterBitmap = null;
        _textureBitmap = null;
        _filterFile = null;
        _textureFile = null;

        // 窗口关掉/隐藏后没有人再需要整屏背景图：把模糊成品降级成弱引用，
        // 让 GC 能真正收回内存；获取结果的主副本保留（再次显示时不用重新获取壁纸）。
        WallpaperCacheService.TrimMemoryCache();
    }
}
