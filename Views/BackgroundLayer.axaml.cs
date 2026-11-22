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
/// 大屏背景层：壁纸 / 纯色 / 自定义图片 / 原生模糊（实时或静态）/ 网页五档都在这一层里画。
///
/// 为什么单独成层：这套背景要在「开屏」和「运行中换背景」两个时机演过渡——
/// 旧画面淡出、新画面淡入；壁纸类型还多一步：先给用户看一眼压暗的当前屏幕，
/// 再过渡到「放大 + 模糊」的壁纸，让人感觉镜头从屏幕外面推了进去。
/// 如果直接塞进窗口 Background，这些都没法做。
///
/// 分工：
/// - <see cref="Apply"/>：套静态值（类型、图、缩放、明暗），用于设置页预览和运行中改设置；
/// - <see cref="PlayIntroAsync"/>：开屏那一套完整过渡（压暗截图 → 背景 → 由调用方淡入组件）。
///
/// 1.4.10 起壁纸的取图/降采样/模糊全部收口到 <see cref="WallpaperService"/>，本层只负责
/// 「按槽位取图 + 上屏 + 过渡」。改模糊半径、切背景档都不再自己解码壁纸。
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
        set
        {
            ClipBorder.CornerRadius = value;
            AcrylicLayer.CornerRadius = value;
        }
    }

    /// <summary>
    /// 当前背景是否需要「窗口本身透明」。实时模糊（丙烯/DWM 在窗口背后画）与网页背景
    /// （WebView2 在更下面一层窗口画）都要求大屏窗口不自己铺底色，组件直接叠在透明层上。
    /// 静态模糊不需要透明：位图由本层铺，窗口透明与否都不影响观感。
    /// </summary>
    public bool NeedsTransparentWindow { get; private set; }

    /// <summary>壁纸的景深放大用：挂在 TargetImage.RenderTransform 上（XAML 里不建，见 axaml 注释）。</summary>
    private readonly ScaleTransform _targetScale = new(1, 1);

    private bool _attached;
    private bool _appliedOnce;
    private bool _disposed;

    /// <summary>开屏时间线的取消令牌：中途换设置/离开视觉树时停掉旧的那一轮。</summary>
    private CancellationTokenSource? _introCts;

    private Bitmap? _targetBitmap;
    private Bitmap? _priorBitmap;
    private Bitmap? _fadingBitmap;

    // 「当前目标图是怎么来的」这几个值用来避免拖动滑块时重复解码/模糊整张壁纸
    private int _lastKind = -1;
    private int _appliedBlurMode = -1;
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

    // 丙烯材质：只建一次，背景色变了只改 TintColor，拖滑块不会反复 new
    private ExperimentalAcrylicMaterial? _acrylicMaterial;
    private Color _acrylicTint = Colors.Black;

    // 画刷缓存：拖滑块时 Apply 会被高频调用，颜色没变就不该每次 new 一个 SolidColorBrush
    private SolidColorBrush? _solidBrush;
    private string? _solidBrushHex;
    private SolidColorBrush? _veilBrush;
    private Color _veilColor = Colors.Transparent;

    // 全局事件的挂线状态（进视觉树才挂、离开就摘，见 OnAttachedToVisualTree）
    private bool _settingsHooked;
    private TopLevel? _hookedTopLevel;

    public BackgroundLayer()
    {
        InitializeComponent();
        ClipToBounds = true;
        IsHitTestVisible = false;
        TargetImage.RenderTransform = _targetScale;
        TargetImage.RenderTransformOrigin = RelativePoint.Center;

        // 丙烯材质建不出来（极端精简的渲染后端）就留空，实时模糊自动走 DWM
        _acrylicMaterial = AcrylicBackdropService.CreateMaterial("#000000");
        if (_acrylicMaterial is not null) AcrylicLayer.Material = _acrylicMaterial;
    }

    /// <summary>
    /// 套用设置里的静态值。预览（<paramref name="isPreview"/>）下不截屏、不播动画，直接出结果。
    /// 运行中调用会做一次旧背景 → 新背景的交叉淡入。
    /// </summary>
    public void Apply(PluginSettings settings, bool isPreview)
    {
        if (_disposed) return;

        // 设置一变就停掉正在进行的开屏时间线，静态值以这次 Apply 为准
        StopIntroTimeline();

        var kind = (BackgroundKind)settings.BackgroundKind;
        var blurMode = settings.BackgroundBlurMode;
        var liveBlur = kind == BackgroundKind.NativeBlur && blurMode == 0;
        var animate = _appliedOnce && !isPreview && _attached;
        var oldSource = TargetImage.Source as Bitmap;

        _appliedIsPreview = isPreview;

        // 先算好窗口要不要透明：后面的 ApplyXxx 只管画自己的东西
        NeedsTransparentWindow = kind == BackgroundKind.WebPage || liveBlur;

        switch (kind)
        {
            case BackgroundKind.Wallpaper:
                ApplyImageBackground(settings, isPreview, Math.Clamp(settings.WallpaperZoom, 1.0, 1.6),
                    isStatic: false, kind: kind);
                break;
            case BackgroundKind.CustomImage:
                ApplyCustomImage(settings);
                break;
            case BackgroundKind.NativeBlur:
                if (blurMode == 1)
                {
                    // 静态模糊：不实时糊桌面，用获取时截下的固定模糊位图铺底（zoom 固定 1）
                    ApplyImageBackground(settings, isPreview, 1.0, isStatic: true, kind);
                }
                else
                {
                    ApplyLiveBlur(settings, isPreview);
                }
                break;
            case BackgroundKind.WebPage:
                ApplyPassThrough();
                break;
            default:
                ApplySolidColor(settings);
                break;
        }

        if (!liveBlur) AcrylicLayer.IsVisible = false;

        ApplyVeil(settings.BackgroundDim, animate: animate);

        var sourceChanged = !ReferenceEquals(oldSource, TargetImage.Source)
            || kind != (BackgroundKind)_lastKind;
        if (animate && oldSource is not null && sourceChanged)
            CrossFadeFrom(oldSource);
        else
            FinishImmediately();

        _lastKind = (int)kind;
        _appliedBlurMode = blurMode;
        _appliedOnce = true;
    }

    /// <summary>
    /// 窗口显示之前调用：把三层背景都瞬时收掉（包括上一轮留下的过渡），
    /// 让第一帧只看到窗口底色，随后再由 <see cref="PlayIntroAsync"/> 从压暗截图开始演。
    /// </summary>
    public void PrepareForIntro()
    {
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
        PriorImage.Opacity = 0;
        IntroVeil.Opacity = 0;
        AcrylicLayer.IsVisible = false;
    }

    /// <summary>
    /// 开屏过渡。
    /// <list type="bullet">
    /// <item>纯色 / 自定义图片：压暗截图淡出，背景同时淡入（交叉淡入）；</item>
    /// <item>壁纸 / 静态模糊：先停在压暗截图上，再交叉淡入「放大 + 模糊」好的背景图。</item>
    /// </list>
    /// <paramref name="onTargetReveal"/> 在「新背景开始淡入」那一刻回调，调用方用它让组件跟着淡入。
    /// <paramref name="priorScreenshot"/> 是「大屏还没出现时」的屏幕截图（调用方在 Show 窗口之前拍好）。
    /// **这里不再补拍**：Show 期间任何截图都会把大屏自己拍进去，而且第 10 条不允许窗口 Show 重新截屏。
    /// </summary>
    public async Task PlayIntroAsync(PluginSettings settings, Action? onTargetReveal, Bitmap? priorScreenshot = null)
    {
        if (_disposed) return;

        // 窗口刚 Show 时视觉树可能还没接上（_attached 要等 layout），
        // 这里最多等约半秒，避免「第一次调用直接 return」导致动画被跳过。
        for (var i = 0; i < 30 && !_attached && !_disposed; i++)
            await Task.Delay(16);

        if (_disposed || !_attached) return;

        var kind = (BackgroundKind)settings.BackgroundKind;
        var speed = Math.Clamp(settings.AnimationSpeed, 0.5, 2.0);
        var dimMs = Scaled(IntroDimFadeMs, speed);
        var fadeMs = Scaled(FadeMs, speed);
        var zoom = Math.Clamp(settings.WallpaperZoom, 1.0, 1.6);

        // 先套静态值（保证目标图已经烘好），但暂时不显示。
        // 和内容层同理：上一轮留下的淡入过渡会让「设为 0」变成慢慢淡出，所以先摘掉过渡再置 0。
        Apply(settings, isPreview: false);
        StopIntroTimeline();
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;
        TargetImage.Opacity = 0;
        SolidFill.Opacity = 0;
        PriorImage.Opacity = 0;

        // 壁纸 / 自定义图 / 静态模糊的底色从第一帧就垫着（被截图 PriorImage 盖住，看不见），
        // 截图淡出时正好露出底色 + 目标图；纯色类型才需要让底色参与淡入。
        if (kind is BackgroundKind.Wallpaper or BackgroundKind.CustomImage
            || (kind == BackgroundKind.NativeBlur && settings.BackgroundBlurMode == 1))
            SolidFill.Opacity = 1;
        PriorImage.Transitions = null;
        IntroVeil.Transitions = null;
        IntroVeil.Opacity = 0;

        // 开屏遮罩之前若还有正在淡出的旧图，先收掉
        DisposeFadingFrame();

        // ① 当前屏幕截图原样垫在最底下（调用方在 Show 之前拍的干净截图）。
        //    没有就跳过截图过渡，直接显示背景 + 组件淡入。
        var shot = priorScreenshot;
        if (shot is null)
        {
            FinishImmediately();
            onTargetReveal?.Invoke();
            return;
        }

        _priorBitmap = shot;
        PriorImage.Source = shot;
        PriorImage.Opacity = 1;

        // ② 压暗与后续渲染重叠执行：压暗演到 75% 就开始换背景 / 淡入组件，
        //    两段动画叠在一起跑，总时长更短，也不会出现「压暗演完才动」的卡顿感。
        var revealAt = Math.Max(1, (int)Math.Round(dimMs * IntroOverlapRatio));
        var total = revealAt + fadeMs;

        RunIntroTimeline(kind, dimMs, revealAt, fadeMs, zoom, onTargetReveal);

        await Task.Delay(total);
    }

    /// <summary>
    /// 开屏动画时间线：手写 16ms 定时器插值，不用 Transitions——
    /// 之前用 Transitions 时「压暗」在部分环境下根本不演（只看得到硬切），
    /// 改成手写后节奏完全可控，而且能把「压暗 → 换背景」这两段重叠起来。
    /// </summary>
    private void RunIntroTimeline(BackgroundKind kind, int dimMs, int revealAt, int fadeMs, double zoom,
        Action? onTargetReveal)
    {
        StopIntroTimeline();

        var cts = new CancellationTokenSource();
        _introCts = cts;

        var wallpaper = kind == BackgroundKind.Wallpaper;
        var imageBackground = wallpaper
            || (kind == BackgroundKind.NativeBlur && _appliedBlurMode == 1);
        // 实时模糊 / 网页：背景层不铺任何东西，时间线只演「截图 + 压暗淡出」，露出下层窗口
        var passThrough = kind is BackgroundKind.NativeBlur or BackgroundKind.WebPage && !imageBackground;
        var fromZoom = wallpaper ? Math.Max(1.0, zoom - 0.15) : 1.0;
        _targetScale.ScaleX = fromZoom;
        _targetScale.ScaleY = fromZoom;

        var revealed = false;
        var total = revealAt + fadeMs;
        var sw = Stopwatch.StartNew();

        DispatcherTimer? timer = null;
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {
            if (cts.IsCancellationRequested)
            {
                timer?.Stop();
                return;
            }

            var elapsed = sw.Elapsed.TotalMilliseconds;

            // 压暗淡入（CubicEaseOut）：0 → IntroDimOpacity
            var dimProgress = Math.Clamp(elapsed / Math.Max(1.0, dimMs), 0, 1);
            var dimOpacity = IntroDimOpacity * (1 - Math.Pow(1 - dimProgress, 3));

            if (elapsed < revealAt)
            {
                IntroVeil.Opacity = dimOpacity;
                return;
            }

            // 压暗走到 75%：不再等它演完，立刻开始换背景 + 淡入组件（两段动画重叠）
            if (!revealed)
            {
                revealed = true;
                onTargetReveal?.Invoke();
            }

            var fadeProgress = Math.Clamp((elapsed - revealAt) / Math.Max(1.0, fadeMs), 0, 1);
            var eased = 1 - Math.Pow(1 - fadeProgress, 3);

            IntroVeil.Opacity = dimOpacity * (1 - eased);
            PriorImage.Opacity = 1 - eased;

            if (imageBackground)
            {
                if (wallpaper)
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

            if (elapsed < total) return;

            timer?.Stop();
            if (ReferenceEquals(_introCts, cts)) _introCts = null;
            cts.Dispose();
            CompleteIntro(kind, zoom);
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

        // 底色（SolidFill）对壁纸/自定义图/纯色都是「垫满整窗」的底：
        // 窗口本身是透明的，Fit 留白和壁纸还没解出来的瞬间都应该看到设置里的背景色，
        // 而不是透出桌面。只有实时模糊/网页类型才完全不铺（交给下层窗口画）。
        var passThrough = kind is BackgroundKind.NativeBlur or BackgroundKind.WebPage
                          && !(kind == BackgroundKind.NativeBlur && _appliedBlurMode == 1);
        TargetImage.Opacity = kind == BackgroundKind.SolidColor || passThrough ? 0 : 1;
        SolidFill.Opacity = passThrough ? 0 : 1;
        var finalZoom = kind == BackgroundKind.Wallpaper ? zoom : 1;
        _targetScale.ScaleX = finalZoom;
        _targetScale.ScaleY = finalZoom;
    }

    private void StopIntroTimeline()
    {
        var cts = _introCts;
        _introCts = null;
        if (cts is null) return;
        cts.Cancel();
        cts.Dispose();
    }

    /// <summary>把基准时长按用户设定的动画速率换算成实际毫秒（速率越大越快）。</summary>
    private static int Scaled(int baseMs, double speed)
        => Math.Max(16, (int)Math.Round(baseMs / Math.Clamp(speed, 0.5, 2.0)));

    /// <summary>
    /// 壁纸 / 静态模糊：从 <see cref="WallpaperService"/> 取「最终使用图」（已按当前模糊半径烘好）。
    /// 只有来源代数、背景档、模糊半径、预览标记都没变时才复用手里那张，否则重新要一张。
    /// </summary>
    private void ApplyImageBackground(PluginSettings settings, bool isPreview, double zoom, bool isStatic, BackgroundKind kind)
    {
        var token = WallpaperService.SnapshotToken;
        var radius = settings.WallpaperBlurRadius;
        var modeKey = (int)kind + "|" + (isStatic ? "static" : "wall");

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

        ApplyImagePresentation(settings, zoom);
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
            if (Plugin.Settings is { } fallback) ApplySolidColor(fallback);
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
        if (_introCts is null)
        {
            TargetImage.Opacity = 1;

            // 异步换图不做淡入：上一帧只是过渡用的旧画面，立即断引用并投递释放
            PriorImage.Opacity = 0;
            DisposeFadingFrame();
        }
    }

    /// <summary>套用壁纸/静态图的呈现方式：底色垫底 + 铺满 + 景深缩放（静态档 zoom 恒为 1）。</summary>
    private void ApplyImagePresentation(PluginSettings settings, double zoom)
    {
        _targetScale.ScaleX = zoom;
        _targetScale.ScaleY = zoom;
        TargetImage.Stretch = Stretch.UniformToFill;
        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);
        SolidFill.Opacity = 1;

        // 开屏时间线会自己控制 TargetImage.Opacity，这里只在没演过渡时才直接显示
        if (_introCts is null)
            TargetImage.Opacity = _targetBitmap is not null ? 1 : 0;
    }

    /// <summary>自定义图片：按设置里的填充方式显示；文件缺失时退回纯色底。逻辑与 1.4.0.0 一致。</summary>
    private void ApplyCustomImage(PluginSettings settings)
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
                ApplySolidColor(settings);
                return;
            }

            ReplaceTarget(bitmap);
            _appliedImageFile = settings.BackgroundImageFile;
        }

        _targetScale.ScaleX = 1;
        _targetScale.ScaleY = 1;
        TargetImage.Stretch = settings.BackgroundImageStretch switch
        {
            1 => Stretch.Uniform,       // 完整显示（留白）
            2 => Stretch.Fill,          // 拉伸
            _ => Stretch.UniformToFill, // 铺满裁切
        };
        // 「完整显示」会留出左右/上下空白：窗口透明时露出的应该是设置的背景色
        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);
        SolidFill.Opacity = 1;
        TargetImage.Opacity = 1;
    }

    /// <summary>纯色背景：一条底色，颜色取设置里的 BackgroundColor。</summary>
    private void ApplySolidColor(PluginSettings settings)
    {
        _wallpaperRequestId++;
        _pendingImageToken = null;
        _appliedImageSourceToken = null;
        _appliedImageModeKey = null;
        _appliedBlurRadius = double.NaN;

        ReplaceTarget(null);
        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);
        TargetImage.Opacity = 0;
        SolidFill.Opacity = 1;
        _targetScale.ScaleX = 1;
        _targetScale.ScaleY = 1;
        _appliedImageFile = null;
    }

    /// <summary>
    /// 原生模糊的实时档：背景层不铺位图。
    /// 优先显示 <see cref="ExperimentalAcrylicBorder"/>（Avalonia 合成器画丙烯，GPU）；
    /// 窗口拿不到 AcrylicBlur 透明级别时把它隐藏，由窗口侧回退到 DWM blur-behind。
    /// 设置页预览没有真实窗口可糊：用背景色垫一层近似底，至少能看出这一档的观感。
    /// </summary>
    private void ApplyLiveBlur(PluginSettings settings, bool isPreview)
    {
        _wallpaperRequestId++;
        _pendingImageToken = null;
        _appliedImageSourceToken = null;
        _appliedImageModeKey = null;
        _appliedBlurRadius = double.NaN;
        _appliedImageFile = null;

        ReplaceTarget(null);
        DisposeFadingFrame();
        TargetImage.Opacity = 0;
        SolidFill.Opacity = 0;
        _targetScale.ScaleX = 1;
        _targetScale.ScaleY = 1;

        UpdateAcrylic(settings, isPreview);
    }

    /// <summary>
    /// 窗口侧判定完丙烯/DWM 后端后调一下：只重判丙烯图层，不重演整套 Apply
    /// （全程套 Apply 会停掉开屏时间线，窗口级别变化恰好常发生在开屏那一拍）。
    /// </summary>
    public void RefreshLiveBlurBackend(PluginSettings settings)
    {
        if (_disposed || !_appliedOnce) return;
        if ((BackgroundKind)settings.BackgroundKind != BackgroundKind.NativeBlur) return;
        if (settings.BackgroundBlurMode != 0) return;
        UpdateAcrylic(settings, _appliedIsPreview);
    }

    /// <summary>按「窗口实际拿到的透明级别」决定丙烯图层露不露；材质颜色跟随背景色。</summary>
    private void UpdateAcrylic(PluginSettings settings, bool isPreview)
    {
        if (_acrylicMaterial is null)
        {
            AcrylicLayer.IsVisible = false;
            return;
        }

        var tint = ParseColorOrDefault(settings.BackgroundColor, Colors.Black);
        if (tint != _acrylicTint)
        {
            _acrylicTint = tint;
            _acrylicMaterial.TintColor = tint;
        }

        AcrylicLayer.Material = _acrylicMaterial;
        AcrylicLayer.CornerRadius = CornerRadius;
        AcrylicLayer.IsVisible = !isPreview && AcrylicBackdropService.IsAcrylicComposited(TopLevel.GetTopLevel(this));

        if (isPreview)
        {
            // 预览里没有真实窗口可糊，铺背景色当近似底（否则预览会是一块空卡片）
            SolidFill.Background = GetSolidBrush(settings.BackgroundColor);
            SolidFill.Opacity = 1;
        }
    }

    /// <summary>
    /// 网页背景：背景层自己什么都不画。窗口保持透明，画面由下层 WebView2 窗口提供。
    ///
    /// 这里必须把之前烘好的整屏位图放掉并让在途的壁纸取图作废：
    /// 否则切到网页背景后，一次迟到的取图结果会突然把网页盖掉。
    /// </summary>
    private void ApplyPassThrough()
    {
        _wallpaperRequestId++;
        _pendingImageToken = null;
        _appliedImageSourceToken = null;
        _appliedImageModeKey = null;
        _appliedBlurRadius = double.NaN;
        _appliedImageFile = null;

        ReplaceTarget(null);
        DisposeFadingFrame();
        SolidFill.Opacity = 0;
        TargetImage.Opacity = 0;
        _targetScale.ScaleX = 1;
        _targetScale.ScaleY = 1;
        AcrylicLayer.IsVisible = false;
    }

    /// <summary>明暗遮罩：BackgroundDim 负值压暗、正值提亮；0 = 完全透明。</summary>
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
            // 先把上一轮正在淡出的旧帧收掉，再把 previous 挪到 PriorImage
            DisposeFadingFrame();
            if (!ReferenceEquals(PriorImage.Source, previous)) ClearImageSource(PriorImage);
            _fadingBitmap = previous;
            PriorImage.Source = previous;
            PriorImage.Opacity = 1;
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
            return (int)Math.Round(screen.Bounds.Width * screen.Scaling);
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

        var top = TopLevel.GetTopLevel(this);
        if (top is not null && !ReferenceEquals(top, _hookedTopLevel))
        {
            if (_hookedTopLevel is not null) _hookedTopLevel.PropertyChanged -= OnTopLevelPropertyChanged;
            _hookedTopLevel = top;
            top.PropertyChanged += OnTopLevelPropertyChanged;
        }
    }

    private void UnhookSignals()
    {
        if (_settingsHooked && Plugin.Settings is { } settings)
            settings.PropertyChanged -= OnSettingsChanged;
        _settingsHooked = false;

        WallpaperService.SnapshotChanged -= OnWallpaperSnapshotChanged;

        if (_hookedTopLevel is not null)
        {
            _hookedTopLevel.PropertyChanged -= OnTopLevelPropertyChanged;
            _hookedTopLevel = null;
        }
    }

    /// <summary>背景模糊档（实时/静态）不在 ClockSurface 的监听列表里，由本层自己接住。</summary>
    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginSettings.BackgroundBlurMode) && Plugin.Settings is { } settings)
        {
            Dispatcher.UIThread.Post(() => Apply(settings, _appliedIsPreview), DispatcherPriority.Background);
        }
    }

    /// <summary>一次新的「获取」完成：大屏/预览都用新图重来一遍（旧图会在替换时安全释放）。</summary>
    private void OnWallpaperSnapshotChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_appliedOnce || Plugin.Settings is not { } settings) return;
        Apply(settings, _appliedIsPreview);
    }

    /// <summary>窗口透明级别晚一步才落定（AcrylicBlur 是平台异步给的）：变了就重新判丙烯/DWM。</summary>
    private void OnTopLevelPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != TopLevel.ActualTransparencyLevelProperty) return;
        if (Plugin.Settings is not { } settings) return;
        if ((BackgroundKind)settings.BackgroundKind != BackgroundKind.NativeBlur) return;
        if (settings.BackgroundBlurMode != 0) return;
        RefreshLiveBlurBackend(settings);
    }

    /// <summary>
    /// 把整屏位图释放掉（大屏隐藏/关闭都不该占着几十 MB）。
    /// 先摘 Image.Source，再在 Background 优先级里 Dispose；只释放资源，**不**把对象标记成已释放：
    /// 窗口 Hide 不脱离可视树，之后还要接着用。
    /// </summary>
    public void ReleaseBitmaps()
    {
        StopIntroTimeline();
        _wallpaperRequestId++;
        _pendingImageToken = null;

        ClearImageSource(TargetImage);
        ClearImageSource(PriorImage);
        _targetBitmap = null;
        _priorBitmap = null;
        _fadingBitmap = null;
        AcrylicLayer.IsVisible = false;

        // 窗口关掉/隐藏后没有人再需要整屏壁纸：把模糊成品降级成弱引用，
        // 让 GC 能真正收回内存；获取结果的主副本保留（再次显示时不用重新获取壁纸）。
        WallpaperCacheService.TrimMemoryCache();
    }
}
