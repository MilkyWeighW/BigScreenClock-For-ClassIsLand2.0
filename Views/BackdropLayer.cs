using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Views;

/// <summary>一块玻璃垫在哪：给某个控件的实测矩形，四周各外放一圈。</summary>
public sealed class GlassTarget
{
    /// <summary>玻璃垫在这个控件的实测矩形上（控件本身不进布局，玻璃是从底下一层画的）。</summary>
    public required Visual Visual { get; init; }

    /// <summary>左右各外放多少。相邻两块玻璃的间距 = 它们之间原本的间距 − 2×这个值。</summary>
    public double InsetX { get; init; } = 12;

    /// <summary>上下各外放多少。</summary>
    public double InsetY { get; init; } = 6;

    /// <summary>圆角。</summary>
    public double Radius { get; init; } = 12;

    /// <summary>
    /// 这一块的玻璃档位（来自组件自己的「文字材质」设置，见 <see cref="Models.GlassMode"/>）。
    /// 每块可以不同：关闭 / 半透明 / 磨砂 / 真•高光折射。可写入：组件改设置后直接改它，
    /// 再调 <see cref="BackdropLayer.InvalidateGlass"/> 即可让这一块按新档位重画。
    /// </summary>
    public GlassMode Mode { get; set; } = GlassMode.Liquid;
}

/// <summary>
/// 背景层：铺自定义背景图 + 明暗遮罩，并在各组件底下垫一块玻璃底。
///
/// 为什么是一整层而不是给每个组件套一个 Border：
/// 「磨砂」档要在玻璃里透出背后那块**模糊后**的画面。模糊底图是由清晰图整张烘出来的，
/// 玻璃只是按自己的位置从上面裁一块。裁的位置和底下那张清晰背景图必须用同一套映射算，
/// 一丁点不一致就会「玻璃里的画面和玻璃外的对不上」——那是这个效果最致命的破绽。
/// 让同一个 Render 里、用同一份 <see cref="BackgroundImageMap"/> 画清晰图和裁玻璃，
/// 对齐就是结构上成立的，不靠调参数凑。
///
/// 另一个好处：玻璃层完全不参与布局。组件的 Margin / 实测尺寸一个字节都没动，
/// 所以 <c>FullScreenClockWindow.ApplyBodyPositions()</c> 那套靠实测高度算位置的逻辑、
/// 以及往设置里写回百分比的那套限位，全都不受影响。
/// </summary>
public sealed class BackdropLayer : Control
{
    private string _imagePath = "";
    private int _stretch;
    private double _dim;
    private int _glassMode = (int)GlassMode.Off;
    private int _requestedGlassMode;
    private bool _autoGlassFallback;
    private double _panelDensity;
    private int _glassBatchesStarted;
    private int _glassPanelsStarted;
    private readonly AdaptiveGlassQuality _quality = new();
    private bool CanLowerGlass => _autoGlassFallback && _quality.Mode is GlassMode.Liquid or GlassMode.Frosted;
    private bool IsAutomaticFallback => _autoGlassFallback && (int)_quality.Mode != _requestedGlassMode;
    private bool ShouldCaptureSamples => _glassMode == (int)GlassMode.Liquid;
    private readonly Stopwatch _glassClock = Stopwatch.StartNew();
    private double _glassOpacity = 35;
    private double _blurRadius = 24;
    private double _refraction = 55;
    private double _frost = 45;
    private Color _themeBg = Colors.Black;

    private ClockBrushes _chrome = ClockBrushes.From(ClockTheme.Dark);
    private IBrush _glassFill = Brushes.Transparent;
    private IPen _glassPen = new Pen(Brushes.Transparent, 1);
    private BoxShadows _glassShadows;
    private IBrush _themeBgBrush = Brushes.Black;   // 留白处的底色
    private IBrush? _veilBrush;                     // 明暗遮罩（|dim| < 0.5 时为 null）

    // 清晰背景图 + 模糊副本 + 两份像素快照，打成一包（BackdropImageSet）。
    // 折射要用快照在 CPU 上逐像素采样，而 Bitmap 每次读都得先 Lock 一遍，
    // 所以在烘图的时候顺手倒成数组，之后重算玻璃就不用再碰位图。
    private BackdropImageSet? _image;

    // 「真•◯◯玻璃」的折射图：**一块一张小位图**，按控件块缓存、改到哪块才重烘哪块。
    //
    // 原来这里是整屏一张：任何一块矩形动了一点点都得整屏重清、整屏重算，而「正在记录」这种
    // 字数每秒都在变的块一动就整屏重来 —— 一分钟下来就是几十张整屏大小的垃圾（1920×1080 是 8 MB），
    // 这正是把进程顶到 CI 内存看门狗上限（1.40 GiB）、大屏「闪退」的元凶。
    // 改成按块以后：计数行那点字变来变去，只重烘它自己那一块（几十 KB）。
    private readonly List<GlassPanel> _panels = new();
    private bool _glassDirty = true;
    private bool _glassBusy;
    private int _contentVersion;     // 玻璃的光学参数 / 背景像素 / 明暗遮罩一变就 +1，手上那些块全作废
    private DispatcherTimer? _glassTimer;
    private string _builtPath = "";  // 手上这张底图是按哪个输入烘出来的：换了输入才重烘
    private double _builtRadius = -1;
    private bool? _builtWantBlur;        // 上次烘的时候要不要模糊底图（换了要重来）
    private bool _needsRebuild;
    private bool _busy;
    private bool _attached;
    private bool _suspended;
    private Window? _ownerWindow;
    private CancellationTokenSource? _imageCancellation;
    private CancellationTokenSource? _glassCancellation;
    private BuildRequest? _request;

    // 外部喂进来的背景像素（ClockSurface 把 BackgroundLayer 当前显示的画面拍成像素传进来）。
    // 有它时玻璃采样这张真实背景；null 时退回按 imagePath 解出来的图。
    private uint[]? _externalPixels;
    private PixelSize _externalSize;
    private int _externalVersion;

    private static readonly SemaphoreSlim GlassBuildGate = new(1, 1);
    private bool CanWork => _attached && !_suspended && IsEffectivelyVisible
        && (_ownerWindow is null || _ownerWindow.IsVisible && _ownerWindow.WindowState != WindowState.Minimized);
    private readonly record struct BuildRequest(string Path, PixelSize Pixels, int Stretch, double Radius,
        bool Blur, bool CaptureSamples, uint[]? ExternalPixels, PixelSize ExternalSize, int ExternalVersion);

    private EventHandler? _layoutUpdatedHandler;

    public BackdropLayer()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;   // 纯背景层，别把按钮/悬停的鼠标事件吃掉
        // 图按 1:1 画到物理像素上，插值方式其实用不上；万一哪天真缩放了，
        // 也让它是高质量缩放而不是最近邻（默认值不保证）
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        RebuildBrushes();
    }

    /// <summary>
    /// 屏幕缩放倍率。解码背景图必须按**物理像素**来：屏幕开 125% / 150% 时逻辑宽度只有
    /// 1536 而实际要画 1920 个物理像素，按逻辑宽度解码就是拿小图放大，整张背景发糊。
    /// </summary>
    private double RenderScale => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;

    private readonly List<GlassTarget> _targets = new();

    /// <summary>
    /// 要垫玻璃的组件清单。组件壳（<see cref="ComponentHost"/>）在设置变化时用
    /// <see cref="RegisterGlassTarget"/> / <see cref="UnregisterGlassTarget"/> 逐块登记与摘除；
    /// 也保留整批赋值的用法（<c>Backdrop.GlassTargets = new GlassTarget[] { ... }</c>）。
    /// </summary>
    public IReadOnlyList<GlassTarget> GlassTargets
    {
        get => _targets;
        set
        {
            _targets.Clear();
            if (value is not null) _targets.AddRange(value);
            InvalidateGlass();
        }
    }

    /// <summary>登记一块玻璃（同一个实例重复登记会被忽略）。</summary>
    public void RegisterGlassTarget(GlassTarget target)
    {
        if (target is null || _targets.Contains(target)) return;
        _targets.Add(target);
        InvalidateGlass();
    }

    /// <summary>摘掉一块玻璃（组件隐藏 / 材质改回「关闭」/ 离开视觉树时调用）。</summary>
    public void UnregisterGlassTarget(GlassTarget target)
    {
        if (target is null || !_targets.Remove(target)) return;
        InvalidateGlass();
    }

    /// <summary>
    /// 要不要由这一层自己画背景图（上游默认 true）。
    /// 本仓库的背景在外面的 <c>BackgroundLayer</c> 里画（支持壁纸 / 网页 / 截图），
    /// 把它设成 false 时这一层只画玻璃、不画图也不压整层明暗遮罩，
    /// 采样与玻璃内那层遮罩照旧按 <c>Apply</c> 传进来的参数算。
    /// </summary>
    public bool DrawBackground { get; set; } = true;

    /// <summary>整层圆角（设置页预览那块圆角卡片用；大屏是全屏，保持 0）。</summary>
    public CornerRadius CornerRadius { get; set; }

    /// <summary>
    /// 设置页正**按着**「位置 / 字号」那根滑块（从按下到松开，跟手停多久无关）。
    ///
    /// 按着期间不重烘玻璃 —— 只是按住不动的话，玻璃该照旧显示，一个字节都不用重算。
    /// </summary>
    private bool _adjusting;

    /// <summary>
    /// 按着滑块期间，**矩形真的动过了**：这时才把玻璃收起来、改画一圈覆盖框。
    ///
    /// 分两档是为了对上「按下 → 拖动 → 松手」这道手感：只按住不拖，玻璃原样留着；
    /// 一拖动，旧玻璃立刻收走（它已经是按旧位置烘的，留着就是一片错位的拖影）；
    /// 松手前一直只有框，松手才开新一轮重烘 —— 而且只重烘矩形真变过的那几块。
    /// </summary>
    private bool _suppressed;

    /// <summary>换主题：玻璃的底色与描边跟着亮/暗翻转（底色是画的时候现取的，不用重烘位图）。</summary>
    public void SetPalette(ClockBrushes chrome, Color themeBackground)
    {
        // 只有「亮/暗翻转」与留白底色真的变了才整批作废：这两个是烘进折射图里的
        // （材料色 TintIsLight 与留白处的 ThemeBackground），其余几把刷子都是画的时候现取的。
        // 不加这个判断，设置页每刷新一次配色就把十二块全废掉、整屏重烘一遍。
        var changed = chrome.IsLight != _chrome.IsLight || themeBackground != _themeBg;

        _chrome = chrome;
        if (!changed) return;

        _themeBg = themeBackground;
        RebuildBrushes();
        _contentVersion++;
        MarkGlassDirty();
        InvalidateVisual();
        NotifyBackdropChanged();
    }

    /// <summary>套用设置。只有「换图」和「磨砂半径」动到那张烘好的位图，其余都是画的时候现算的。</summary>
    /// <param name="adjusting">
    /// 设置页正在拖「位置 / 字号」这类连着改布局的滑块。为真时玻璃整层收起、重烘也停掉，
    /// 见 <see cref="PluginSettings.AdjustingLayout"/>。
    /// </param>
    public void Apply(string? imagePath, int stretch, double dim, int glassMode, double glassOpacity,
                      double blurRadius, double refraction, double frost, bool adjusting = false,
                      bool autoGlassFallback = false, bool resetAdaptiveQuality = false)
    {
        imagePath ??= "";
        var wasReduced = _quality.Reduced;
        if (_requestedGlassMode != glassMode || _autoGlassFallback != autoGlassFallback
            || resetAdaptiveQuality || _imagePath != imagePath)
        {
            _quality.Reset((GlassMode)glassMode);
            _requestedGlassMode = glassMode;
            _autoGlassFallback = autoGlassFallback;
        }
        glassMode = IsAutomaticFallback ? (int)_quality.Mode : glassMode;

        if (_adjusting != adjusting)
        {
            _adjusting = adjusting;

            // 按着期间插值降到双线性：设置页那块预览是个 Viewbox，里面装着整屏那么大的一面，
            // 高质量缩放会让 Skia 每帧给整屏位图重算一次 mipmap（几十兆级的临时面，一秒钟几十个）。
            // 拖动中降档既省下这一大笔，画面又几乎看不出差别；松手立刻换回高质量。
            RenderOptions.SetBitmapInterpolationMode(this, _adjusting
                ? BitmapInterpolationMode.LowQuality
                : BitmapInterpolationMode.HighQuality);

            // 松手：解冻。覆盖框收起、换回玻璃，并且**只**重烘矩形真变过的那几块
            // （没动过的块位图还在手上，直接接着用）。
            if (!_adjusting)
            {
                _suppressed = false;

                // 拖动期间压下的整图重烘（见 TryStartRebuild 的 _adjusting 分支）在这里补上，
                // 否则一直按着改模糊半径，松手后那张图要等到下一次布局才会烘出来。
                if (_needsRebuild) RequestRebuild();
            }

            // 按下去这一下：停掉在途的重烘、把已经排上的请求作废（拖动期间不再烘）；
            // 放开来这一下：按当前设置把该重烘的块烘出来
            MarkGlassDirty();
        }

        // 模糊底图三个用途：磨砂玻璃里透出的那片、「完整显示」两侧的虚化填充，
        // 以及高光折射里那层可调的磨砂（背后那张花壁纸原样透过去，压在上面的字就淹了）。
        // 三者都不用时（半透明 / 关闭），烘它纯属浪费。
        var wantBlur = glassMode is (int)GlassMode.Frosted or (int)GlassMode.Liquid
                       || (stretch == (int)BackgroundImageStretch.Fit && !IsAutomaticFallback);

        // 只有「换图」「模糊半径变了」「要从烘变不烘（或反过来）」才需要重烘位图：
        // 明暗遮罩是画的时候现算的（没烘进底图里），拖那个滑块不该触发解码 + 模糊。
        var rebuild =
            imagePath != _builtPath ||
            wantBlur != (_builtWantBlur ?? false) ||
            stretch != _stretch ||
            (wantBlur && Math.Abs(blurRadius - _builtRadius) > 0.4) ||
            (glassMode == (int)GlassMode.Liquid && _image?.Sharp is not null && _image.SharpPixels is null);

        // 「背景明暗」也在里头：它是烘进折射图里的（采样时压的那层 veil 是算出来的），
        // 以前漏了这一项，拖明暗滑块时折射档玻璃里外会差一档亮度。
        var restyle = glassMode != _glassMode || wasReduced != _quality.Reduced
                      || Math.Abs(glassOpacity - _glassOpacity) > 0.01
                      || Math.Abs(refraction - _refraction) > 0.01
                      || Math.Abs(frost - _frost) > 0.01
                      || Math.Abs(dim - _dim) > 0.01
                      || stretch != _stretch;

        _imagePath = imagePath;
        _stretch = stretch;
        _dim = dim;
        if (glassMode != (int)GlassMode.Liquid && _glassMode == (int)GlassMode.Liquid)
        {
            _glassCancellation?.Cancel();
            foreach (var panel in _panels) panel.Dispose();
        }
        _glassMode = glassMode;
        _glassOpacity = glassOpacity;
        _blurRadius = blurRadius;
        _refraction = refraction;
        _frost = frost;

        RebuildBrushes();
        if (restyle && _ownerWindow is not null)
            BackgroundDiagnostics.Write("glass-mode", $"requested={(GlassMode)_requestedGlassMode} effective={(GlassMode)_glassMode} automatic={_autoGlassFallback}");
        if (restyle)
        {
            _contentVersion++;   // 光学参数变了：手上那些块的像素全不作数了
            MarkGlassDirty();
        }
        if (rebuild) RequestRebuild();
        InvalidateVisual();
        NotifyBackdropChanged();
    }

    /// <summary>
    /// 底图 / 明暗遮罩 / 留白底色 / 换图之后模糊半径变了：上层自己画磨砂的那些控件
    /// （如居中的地震提醒卡片，见 <see cref="FrostedCardBackdrop"/>）得跟着重画一遍。
    /// 它们在内容层，不在这一层的 Render 里，不通知就只能停在旧图上。
    /// </summary>
    public event EventHandler? BackdropChanged;

    /// <summary>
    /// 手上有没有烘好的模糊底图。只有「磨砂 / 真•◯◯玻璃」档（或「完整显示」的留白填充）才烘它。
    /// 关于窗口拿它决定：能不能把大屏整个糊掉再弹（没有模糊图时只能走纯色底）。
    /// </summary>
    public bool HasBlurredBackdrop => _image?.Blur is not null;

    internal event Action<GlassMode, GlassMode, GlassFallbackReason>? GlassFallbackApplied;

    internal bool ReducedGlassResolution => _quality.Reduced;
    internal (int Batches, int Panels) GlassBakeTotals => (_glassBatchesStarted, _glassPanelsStarted);

    internal GlassMode EffectiveGlassMode => (GlassMode)_glassMode;

    private void NotifyBackdropChanged()
    {
        if (BackdropChanged is null) return;

        // Adopt 可能是在 Render 里被调到的（课前预烘命中缓存那条路径）。这时让订阅者标脏，
        // 就会撞上「Visual was invalidated during the render pass」——CI 判插件严重错误并禁用插件。
        // 挪到这一帧之后再去通知。
        if (_inRenderPass) Dispatcher.UIThread.Post(() => BackdropChanged?.Invoke(this, EventArgs.Empty));
        else BackdropChanged.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 给内容层上的卡片画一块磨砂底：把整张模糊背景按**同一套映射**裁出这一块。
    ///
    /// 与玻璃层里的磨砂（<see cref="DrawBlurredBackdrop"/>）算式一致，只是坐标系换成卡片自己的局部坐标，
    /// 所以卡片里外透出来的画面对得上。没有模糊图（玻璃关着、也没开「完整显示」）时什么也不画，
    /// 由卡片自己的底���色兜着。
    /// </summary>
    public void DrawFrostedCard(DrawingContext context, Rect rectInLayer, double radius, IBrush? tint)
    {
        if (_image?.Blur is not { } blur) return;

        var size = Bounds.Size;
        if (size.Width < 2 || size.Height < 2) return;

        var local = new Rect(rectInLayer.Size);
        var rounded = new RoundedRect(local, Math.Max(0, radius));

        using (context.PushClip(rounded))
        {
            context.FillRectangle(_themeBgBrush, local);

            var src = BackgroundImageMap.MapToImage(rectInLayer, blur.PixelSize, size, _stretch);
            var visible = src.Intersect(new Rect(ToSize(blur.PixelSize)));
            if (visible.Width > 0.5 && visible.Height > 0.5 && src.Width > 0 && src.Height > 0)
            {
                var kx = rectInLayer.Width / src.Width;
                var ky = rectInLayer.Height / src.Height;
                var dest = new Rect((visible.X - src.X) * kx, (visible.Y - src.Y) * ky,
                                    visible.Width * kx, visible.Height * ky);
                context.DrawImage(blur, visible, dest);
            }

            if (_veilBrush is { } veil) context.FillRectangle(veil, local);
        }

        if (tint is not null) context.DrawRectangle(tint, null, rounded);
    }

    /// <summary>
    /// 外部提供「背景现在长什么样」的像素（Bgra8888、预乘，行优先）。
    /// ClockSurface 会把 BackgroundLayer 当前画面拍成像素传进来，玻璃就按真实背景采样，
    /// 不再只是按壁纸文件猜。传 null 清掉，退回按 <see cref="Apply"/> 的 imagePath 采样。
    /// 数组所有权交给这一层（作为底图的像素快照），调用方之后不要再改它。
    /// </summary>
    public void SetExternalBackground(uint[]? pixels, PixelSize size)
    {
        var valid = pixels is not null && size.Width > 1 && size.Height > 1;
        if (!valid && _externalPixels is null) return;
        if (valid && ReferenceEquals(_externalPixels, pixels) && _externalSize == size) return;

        _externalPixels = valid ? pixels : null;
        _externalSize = valid ? size : default;
        _externalVersion++;
        _needsRebuild = true;
        _builtPath = "";
        MarkGlassDirty();
        InvalidateVisual();
    }

    /// <summary>组件被拖动/内容变化后，玻璃要跟着走。窗口那边在布局变化的钩子里调。</summary>
    public void InvalidateGlass()
    {
        // 布局信号不取消正在计算的其他面板；发布时逐块验证坐标。
        MarkGlassDirty(cancelInFlight: false);
        InvalidateVisual();
    }

    // ===== 字形玻璃（把玻璃烘成文字前景的一张纹理）=====
    //
    // 用法：调用方（ComponentHost）对每块 TextBlock 求出它在大屏层里的矩形，来这里要一张
    // 与该矩形等大的玻璃纹理，再用
    //     text.SetCurrentValue(TextBlock.ForegroundProperty, new ImageBrush(texture) { Stretch = Stretch.Fill })
    // 把它当**字形填充**。于是背景那一块的磨砂 / 折射只从笔画里透出来，
    // 文字后面不再有面板、描边、垫片 —— 这正是「玻璃作用在文字上」。
    //
    // 对齐：这里与面板那条路走同一条烘焙链 —— 同一份背景快照（_image）、同一个 DeviceScale、
    // 同一个 BuildBackdrop / OffsetSampler。纹理被 ImageBrush 以 Stretch.Fill 精确铺满那个矩形，
    // 因此玻璃里外是同一坐标系、同一 DPI；采样坐标按层坐标算，不会因为「只烘这一块」而错开。

    /// <summary>
    /// 单张字形玻璃纹理的像素上限（防止超长弹幕 / 4K 大字号烘出整屏级位图，
    /// 也把单块同步烘焙的耗时压在几毫秒内；纹理变粗只影响玻璃细节，字形边缘不受影响）。
    /// </summary>
    private const int GlyphTexturePixelLimit = 512 * 512;

    /// <summary>字形玻璃缓存最多保留多少张（没人持有的才会被淘汰）。</summary>
    private const int GlyphCacheLimit = 96;

    /// <summary>字形玻璃缓存占用的总字节上限（同样只淘汰没人持有的）。</summary>
    private const long GlyphCacheByteLimit = 32L * 1024 * 1024;

    /// <summary>一张字形玻璃纹理的缓存键：整数设备像素矩形 + 档位 + 背景/光学版本。</summary>
    private readonly record struct GlyphGlassKey(int Px, int Py, int Pw, int Ph, int Mode, int Version, int ExternalVersion);

    /// <summary>缓存里的一张字形玻璃纹理。</summary>
    private sealed class GlyphGlassEntry
    {
        public required Bitmap Texture { get; init; }
        public long Bytes { get; init; }
        public int Owners;      // 有几个 TextBlock 正把它当 Foreground
        public long LastUsed;
    }

    private readonly Dictionary<GlyphGlassKey, GlyphGlassEntry> _glyphCache = new();
    private readonly Dictionary<Bitmap, GlyphGlassEntry> _glyphByTexture = new();
    private long _glyphBytes;
    private long _glyphClock;
    private int _glyphBakeCount;

    /// <summary>
    /// 这一层现在能不能烘字形玻璃：挂在树上、背景快照已就绪、没有正在重烘。
    /// 不可用时调用方应保持原 Foreground（可读优先），过一会儿再试。
    /// </summary>
    public bool CanBakeGlyphGlass => CanWork && _image is not null && !_needsRebuild && !_busy
                                     && Bounds.Width >= 2 && Bounds.Height >= 2;

    /// <summary>
    /// 这一层手上有没有「真实背景画面」（壁纸 / 自定义图 / 截屏）。
    /// 纯色 / 网页背景时上层不会喂快照，<see cref="_image"/> 是空底：此时玻璃采样只是一片平色，
    /// 烘字形玻璃纯属白付成本，调用方据此跳过 <see cref="TryBakeGlyphGlass"/>。
    /// </summary>
    public bool HasRealBackground => _image is not null && !_image.IsEmpty;

    /// <summary>累计烘过多少张字形玻璃（诊断 / 截图工具用）。</summary>
    public int GlyphBakeCount => _glyphBakeCount;

    /// <summary>
    /// 这一层现在「在不在场」（挂树、窗口可见、没有挂起）。调用方据此决定背景没就绪时
    /// 要不要继续重试：不在场就别空转定时器，等 <see cref="BackdropChanged"/> / 重新挂树再说。
    /// </summary>
    public bool IsGlyphGlassActive => CanWork;

    /// <summary>缓存被整体作废（换背景 / 离开可视树）时触发：持有纹理的控件要先把 Foreground 还原。</summary>
    public event EventHandler? GlyphGlassInvalidated;

    /// <summary>
    /// 烘一张「该矩形背后的玻璃」纹理。矩形是**这一层坐标系里的逻辑矩形**（通常就是一块
    /// TextBlock 的实测矩形，已含缩放 / 位移），返回位图的宽度 ≈ 矩形宽 × 设备倍率。
    ///
    /// 缓存键是（整数设备像素矩形, 档位, 背景/光学版本）：矩形或档位没变、背景没换时直接命中，
    /// 一个像素都不重算。失败（还没挂树、背景快照没就绪、烘焙内部异常）返回 false，
    /// 调用方应保持原 Foreground、下一次再试；本方法不抛异常。
    /// </summary>
    public bool TryBakeGlyphGlass(Rect rectInLayer, GlassMode mode, out Bitmap? texture)
    {
        texture = null;

        try
        {
            if (mode == GlassMode.Off) return false;
            if (!CanBakeGlyphGlass) return false;

            var effective = (GlassMode)Math.Min((int)mode, _glassMode);
            if (effective == GlassMode.Off) return false;

            var size = Bounds.Size;
            var scale = DeviceScale(size);
            if (_quality.Reduced) scale *= AdaptiveGlassQuality.ReducedScale;
            if (scale <= 0.01) return false;

            if (!TryGetGlyphDeviceRect(rectInLayer, ref scale, out var px, out var py, out var pw, out var ph))
                return false;

            var key = new GlyphGlassKey(px, py, pw, ph, (int)effective, _contentVersion, _externalVersion);
            if (_glyphCache.TryGetValue(key, out var cached))
            {
                cached.LastUsed = ++_glyphClock;
                texture = cached.Texture;
                return true;
            }

            // 只烘这一块：画布就是这块自己的外接框，背景采样走整层坐标（OffsetSampler 负责补 Px/Py）
            var canvas = new uint[checked(pw * ph)];
            var radius = Math.Min(8.0, Math.Min(rectInLayer.Width, rectInLayer.Height) * 0.5) * scale;
            var sampler = new OffsetSampler(BuildBackdrop(scale,
                Math.Max(2, (int)Math.Round(size.Width * scale)),
                Math.Max(2, (int)Math.Round(size.Height * scale))), px, py);

            if (effective == GlassMode.Liquid)
            {
                LiquidGlassBaker.RenderPanel(canvas, pw, ph,
                    rectInLayer.X * scale - px, rectInLayer.Y * scale - py,
                    rectInLayer.Width * scale, rectInLayer.Height * scale,
                    radius, BuildStyle(scale), sampler);
            }
            else
            {
                RenderFlatGlyphGlass(canvas, pw, ph, px, py, scale, rectInLayer, effective, sampler);
            }

            // 材料层：不管哪一档，都在「背景 / 折射」之上再压一道**自己的**玻璃材料。
            // 这是「一眼看得出玻璃」的关键 —— 只采样背景的话，笔画里透出来的和周围背景
            // 几乎一样，背景一纯色 / 一深色就等于什么都没做。
            // 材料是现算的：原文字颜色完全不参与烘焙（也从不读 TextBlock.Foreground）。
            ApplyGlyphGlassMaterial(canvas, pw, ph, scale, effective);

            var bitmap = new WriteableBitmap(new PixelSize(pw, ph), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Premul);
            try
            {
                using (var frame = bitmap.Lock())
                    CopyInto(frame, canvas, pw, ph);

                var entry = new GlyphGlassEntry
                {
                    Texture = bitmap,
                    Bytes = (long)pw * ph * 4,
                    LastUsed = ++_glyphClock,
                };
                _glyphBakeCount++;
                _glyphCache[key] = entry;
                _glyphByTexture[bitmap] = entry;
                _glyphBytes += entry.Bytes;
                TrimGlyphCache(key);
                texture = bitmap;
                return true;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }
        catch (Exception ex)
        {
            // 字形玻璃是纯装饰：烘不出来就保持原色，绝不让大屏跟着崩
            BackgroundDiagnostics.Write("glyph-glass-error", $"rect={rectInLayer}", ex);
            return false;
        }
    }

    /// <summary>把逻辑矩形换算成整数设备像素外接框，超长文本按面积压低倍率。</summary>
    private bool TryGetGlyphDeviceRect(Rect rect, ref double scale, out int px, out int py, out int pw, out int ph)
    {
        px = 0;
        py = 0;
        pw = 0;
        ph = 0;
        if (rect.Width <= 0.5 || rect.Height <= 0.5) return false;

        static (int Px, int Py, int Pw, int Ph) DeviceRect(Rect r, double s)
        {
            var x = (int)Math.Round(r.X * s);
            var y = (int)Math.Round(r.Y * s);
            var w = Math.Max(2, (int)Math.Round(r.Width * s));
            var h = Math.Max(2, (int)Math.Round(r.Height * s));
            return (x, y, w, h);
        }

        var d = DeviceRect(rect, scale);
        var area = (long)d.Pw * d.Ph;
        if (area > GlyphTexturePixelLimit)
        {
            // 超长弹幕别烘出整屏级位图：按面积把倍率压下来，坐标重新取整
            scale *= Math.Sqrt(GlyphTexturePixelLimit / (double)area);
            d = DeviceRect(rect, scale);
        }

        px = d.Px;
        py = d.Py;
        pw = d.Pw;
        ph = d.Ph;
        return true;
    }

    /// <summary>
    /// 半透明 / 磨砂两档的**底色**：整块按层坐标采样背景（磨砂取模糊那一路）。
    /// 材料色不在这里叠 —— 三档统一由 <see cref="ApplyGlyphGlassMaterial"/> 压上去，
    /// 观感才是一套玻璃，而不是三种不同的东西。
    /// </summary>
    private void RenderFlatGlyphGlass(uint[] canvas, int w, int h, int px, int py, double scale,
                                      Rect rect, GlassMode mode, IBackdropSampler sampler)
    {
        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            for (var x = 0; x < w; x++)
            {
                var lx = px + x + 0.5;
                var ly = py + y + 0.5;
                var sample = mode == GlassMode.Frosted ? sampler.SampleBlurred(lx, ly) : sampler.Sample(lx, ly);
                var a = Math.Clamp(sample.A, 0, 1);
                canvas[row + x] = PackGlyphGlass(sample.R * a, sample.G * a, sample.B * a, a);
            }
        }

        // 磨砂档再糊重一点：上游那张模糊底图是按整屏烘的，落到一块字上还看得出纹理。
        // 半径按这块矩形的高度取（6~14 逻辑像素，随屏幕倍率换算成物理像素）：
        // 字越大糊得越重，小字也不会糊成一团。
        if (mode == GlassMode.Frosted)
            BlurGlyphCanvas(canvas, w, h, Math.Clamp(rect.Height * 0.06, 6.0, 14.0) * scale);
    }

    private static uint PackGlyphGlass(double r, double g, double b, double a)
    {
        var rb = (uint)Math.Clamp(Math.Round(r * 255), 0, 255);
        var gb = (uint)Math.Clamp(Math.Round(g * 255), 0, 255);
        var bb = (uint)Math.Clamp(Math.Round(b * 255), 0, 255);
        var ab = (uint)Math.Clamp(Math.Round(a * 255), 0, 255);
        return bb | (gb << 8) | (rb << 16) | (ab << 24);   // 小端：字节序是 B G R A
    }

    /// <summary>
    /// 所有档位共用的「材料层」：在字形纹理上压一层高不透明度、有厚度、有高光、有边缘的
    /// 玻璃材料。
    ///
    /// 为什么必须有它：纹理原来只装「采样到的背景（+ 折射）」，笔画里透出来的画面跟周围背景
    /// 几乎一样 —— 背景一纯色 / 一深色，玻璃就等于没做。所以这里**不再让背景决定材料颜色**：
    /// 材料用一组固定色（顶部近白 #F2F6FF → 中段 #C9D6E8 → 底部 #8A9AB4），背景只按
    /// 1−alpha 很淡地透出来（磨砂档 ≤ 0.15），负责「磨砂质感」而不是主色。
    ///
    /// 可读性不靠「贴近背景」，而是反过来定硬指标：材料合成后的亮度与背景至少差 0.35
    /// （暗背景）/ 0.30（亮背景）。亮背景下整块材料压深，绝不会被拉到背景亮度附近。
    ///
    /// 只改这张纹理的像素：不加控件、不垫底、不画外框、不加外阴影（Foreground 也做不到）。
    /// 也**完全不读 TextBlock.Foreground**：原文字颜色只用于关掉材质时还原，绝不参与烘焙。
    /// </summary>
    private void ApplyGlyphGlassMaterial(uint[] canvas, int w, int h, double scale, GlassMode mode)
    {
        if (w < 1 || h < 1) return;

        var opacity01 = Math.Clamp(_glassOpacity, 0, 100) / 100.0;

        // 材料不透明度：磨砂几乎是实心玻璃（背景只剩 ≤15%），折射档居中，半透明最薄，
        // 三档都远高于「跟背景混在一起」的临界值。
        var alpha = mode switch
        {
            GlassMode.Frosted => 0.86 + 0.06 * opacity01,      // 0.86 ~ 0.92（默认 0.88）
            GlassMode.Translucent => 0.56 + 0.08 * opacity01,  // 0.56 ~ 0.64（默认 0.59）
            _ => 0.76 + 0.08 * opacity01,                      // 折射档：0.76 ~ 0.84（默认 0.79）
        };
        alpha = Math.Clamp(alpha, 0.55, 0.92);

        var bgLum = GlyphBackgroundLuma(canvas, w, h);

        // 固定材料色带（不再由背景决定颜色）：
        // 顶部近白 #F2F6FF / 中段 #C9D6E8 / 底部 #8A9AB4。
        var topR = 0xF2 / 255.0;
        var topG = 0xF6 / 255.0;
        var topB = 1.0;
        var midR = 0xC9 / 255.0;
        var midG = 0xD6 / 255.0;
        var midB = 0xE8 / 255.0;
        var botR = 0x8A / 255.0;
        var botG = 0x9A / 255.0;
        var botB = 0xB4 / 255.0;

        // 与背景的亮度差目标（按合成后的结果算）：暗背景白玻璃压上去 ≥0.35，
        // 亮背景深玻璃压下去 ≥0.30。亮背景只会「压深」，不会靠近背景亮度。
        var lightGlass = bgLum <= 0.99 - 0.35 / alpha;

        // 允许的底部内阴影强度：白玻璃在偏亮背景上要保住亮度下限，阴影会让位。
        double allowedShadow;
        double hiR, hiG, hiB;          // 顶部高光的目标色
        double rimR, rimG, rimB;       // 顶部内描边的目标色
        double sideR, sideG, sideB;    // 左右侧高光的目标色

        if (lightGlass)
        {
            // 暗背景：保证最暗的底部也离背景 ≥0.35。
            var floor = bgLum + 0.35 / alpha;
            var topLum = Math.Max(1e-4, Luma(topR, topG, topB));
            var botLum = Math.Max(1e-4, Luma(botR, botG, botB));

            // 底部本来就比下限亮（典型暗背景）：保持题面给的色板原样。
            // 底部会被下限顶到（背景偏亮）：把 [底, 顶] 的亮度等比映射到 [floor, 1]，
            // 顶仍最亮、底刚好压线，中段按比例展开 —— 不会把上半块抬成一片纯白。
            if (floor > botLum)
            {
                var midLum = Math.Max(1e-4, Luma(midR, midG, midB));
                var span = Math.Max(1e-4, topLum - botLum);
                var midTarget = floor + (midLum - botLum) / span * (1.0 - floor);

                var kt = 1.0 / topLum;
                topR = Math.Min(1.0, topR * kt);
                topG = Math.Min(1.0, topG * kt);
                topB = Math.Min(1.0, topB * kt);
                var km = midTarget / midLum;
                midR = Math.Min(1.0, midR * km);
                midG = Math.Min(1.0, midG * km);
                midB = Math.Min(1.0, midB * km);
                var kb = floor / botLum;
                botR = Math.Min(1.0, botR * kb);
                botG = Math.Min(1.0, botG * kb);
                botB = Math.Min(1.0, botB * kb);
            }

            allowedShadow = Math.Clamp(1.0 - floor / Math.Max(1e-4, Luma(botR, botG, botB)), 0.0, 0.62);

            hiR = 1.0; hiG = 1.0; hiB = 1.0;
            rimR = 1.0; rimG = 1.0; rimB = 1.0;
            sideR = 0.97; sideG = 0.98; sideB = 1.0;
        }
        else
        {
            // 亮背景：整体压深（这就是「亮背景略微压深」），按顶部最亮那档等比缩，
            // 色带的相对明暗完整保留，不会压成一块纯色。
            var cap = Math.Max(0.02, bgLum - 0.30 / alpha);
            var shrink = cap / Math.Max(1e-4, Luma(topR, topG, topB));
            topR *= shrink; topG *= shrink; topB *= shrink;
            midR *= shrink; midG *= shrink; midB *= shrink;
            botR *= shrink; botG *= shrink; botB *= shrink;
            allowedShadow = 0.62;

            hiR = cap; hiG = cap; hiB = cap;
            var rimLum = Math.Min(0.99, cap * 1.35);
            rimR = rimLum; rimG = rimLum; rimB = rimLum;
            var sideLum = Math.Min(0.99, cap * 1.20);
            sideR = sideLum; sideG = sideLum; sideB = sideLum;
        }

        // 顶部高光带占字形高度的比例：折射档更强（45%），另两档 35%。
        var topEnd = mode == GlassMode.Liquid ? 0.45 : 0.35;
        var highlightStrength = mode switch
        {
            GlassMode.Frosted => 0.62,
            GlassMode.Liquid => 0.80,
            _ => 0.42,
        };
        var topRimPx = Math.Max(1.0, (mode == GlassMode.Translucent ? 1.4 : 2.0) * scale);
        var bottomRimPx = Math.Max(1.0, 1.5 * scale);
        var sideRimPx = Math.Max(1.0, 1.0 * scale);

        for (var y = 0; y < h; y++)
        {
            var v = (y + 0.5) / h;

            // —— 色带按字形高度分段（不是整块纯色）——
            // 顶部高光段 → 中段 #C9D6E8 → 底部内阴影段；大字号自然成大色带。
            double r, g, bb;
            if (v < topEnd)
            {
                var t = SmoothStep(0.0, topEnd, v);
                r = Lerp(topR, midR, t);
                g = Lerp(topG, midG, t);
                bb = Lerp(topB, midB, t);
            }
            else if (v < 0.72)
            {
                r = midR; g = midG; bb = midB;
            }
            else
            {
                var t = SmoothStep(0.72, 1.0, v);
                r = Lerp(midR, botR, t);
                g = Lerp(midG, botG, t);
                bb = Lerp(midB, botB, t);
            }

            // 顶部高光：最上沿最白（折射档最强），到 35%/45% 收干净。
            var highlight = 1.0 - SmoothStep(0.0, topEnd, v);
            highlight *= highlight;
            if (highlight > 0.001)
            {
                var k = highlight * highlightStrength;
                r = Lerp(r, hiR, k);
                g = Lerp(g, hiG, k);
                bb = Lerp(bb, hiB, k);
            }

            // 底部内阴影：越靠下越暗，和顶部高光一起把玻璃的厚度撑出来。
            var shadow = SmoothStep(0.72, 1.0, v) * allowedShadow;
            if (shadow > 0.001)
            {
                r *= 1.0 - shadow;
                g *= 1.0 - shadow;
                bb *= 1.0 - shadow;
            }

            // 顶部 2px 白描边 / 底部 1.5px 深描边：玻璃被光打到的那道亮边 + 底部暗边。
            var dTop = (y + 0.5) / topRimPx;
            var dBottom = (h - y - 0.5) / bottomRimPx;
            var rowRimTop = dTop < 1.0 ? (1.0 - dTop) * 0.95 : 0.0;
            var rowRimBottom = dBottom < 1.0 ? (1.0 - dBottom) * 0.80 : 0.0;
            var row = y * w;

            for (var x = 0; x < w; x++)
            {
                // 左右 1px 侧高光：两侧各一道细亮线，越往下越弱（底部在阴影里）。
                var dSide = Math.Min((x + 0.5) / sideRimPx, (w - x - 0.5) / sideRimPx);
                var side = dSide < 1.0
                    ? (1.0 - dSide) * (1.0 - 0.6 * SmoothStep(0.35, 0.95, v))
                    : 0.0;

                double mr = r, mg = g, mb = bb;
                if (side > 0.001)
                {
                    var k = side * 0.55;
                    mr = Lerp(mr, sideR, k);
                    mg = Lerp(mg, sideG, k);
                    mb = Lerp(mb, sideB, k);
                }
                if (rowRimTop > 0.001)
                {
                    mr = Lerp(mr, rimR, rowRimTop);
                    mg = Lerp(mg, rimG, rowRimTop);
                    mb = Lerp(mb, rimB, rowRimTop);
                }
                if (rowRimBottom > 0.001)
                {
                    // 底部深描边：不管亮暗背景都压到很深的颜色，给笔画兜一道轮廓。
                    mr = Lerp(mr, 0.10, rowRimBottom);
                    mg = Lerp(mg, 0.13, rowRimBottom);
                    mb = Lerp(mb, 0.20, rowRimBottom);
                }

                var rimAlpha = Math.Max(rowRimTop, rowRimBottom) * 0.10 + side * 0.06;
                var pixelAlpha = Math.Min(0.94, alpha + (1.0 - alpha) * rimAlpha);

                var p = canvas[row + x];
                var a0 = (p >> 24) / 255.0;
                double sr = 0, sg = 0, sb = 0;
                if (a0 > 0.0001)
                {
                    sr = ((p >> 16) & 0xFF) / 255.0 / a0;
                    sg = ((p >> 8) & 0xFF) / 255.0 / a0;
                    sb = (p & 0xFF) / 255.0 / a0;
                }

                var outA = a0 + pixelAlpha * (1.0 - a0);
                if (outA < 0.003)
                {
                    canvas[row + x] = 0;
                    continue;
                }

                var outR = (mr * pixelAlpha + sr * a0 * (1.0 - pixelAlpha)) / outA;
                var outG = (mg * pixelAlpha + sg * a0 * (1.0 - pixelAlpha)) / outA;
                var outB = (mb * pixelAlpha + sb * a0 * (1.0 - pixelAlpha)) / outA;

                canvas[row + x] = PackGlyphGlass(outR * outA, outG * outA, outB * outA, outA);
            }
        }
    }

    /// <summary>这块纹理背后的平均亮度（抽样）。逐像素自适应会被笔画里的噪点弄成花斑。</summary>
    private static double GlyphBackgroundLuma(uint[] canvas, int w, int h)
    {
        var stepX = Math.Max(1, w / 24);
        var stepY = Math.Max(1, h / 24);
        double sum = 0;
        var count = 0;

        for (var y = stepY / 2; y < h; y += stepY)
        {
            for (var x = stepX / 2; x < w; x += stepX)
            {
                var p = canvas[y * w + x];
                var a = (p >> 24) / 255.0;
                if (a < 0.003) continue;
                var r = ((p >> 16) & 0xFF) / 255.0 / a;
                var g = ((p >> 8) & 0xFF) / 255.0 / a;
                var b = (p & 0xFF) / 255.0 / a;
                sum += Luma(r, g, b);
                count++;
            }
        }

        return count > 0 ? sum / count : 0.5;
    }

    private static double Luma(double r, double g, double b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;

    private static double Lerp(double a, double b, double t) => a + (b - a) * Math.Clamp(t, 0, 1);

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        if (Math.Abs(edge1 - edge0) < 1e-9) return x < edge0 ? 0 : 1;
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// 把一块预乘 BGRA 画布糊一遍（横竖各一趟盒式滤波；两趟已经足够糊）。只用于磨砂档，
    /// 块最大 512²，典型字号下不到 1 ms；纹理更大时半径按高度增长，细节不会丢。
    /// </summary>
    private static void BlurGlyphCanvas(uint[] canvas, int w, int h, double radius)
    {
        var r = (int)Math.Round(radius);
        if (r < 1 || w < 3 || h < 3) return;
        // 半径别超过短边的 1/4：整块糊成一个色，笔画里就只剩一片灰了
        r = Math.Min(r, Math.Max(1, Math.Min(w, h) / 4));

        BlurGlyphAxis(canvas, w, h, r, horizontal: true);
        BlurGlyphAxis(canvas, w, h, r, horizontal: false);
    }

    /// <summary>沿一个方向做盒式模糊；四个 BGRA 通道分别跑滑动和，边缘按可见像素数取平均。</summary>
    private static void BlurGlyphAxis(uint[] canvas, int w, int h, int radius, bool horizontal)
    {
        var count = horizontal ? w : h;
        var lines = horizontal ? h : w;
        var stride = horizontal ? 1 : w;
        var prefix = new double[count + 1];

        for (var line = 0; line < lines; line++)
        {
            var baseIndex = horizontal ? line * w : line;
            for (var shift = 0; shift <= 24; shift += 8)
            {
                prefix[0] = 0;
                for (var i = 0; i < count; i++)
                    prefix[i + 1] = prefix[i] + ((canvas[baseIndex + i * stride] >> shift) & 0xFF);

                var mask = 0xFFu << shift;
                for (var i = 0; i < count; i++)
                {
                    var lo = Math.Max(0, i - radius);
                    var hi = Math.Min(count - 1, i + radius);
                    var average = (uint)Math.Clamp(
                        (int)Math.Round((prefix[hi + 1] - prefix[lo]) / (hi - lo + 1)), 0, 255);
                    var index = baseIndex + i * stride;
                    canvas[index] = (canvas[index] & ~mask) | (average << shift);
                }
            }
        }
    }

    private void TrimGlyphCache(GlyphGlassKey keep)
    {
        if (_glyphCache.Count <= GlyphCacheLimit && _glyphBytes <= GlyphCacheByteLimit) return;

        var evictable = new List<GlyphGlassKey>();
        foreach (var pair in _glyphCache)
        {
            if (pair.Key.Equals(keep)) continue;
            if (pair.Value.Owners <= 0) evictable.Add(pair.Key);
        }
        evictable.Sort((a, b) => _glyphCache[a].LastUsed.CompareTo(_glyphCache[b].LastUsed));

        foreach (var key in evictable)
        {
            if (_glyphCache.Count <= GlyphCacheLimit && _glyphBytes <= GlyphCacheByteLimit) break;
            DisposeGlyphEntry(key);
        }
    }

    private void DisposeGlyphEntry(GlyphGlassKey key)
    {
        if (!_glyphCache.Remove(key, out var entry)) return;
        _glyphByTexture.Remove(entry.Texture);
        _glyphBytes -= entry.Bytes;
        DisposeGlyphBitmap(entry.Texture);
    }

    /// <summary>
    /// 把一张字形玻璃位图排到「空闲时」释放。**不能立刻 Dispose**：上一帧的绘制指令
    /// 可能还挂在渲染线程上读这张位图（贴纸那条路也是这么延后一手的）。
    /// </summary>
    private static void DisposeGlyphBitmap(Bitmap bitmap)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try { bitmap.Dispose(); } catch { /* 已被释放：忽略 */ }
        }, DispatcherPriority.Background);
    }

    /// <summary>调用方开始把这张纹理当 Foreground 用；同一张被多块文字共用时按引用计数释放。</summary>
    public void RetainGlyphGlass(Bitmap? texture)
    {
        if (texture is null) return;
        if (!_glyphByTexture.TryGetValue(texture, out var entry)) return;
        entry.Owners++;
        entry.LastUsed = ++_glyphClock;
    }

    /// <summary>
    /// 调用方不再用这张纹理（换了新纹理 / 文字块离树 / 材质关闭）。
    /// 必须**先把 Foreground 还原成原画刷**再调这里：最后一个持有者放开时这张位图会被释放。
    /// </summary>
    public void ReleaseGlyphGlass(Bitmap? texture)
    {
        if (texture is null) return;
        if (!_glyphByTexture.TryGetValue(texture, out var entry)) return;

        if (entry.Owners > 0) entry.Owners--;
        if (entry.Owners > 0)
        {
            entry.LastUsed = ++_glyphClock;
            return;
        }

        // 没人用了：缓存里也不留（文字块是数据模板现生现灭的，留着就是白占内存）
        foreach (var pair in _glyphCache)
        {
            if (!ReferenceEquals(pair.Value, entry)) continue;
            DisposeGlyphEntry(pair.Key);
            break;
        }
    }

    /// <summary>
    /// 把字形玻璃缓存整个作废（换背景底图 / 离树 / 挂起）。先通知持有者还原 Foreground，
    /// 再释放位图 —— 顺序反了会释放还挂在文字 Foreground 上的画刷。
    /// </summary>
    private void InvalidateGlyphGlassCache()
    {
        if (_glyphCache.Count == 0) return;

        var bitmaps = new List<Bitmap>(_glyphCache.Count);
        foreach (var entry in _glyphCache.Values) bitmaps.Add(entry.Texture);
        _glyphCache.Clear();
        _glyphByTexture.Clear();
        _glyphBytes = 0;

        GlyphGlassInvalidated?.Invoke(this, EventArgs.Empty);

        foreach (var bitmap in bitmaps) DisposeGlyphBitmap(bitmap);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        _ownerWindow = TopLevel.GetTopLevel(this) as Window;
        if (_ownerWindow is not null) _ownerWindow.PropertyChanged += OnOwnerVisibilityChanged;
        _layoutUpdatedHandler ??= (_, _) => OnLayoutUpdated();
        LayoutUpdated += _layoutUpdatedHandler;
        RequestRebuild();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        if (_ownerWindow is not null) _ownerWindow.PropertyChanged -= OnOwnerVisibilityChanged;
        _ownerWindow = null;
        if (_layoutUpdatedHandler is { } handler) LayoutUpdated -= handler;
        ReleaseBitmaps();
    }

    /// <summary>
    /// 离开视觉树时把底图与折射图全放掉、把重烘的定时器停掉。
    ///
    /// 不放的话：DispatcherTimer 会一直攥着这个背景层（连带它那几张整屏位图与像素快照，几十 MB），
    /// 设置页每开一次预览就漏一份 —— CI 的内存看门狗就是这么被顶爆的。
    /// 回到树上时 <see cref="OnAttachedToVisualTree"/> 会重新 RequestRebuild，按当时的设置重烘一遍。
    /// </summary>
    private void ReleaseBitmaps()
    {
        _imageCancellation?.Cancel();
        _glassCancellation?.Cancel();
        _glassTimer?.Stop();
        BackgroundDiagnostics.Write("release", $"imageBusy={_busy} glassBusy={_glassBusy}");
        _image?.Dispose();
        _image = null;

        foreach (var panel in _panels) panel.Dispose();
        _panels.Clear();

        _builtPixel = default;
        _sheetPixel = default;
        _reqPixel = default;
        _builtPath = "";
        _builtRadius = -1;
        _builtWantBlur = null;

        _externalPixels = null;
        _externalSize = default;
        _externalVersion++;
        _needsRebuild = true;
        _glassDirty = true;
        _suppressed = false;

        // 字形玻璃纹理也一起作废（先通知持有者还原 Foreground，再释放位图）
        InvalidateGlyphGlassCache();
    }

    public void Suspend()
    {
        _quality.ClearSignals();
        _suspended = true;
        ReleaseBitmaps();
    }

    public void Resume()
    {
        _suspended = false;
        if (!CanWork) return;
        SyncPixelBudget(Bounds.Size);
        TryStartRebuild(Bounds.Size);
        InvalidateVisual();
    }

    private void OnOwnerVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty && e.Property != Window.WindowStateProperty) return;
        BackgroundDiagnostics.Write("window", $"visible={_ownerWindow?.IsVisible} state={_ownerWindow?.WindowState}");
        if (CanWork) Resume();
        else ReleaseBitmaps();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var result = base.ArrangeOverride(finalSize);
        if (finalSize.Width < 2 || finalSize.Height < 2) return result;

        // 这里显式传 finalSize 而不是走 Bounds —— 排布过程中 Bounds 还是上一轮的旧值，
        // 拿旧尺寸烘出来的底图会让玻璃里的画面整体错位。
        SyncPixelBudget(finalSize);
        TryStartRebuild(finalSize);

        return result;
    }

    /// <summary>
    /// 现在这个尺寸该按多少物理像素烘东西；发现手上那批不是这个尺寸，就安排重烘。
    ///
    /// 比的是**物理像素**而不是逻辑尺寸（窗口被拖到另一块缩放倍率不同的显示器上时，
    /// 逻辑尺寸可能没变但该解的像素变了；反过来设置页那块预览逻辑尺寸抖一个像素也不改画质）。
    /// 「正在烘的那一批」也算数：不算它的话，同一批会被反复作废重来，每来一遍就是上百兆垃圾。
    /// </summary>
    private void SyncPixelBudget(Size size)
    {
        if (size.Width < 2 || size.Height < 2) return;

        var want = WantedPixelSize(size);
        if (!SamePixelBudget(_busy ? _reqPixel : _builtPixel, want))
        {
            _needsRebuild = true;
            _imageCancellation?.Cancel();
        }

        if (!SamePixelBudget(_sheetPixel, want))
        {
            _sheetPixel = want;
            _contentVersion++;
            MarkGlassDirty();
        }
    }

    /// <summary>
    /// 两套像素预算差一点点还算同一份。
    ///
    /// 以前这里是**精确相等**：差一个像素就整张 4K 重烘（几百兆的临时内存）。课前预烘是按
    /// 屏幕尺寸估的，真开窗时取整可能差一两个像素，于是刚取回来的那一套下一帧就被判成「尺寸不对」
    /// 又烘一遍 —— 预烘白干，撞的还是内存看门狗。画的时候按位图自己的尺寸落位、采样也按快照
    /// 自己的尺寸算，差这么点完全自洽，只是分辨率略微不同。
    /// 容差比 <see cref="BackdropImageSet.Matches"/> 那个 10% 紧得多：那个管的是「跨开屏拿别人的图」，
    /// 这里只是同一窗口开屏过程中的抖动。
    /// </summary>
    private static bool SamePixelBudget(PixelSize have, PixelSize want)
    {
        if (have.Width <= 0 || have.Height <= 0) return false;

        static bool Near(int a, int b) => Math.Abs(a - b) <= Math.Max(8, a / 50);
        return Near(have.Width, want.Width) && Near(have.Height, want.Height);
    }

    // 底下这几张图各自多大，一律按**物理像素**记（逻辑尺寸在设置页预览那种缩放的场合会骗人）
    private PixelSize _builtPixel;   // 手上这张底图是按多少物理像素解的
    private PixelSize _sheetPixel;   // 折射图是按多少物理像素烘的
    private PixelSize _reqPixel;     // 正在烘的那一批要多少物理像素

    /// <summary>这个逻辑尺寸该烘成多少物理像素。</summary>
    private PixelSize WantedPixelSize(Size size)
    {
        var scale = DeviceScale(size);
        return new PixelSize(Math.Max(64, (int)Math.Round(size.Width * scale)),
                             Math.Max(36, (int)Math.Round(size.Height * scale)));
    }

    /// <summary>
    /// 一个逻辑像素最后落在几个物理像素上 = 屏幕缩放 × 这一层在屏幕上被缩放的倍率。
    ///
    /// 大屏是满屏映到屏幕上，后一项是 1；设置页那块预览是 Viewbox 缩着放的，里面却装着
    /// 整屏那么大的一面 —— 不把这一层算进来，就是为一张几百像素宽的缩略图去解一张 2560 宽的底图、
    /// 再烘一张 2560 宽的折射图：白占两百来兆常驻，每换一次图还要造上百兆垃圾（CI 的内存看门狗就是这么被顶爆的）。
    /// </summary>
    private double DeviceScale(Size size)
    {
        var scale = RenderScale;

        if (size.Width < 2) return scale;

        try
        {
            if (TopLevel.GetTopLevel(this) is { } top && this.TransformToVisual(top) is { } m)
            {
                var visual = Math.Abs(m.M11);   // 这一路没有旋转，取横向缩放就够
                if (visual is >= 0.05 and <= 4) scale *= visual;
            }
        }
        catch
        {
            // 拿不到变换就只按屏幕缩放算
        }

        return scale;
    }

    private void UpdatePanelRasters(Size size)
    {
        var density = DeviceScale(size) * (_quality.Reduced ? AdaptiveGlassQuality.ReducedScale : 1);
        // 采样坐标也使用整数像素，限制极端长宽及巨型拼屏的坐标范围。
        density = Math.Min(density, Math.Sqrt(40_000_000 / Math.Max(1, size.Width * size.Height)));
        if (Math.Abs(_panelDensity - density) > 1e-6)
        {
            _panelDensity = density;
            foreach (var panel in _panels) panel.RasterScale = 0;
        }

        var quality = _quality.Reduced ? AdaptiveGlassQuality.ReducedScale : 1;
        var freePixels = (int)(BackdropImageSet.OpticalPixelLimit * quality * quality);
        double pendingArea = 0;
        foreach (var panel in _panels)
        {
            if (panel.RasterScale > 0) freePixels -= panel.RasterPixels;
            else pendingArea += panel.Rect.Width * panel.Rect.Height;
        }
        if (freePixels <= 4 || pendingArea <= 0) return;

        // 已有面板保留自己的像素预算。新出现或尺寸改变的面板只分配剩余空间，
        // 留一点余量给布局里随后出现的小面板，避免任何单块变化带动其他块重烘。
        var scale = Math.Min(_panelDensity, Math.Sqrt(freePixels * 0.96 / pendingArea));
        foreach (var panel in _panels)
        {
            if (panel.RasterScale > 0) continue;
            var area = panel.Rect.Width * panel.Rect.Height;
            int allowance = Math.Min(freePixels, (int)(freePixels * (area / pendingArea)));
            var localScale = scale;
            var pixels = RasterPixelBound(panel.Rect, localScale);
            while (allowance >= 4 && pixels > allowance)
            {
                localScale *= 0.85;
                pixels = RasterPixelBound(panel.Rect, localScale);
            }
            if (allowance >= 4)
            {
                panel.RasterScale = localScale;
                panel.RasterPixels = pixels;
                freePixels -= pixels;
            }
            pendingArea -= area;
        }
    }

    private static int RasterPixelBound(Rect rect, double scale)
        => ((int)Math.Ceiling(rect.Width * scale) + 1) * ((int)Math.Ceiling(rect.Height * scale) + 1);

    /// <summary>每次布局跑完后比一比：玻璃所在的矩形动了就重画（Avalonia 是保留式渲染，别人动了不会叫醒这一层）。</summary>
    private void OnLayoutUpdated()
    {
        if (!CanWork) return;
        if (_needsRebuild) TryStartRebuild(Bounds.Size);
        if (_glassMode == (int)GlassMode.Off) return;

        if (SyncPanels())
        {
            // 按着滑块期间矩形真的动了 → 收起玻璃、改画覆盖框（只按住不拖的话走不到这儿）
            if (_adjusting) _suppressed = true;

            MarkGlassDirty(cancelInFlight: false); // 坐标变动只让对应块重烘。
            InvalidateVisual();
        }

        if (_adjusting) return;     // 按着期间一次都不烘
        TryStartBake();
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (!CanWork || size.Width < 2 || size.Height < 2) return;

        // Render 是在 Avalonia 的渲染循环里被调用的。这个循环里**不能再对任何 Visual 标脏**
        // （InvalidateVisual 会抛 InvalidOperationException: Visual was invalidated during the render pass），
        // 所以下面一路调下去的东西要能看出「现在正在渲染」。见 Adopt 里的那一处。
        _inRenderPass = true;
        try
        {
            // 画之前再核一次倍率：排布那一刻层可能刚挂上视觉树，外面那层缩放（设置页预览的 Viewbox）
            // 还没落定，照着排布时的倍率就会烘出一张整屏大的图白占内存。这里核出来不对就当场重来一遍，
            // 大屏上这一步永远是对上的，不会多做工。
            SyncPixelBudget(size);

            if (_needsRebuild) TryStartRebuild(size);
            if (_panels.Count == 0) SyncPanels();   // 头一帧（布局钩子还没轮到）先按当前布局把块建出来
            if (_glassDirty) TryStartBake();

            if (CornerRadius == default)
            {
                RenderCore(context, size);
                return;
            }

            using (context.PushClip(new RoundedRect(new Rect(size), CornerRadius)))
                RenderCore(context, size);
        }
        finally
        {
            _inRenderPass = false;
        }
    }

    /// <summary>
    /// 当前这次调用是不是发生在 <see cref="Render"/> 里面。
    ///
    /// 课前预烘的那套图是在 <see cref="TryStartRebuild"/> 里同步挂上去的，而 TryStartRebuild 是
    /// 在 Render 里被调的 —— 那时候再标脏就会抛异常。CI 会把这个异常当成插件严重错误，
    /// 当场停掉应用，重启后还会因为 <c>CorruptPluginsDisabledLastSession</c> 把插件自动禁用
    /// （1.1.1.9 在学校上课点名那一刻报错、重启、大屏不见了，就是这个）。
    /// </summary>
    private bool _inRenderPass;

    private void RenderCore(DrawingContext context, Size size)
    {
        // 兜底底色：图还没解出来、或读不出来时，整屏就是它
        if (_image?.Sharp is not null && DrawBackground)
            context.FillRectangle(_themeBgBrush, new Rect(size));

        if (DrawBackground && _image?.Sharp is { } image)
        {
            // 「完整显示」上下/左右会空出一块。空着一条纯色不好看，改成把同一张图放大到铺满、
            // 再糊掉垫在底下 —— 壁纸播放器里那种两侧虚化填充，接缝自然。
            if (_stretch == (int)BackgroundImageStretch.Fit && _image.Blur is { } fill)
            {
                var cover = BackgroundImageMap.ComputeDestRect(
                    fill.PixelSize, size, (int)BackgroundImageStretch.FillCrop);
                if (cover.Width > 1 && cover.Height > 1)
                    context.DrawImage(fill, new Rect(ToSize(fill.PixelSize)), cover);
            }

            var dest = BackgroundImageMap.ComputeDestRect(image.PixelSize, size, _stretch);
            if (dest.Width > 1 && dest.Height > 1)
                context.DrawImage(image, new Rect(ToSize(image.PixelSize)), dest);
        }

        // 明暗遮罩：整层压暗/提亮，保证背景图再花字也读得清。
        // 背景由外面那层画（DrawBackground=false）时不能再压一遍，否则整层会二次变暗。
        var veil = _veilBrush;
        if (veil is not null && DrawBackground)
            context.FillRectangle(veil, new Rect(size));

        if (_glassMode == (int)GlassMode.Off) return;

        // 按着滑块拖动中：玻璃整层让开，只画各块的覆盖范围框
        if (_suppressed)
        {
            DrawGlassOutlines(context);
            return;
        }

        // 每块按自己的档位画：磨砂/折射要垫模糊底图，折射还要等自己的位图烘好。
        foreach (var p in _panels)
        {
            var panelMode = ModeOf(p);
            if (panelMode == GlassMode.Off) continue;

            var rr = new RoundedRect(p.Rect, p.Radius);
            if (panelMode == GlassMode.Liquid && !p.NeedsBake && p.RasterScale > 0 && p.Bitmap is { } bitmap)
            {
                DrawPanel(context, p, bitmap);
                continue;
            }

            if ((panelMode is GlassMode.Frosted or GlassMode.Liquid) && _image?.Blur is { } blur)
                DrawBlurredBackdrop(context, blur, p.Rect, rr, size, veil);

            context.DrawRectangle(_glassFill, null, rr);
        }

        // 所有玻璃底画完再画边缘，重叠时后面的底图不会盖住前面的描边。
        foreach (var p in _panels)
            context.DrawRectangle(null, _glassPen, new RoundedRect(p.Rect, p.Radius), _glassShadows);
    }

    /// <summary>
    /// 把一块烘好的折射图落到位。位图是按物理像素烘的（宽高 = 这块的四舍五入外接框），
    /// 落位就走整数设备像素：平移 <c>px / scale</c> 逻辑单位，再按 1:1 画 —— 换算回设备像素正好是
    /// 整数 <c>px</c>，不会落在半像素上被 Skia 重新采样（那样整块会发虚）。
    /// </summary>
    private static void DrawPanel(DrawingContext context, GlassPanel panel, WriteableBitmap bitmap)
    {
        var scale = panel.BakedScale;
        if (scale <= 0) return;

        var w = bitmap.PixelSize.Width / scale;
        var h = bitmap.PixelSize.Height / scale;

        using (context.PushTransform(Matrix.CreateTranslation(panel.Px / scale, panel.Py / scale)))
            context.DrawImage(bitmap, new Rect(0, 0, w, h));
    }

    /// <summary>
    /// 拖动期间替玻璃的那圈覆盖框：把每块玻璃盖住的**范围**画出来，好让用户知道玻璃到底多大。
    /// 颜色跟主题走（亮底深框 / 暗底浅框），2px 实线。
    /// </summary>
    private void DrawGlassOutlines(DrawingContext context)
    {
        var pen = new Pen(new SolidColorBrush(_chrome.IsLight
            ? Color.FromArgb(0xB0, 0x00, 0x00, 0x00)
            : Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), 2);

        foreach (var p in _panels)
            context.DrawRectangle(null, pen, new RoundedRect(p.Rect, p.Radius));
    }

    /// <summary>
    /// 往一块玻璃里画它背后的那片模糊背景。
    ///
    /// 三层的顺序必须与玻璃外一致（底色 → 图 → 遮罩），否则玻璃里外会差一档亮度：
    /// 上面那张模糊图会把整层遮罩盖掉，所以遮罩要在玻璃里重画一遍。
    /// 只画与图片相交的那部分——「完整显示」档下玻璃盖到留白处时，那片就该是纯底色。
    /// </summary>
    private void DrawBlurredBackdrop(DrawingContext context, WriteableBitmap blur, Rect glass, RoundedRect clip,
                                     Size size, IBrush? veil)
    {
        using (context.PushClip(clip))
        {
            context.FillRectangle(_themeBgBrush, glass);

            var src = BackgroundImageMap.MapToImage(glass, blur.PixelSize, size, _stretch);
            var visible = src.Intersect(new Rect(ToSize(blur.PixelSize)));
            if (visible.Width > 0.5 && visible.Height > 0.5 && src.Width > 0 && src.Height > 0)
            {
                var kx = glass.Width / src.Width;
                var ky = glass.Height / src.Height;
                var dest = new Rect(glass.X + (visible.X - src.X) * kx,
                                    glass.Y + (visible.Y - src.Y) * ky,
                                    visible.Width * kx, visible.Height * ky);
                context.DrawImage(blur, visible, dest);
            }

            if (veil is not null) context.FillRectangle(veil, glass);
        }
    }

    /// <summary>玻璃的落位（层内坐标）：控件的实测矩形四周各外放一圈。</summary>
    private GlassRect[] ComputeGlassRects(Size layerSize)
    {
        var targets = GlassTargets;
        if (targets.Count == 0) return Array.Empty<GlassRect>();

        var list = new List<GlassRect>(targets.Count);
        foreach (var t in targets)
        {
            var v = t.Visual;
            if (!v.IsEffectivelyVisible) continue;

            var b = v.Bounds;
            if (b.Width <= 0.5 || b.Height <= 0.5) continue;

            // 两个角都换算到层坐标：组件外壳自己带 RenderTransform（缩放 / 拉伸 / 位移），
            // 只换算左上角的话，放大后的玻璃还是原来那么大，会和组件错位。
            var p0 = v.TranslatePoint(default, this);
            var p1 = v.TranslatePoint(new Point(b.Width, b.Height), this);
            if (p0 is not { } a || p1 is not { } c) continue;

            var mapped = new Rect(a, c);
            var rect = new Rect(mapped.X - t.InsetX, mapped.Y - t.InsetY,
                                mapped.Width + t.InsetX * 2, mapped.Height + t.InsetY * 2);

            // 贴边的块别把玻璃画到层外去（投影本来就允许溢出，这里只管主体）
            rect = rect.Intersect(new Rect(layerSize));
            if (rect.Width <= 1 || rect.Height <= 1) continue;

            list.Add(new GlassRect(t, rect, t.Radius, t.Mode));
        }
        return list.ToArray();
    }

    private readonly record struct GlassRect(GlassTarget Target, Rect Rect, double Radius, GlassMode Mode);

    /// <summary>这一块实际生效的档位：自己的请求档位再受整层上限（自动降档）约束。</summary>
    private GlassMode ModeOf(GlassPanel panel)
        => (GlassMode)Math.Min((int)panel.Mode, _glassMode);

    /// <summary>两个矩形算不算「同一个位置」：0.5 逻辑像素以内的抖动不算（布局每帧给的浮点值不保证逐位相同）。</summary>
    private static bool SameRect(Rect a, Rect b)
        => Math.Abs(a.X - b.X) <= 0.5 && Math.Abs(a.Y - b.Y) <= 0.5
           && Math.Abs(a.Width - b.Width) <= 0.5 && Math.Abs(a.Height - b.Height) <= 0.5;

    /// <summary>
    /// 把 <see cref="_panels"/> 跟当前布局对齐：新增的块建出来、挪过的块更新矩形、
    /// 消失的块连位图一起放掉，并重新算好每块「要不要重烘」。
    ///
    /// 只做记账，一个像素都不算，所以每轮布局都能直接跑。
    /// </summary>
    /// <returns>矩形或圆角真的变过（或有块增删）时为 true。</returns>
    private bool SyncPanels()
    {
        var size = Bounds.Size;
        var entries = ComputeGlassRects(size);
        var anyGlass = _glassMode != (int)GlassMode.Off;
        var changed = false;

        var next = new List<GlassPanel>(entries.Length);
        foreach (var e in entries)
        {
            var panel = FindPanel(e.Target);
            if (panel is null)
            {
                panel = new GlassPanel { Target = e.Target, Rect = e.Rect, Radius = e.Radius, Mode = e.Mode };
                changed = true;
            }
            else if (!SameRect(panel.Rect, e.Rect) || Math.Abs(panel.Radius - e.Radius) > 0.01
                     || panel.Mode != e.Mode)
            {
                // 档位变了：这块的折射图作废（磨砂/半透明本来就用不到它）
                if (panel.Mode != e.Mode)
                {
                    panel.Mode = e.Mode;
                    panel.RasterScale = 0;
                    panel.NeedsBake = false;
                }
                if (Math.Abs(panel.Rect.Width - e.Rect.Width) > 0.5 ||
                    Math.Abs(panel.Rect.Height - e.Rect.Height) > 0.5)
                    panel.RasterScale = 0;
                panel.Rect = e.Rect;
                panel.Radius = e.Radius;
                changed = true;
            }

            next.Add(panel);
        }

        // 退场（被隐藏 / 移出清单）的块：位图立刻放掉，别留着占地方
        foreach (var panel in _panels)
        {
            if (next.Contains(panel)) continue;
            panel.Dispose();
            changed = true;
        }

        // 顺序照 GlassTargets 来：折射图先画的被后画的盖住，这个次序得稳定
        _panels.Clear();
        _panels.AddRange(next);
        if (anyGlass && size.Width >= 2 && size.Height >= 2) UpdatePanelRasters(size);

        foreach (var panel in _panels)
        {
            var needsBake = ModeOf(panel) == GlassMode.Liquid && panel.RasterScale > 0
                && (panel.Bitmap is null
                    || !SameRect(panel.Rect, panel.BakedRect)
                    || Math.Abs(panel.Radius - panel.BakedRadius) > 0.01
                    || panel.BakedVersion != _contentVersion
                    || Math.Abs(panel.BakedScale - panel.RasterScale) > 1e-9);
            if (panel.NeedsBake != needsBake) changed = true;
            panel.NeedsBake = needsBake;
        }
        return changed;
    }

    private GlassPanel? FindPanel(GlassTarget target)
    {
        foreach (var panel in _panels)
            if (ReferenceEquals(panel.Target, target)) return panel;
        return null;
    }

    private static Size ToSize(PixelSize size) => new(size.Width, size.Height);

    // ===== 画刷 =====

    private void RebuildBrushes()
    {
        var tint = _chrome.IsLight ? Colors.White : Colors.Black;
        var alpha = Math.Clamp(_glassOpacity, 0, 100) / 100.0;
        byte A(double k) => (byte)Math.Round(alpha * k * 255);

        // 竖向渐变：上端最实、往下渐淡，照 LFG 那套液态玻璃的层次
        var fill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(A(1.00), tint.R, tint.G, tint.B), 0),
                new GradientStop(Color.FromArgb(A(0.75), tint.R, tint.G, tint.B), 0.55),
                new GradientStop(Color.FromArgb(A(0.67), tint.R, tint.G, tint.B), 1),
            },
        };

        // 1px 亮边：上端亮、中间最淡、下端稍回一点，看着才像一块有厚度的玻璃
        var edge = _chrome.IsLight ? Colors.Black : Colors.White;
        var pen = new Pen(new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x40, edge.R, edge.G, edge.B), 0),
                new GradientStop(Color.FromArgb(0x10, edge.R, edge.G, edge.B), 0.5),
                new GradientStop(Color.FromArgb(0x25, edge.R, edge.G, edge.B), 1),
            },
        }, 1);

        _glassFill = fill;
        _glassPen = pen;
        // 外投影把玻璃从背景里托起来，内亮边做出「玻璃边缘有一线光」的厚度感
        _glassShadows = BoxShadows.Parse(_chrome.IsLight
            ? "0 2 16 0 #28000000, 0 0 1 0 #1F000000 inset"
            : "0 2 16 0 #30000000, 0 0 1 0 #18FFFFFF inset");

        // 留白处（「完整显示」档的上下/左右空档）垫的底色
        _themeBgBrush = new SolidColorBrush(_themeBg);

        // 明暗遮罩：整层压暗（负）或提亮（正）。拖动时每帧都会重建，一次分配无所谓。
        _veilBrush = Math.Abs(_dim) < 0.5
            ? null
            : new SolidColorBrush(_dim < 0
                ? Color.FromArgb((byte)Math.Round(Math.Abs(_dim) / 100.0 * 255), 0, 0, 0)
                : Color.FromArgb((byte)Math.Round(Math.Abs(_dim) / 100.0 * 255), 255, 255, 255));
    }

    // ===== 「真•高光折射」的那些块 =====

    /// <summary>
    /// 标脏。组件挪位、换主题、换背景、拖滑块都会调到这里，所以挂了个防抖：
    /// 拖时钟位置滑块时一帧一次的概率很高，攒 120 毫秒再算，免得白算十几遍中间态。
    /// </summary>
    private void MarkGlassDirty(bool cancelInFlight = true)
    {
        _glassDirty = true;
        if (cancelInFlight) _glassCancellation?.Cancel();
        if (!CanWork || Bounds.Width < 2 || _glassMode != (int)GlassMode.Liquid) return;

        _glassTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        if (!_glassTimer.IsEnabled)
        {
            _glassTimer.Tick -= OnGlassTimerTick;
            _glassTimer.Tick += OnGlassTimerTick;
        }
        _glassTimer.Stop();
        _glassTimer.Start();
    }

    private void OnGlassTimerTick(object? sender, EventArgs e)
    {
        _glassTimer?.Stop();
        TryStartBake();
    }

    /// <summary>
    /// 把手上「该重烘」的那几块玻璃算出来（**只算这几块**）。
    ///
    /// 纯 CPU 逐像素算，跟烘模糊底图是同一套路，所以后台线程上跑也没问题。
    /// 教室里那些弱机也扛得住：安静的时候一块都不用重算，只有真动了的那块才烧那几十 KB。
    /// </summary>
    private void TryStartBake()
    {
        if (!CanWork || _busy || _needsRebuild || _glassBusy || !_glassDirty) return;
        // 防抖计时器还在跑就等它：否则每次布局/渲染都从这里直接烘一遍，上面那个 120ms 防抖等于白搭
        if (_glassTimer is { IsEnabled: true }) return;
        // 按着滑块期间一次都不烘（松手才开新一轮）
        if (_adjusting) return;
        if (_glassMode != (int)GlassMode.Liquid) return;

        var size = Bounds.Size;
        if (size.Width < 2 || size.Height < 2) return;

        // NeedsBake 是 SyncPanels() 里按 _contentVersion 算的，而 SyncPanels() 平时只在布局
        // （OnLayoutUpdated）和「一块都还没有」时才跑。可 _contentVersion 会因为一堆不动布局的
        // 东西变：玻璃档位、透明度、折射强度、雾面、背景明暗…… 不在这里补一次，那些改动
        // 就会撞上「一块都不该烘」→ 标脏被清掉 → 玻璃一直不重画（切回液态档时直接不出图）。
        SyncPanels();

        var pending = new List<GlassPanel>();
        foreach (var panel in _panels)
            if (panel.NeedsBake) pending.Add(panel);

        if (pending.Count == 0) { _glassDirty = false; return; }

        var version = _contentVersion;

        var jobs = new List<BakeJob>(pending.Count);
        foreach (var panel in pending)
        {
            var scale = panel.RasterScale;
            var layerW = Math.Max(2, (int)Math.Round(size.Width * scale));
            var layerH = Math.Max(2, (int)Math.Round(size.Height * scale));
            // 这一块在层里的整数设备像素外接框。取整方向必须是「包住」：
            // px 往下取、右/下往上取，缓冲才装得下烘焙里那个小数偏移。
            var px = (int)Math.Floor(panel.Rect.X * scale);
            var py = (int)Math.Floor(panel.Rect.Y * scale);
            var pw = Math.Max(1, (int)Math.Ceiling(panel.Rect.Right * scale) - px);
            var ph = Math.Max(1, (int)Math.Ceiling(panel.Rect.Bottom * scale) - py);

            // 旧尺寸的图已无法对齐，先释放再分配。位置变化但尺寸相同则复用缓冲。
            if (panel.Bitmap is { } old && old.PixelSize != new PixelSize(pw, ph))
                panel.Dispose();

            jobs.Add(new BakeJob
            {
                Panel = panel,
                Rect = panel.Rect,
                Radius = panel.Radius,
                Version = version,
                Scale = scale,
                Style = BuildStyle(scale),
                Sampler = new OffsetSampler(BuildBackdrop(scale, layerW, layerH), px, py),
                Px = px,
                Py = py,
                Width = pw,
                Height = ph,
                // 玻璃左上角在这个小缓冲里的位置：**带小数**。传 0 的话玻璃形状会画在缓冲原点、
                // 与采样坐标差一个亚像素的小数，折射图案就和矢量描边错开了。
                PanelX = panel.Rect.X * scale - px,
                PanelY = panel.Rect.Y * scale - py,
                PanelWidth = panel.Rect.Width * scale,
                PanelHeight = panel.Rect.Height * scale,
                RadiusDevice = panel.Radius * scale,
                Canvas = panel.Canvas is { } c && c.Length == pw * ph ? c : null,
            });
        }

        _glassDirty = false;
        _glassBusy = true;
        _glassBatchesStarted++;
        _glassPanelsStarted += jobs.Count;

        var cancellation = _glassCancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        Task.Run(() =>
        {
            var entered = false;
            var workStarted = 0L;
            try
            {
                GlassBuildGate.Wait(token);
                entered = true;
                workStarted = Stopwatch.GetTimestamp();
                foreach (var job in jobs)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var canvas = job.Canvas ?? new uint[checked(job.Width * job.Height)];
                        Array.Clear(canvas, 0, canvas.Length);
                        LiquidGlassBaker.RenderPanel(canvas, job.Width, job.Height,
                            job.PanelX, job.PanelY, job.PanelWidth, job.PanelHeight,
                            job.RadiusDevice, job.Style, job.Sampler!, token);
                        job.Result = canvas;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { BackgroundDiagnostics.Write("glass-error", $"{job.Width}x{job.Height}", ex); }
                }
            }
            catch (OperationCanceledException) { }
            finally { if (entered) GlassBuildGate.Release(); }
            var bakeDuration = entered ? Stopwatch.GetElapsedTime(workStarted).TotalMilliseconds : 0;
            // 后台读取结束，排队等 UI 发布时不再保留旧背景的像素数组。
            foreach (var job in jobs) job.Sampler = null;

            Dispatcher.UIThread.Post(() =>
            {
                _glassBusy = false;
                if (ReferenceEquals(_glassCancellation, cancellation)) _glassCancellation = null;
                cancellation.Dispose();
                try
                {
                if (!CanWork) { ReleaseBitmaps(); return; }
                if (token.IsCancellationRequested) { _glassDirty = true; TryStartBake(); return; }
                var stale = false;
                var failed = false;
                var publishStart = Stopwatch.GetTimestamp();
                foreach (var job in jobs)
                {
                    var panel = job.Panel;

                    try
                    {
                        // 算的这段时间里它又动了 / 设置又变了：这一趟结果作废，稍后再来（下面按 stale 再标脏）。
                        // 注意这里比的是「烘的那份」对「现在这份」，所以只有真变了才算作废。
                        if (!_panels.Contains(panel)
                            || !SameRect(panel.Rect, job.Rect)
                            || Math.Abs(panel.Radius - job.Radius) > 0.01
                            || job.Version != _contentVersion
                            || Math.Abs(job.Scale - panel.RasterScale) > 1e-9)
                        {
                            stale = true;
                            continue;
                        }

                        if (job.Result is not { } result)
                        {
                            // 这一块算崩了：别再挂着 NeedsBake 一直等（那会变成每轮布局都白算一遍）
                            failed = true;
                            panel.NeedsBake = false;
                            continue;
                        }

                        // 位图也在 UI 线程上落：渲染器本来就在这个线程读它，锁与画不会打架。
                        // 尺寸没变就一直复用同一张，不重烘也不新建。
                        if (panel.Bitmap is not { } bitmap
                            || bitmap.PixelSize.Width != job.Width || bitmap.PixelSize.Height != job.Height)
                        {
                            panel.Bitmap?.Dispose();
                            panel.Bitmap = null;
                            panel.Bitmap = bitmap = new WriteableBitmap(new PixelSize(job.Width, job.Height),
                                                                        new Vector(96, 96), PixelFormat.Bgra8888,
                                                                        AlphaFormat.Premul);
                        }

                        using (var frame = bitmap.Lock())
                            CopyInto(frame, result, job.Width, job.Height);

                        panel.Canvas = result;
                        panel.Px = job.Px;
                        panel.Py = job.Py;
                        panel.BakedRect = job.Rect;
                        panel.BakedRadius = job.Radius;
                        panel.BakedVersion = job.Version;
                        panel.BakedScale = job.Scale;
                        panel.NeedsBake = false;
                    }
                    catch (Exception ex)
                    {
                        failed = true;
                        panel.Dispose();
                        panel.NeedsBake = false;
                        BackgroundDiagnostics.Write("glass-publish-error", $"{job.Width}x{job.Height}", ex);
                    }
                }

                var elapsed = bakeDuration + Stopwatch.GetElapsedTime(publishStart).TotalMilliseconds;
                if (!stale && CanLowerGlass &&
                    _quality.ObserveBake(_glassClock.Elapsed, elapsed, failed) is { } reason)
                {
                    LowerGlass(reason, $"bakeMs={elapsed:F0} failed={failed}");
                    return;
                }
                if (stale) _glassDirty = true;
                else if (failed && CanLowerGlass) MarkGlassDirty();

                InvalidateVisual();
                if (_glassDirty) TryStartBake();
                }
                finally
                {
                    foreach (var job in jobs) { job.Canvas = null; job.Result = null; }
                    jobs.Clear();
                }
            });
        });
    }

    internal void ObserveUiStall(TimeSpan now, double milliseconds)
    {
        if (milliseconds >= AdaptiveGlassQuality.StallMilliseconds &&
            CanWork && !_adjusting && CanLowerGlass && _quality.ObserveStall(now))
            LowerGlass(GlassFallbackReason.UiStall, $"uiGapMs={milliseconds:F0}");
    }

    private void LowerGlass(GlassFallbackReason reason, string detail)
    {
        var previous = (GlassMode)_glassMode;
        _quality.Lower();
        _glassMode = (int)_quality.Mode;
        _glassTimer?.Stop();
        _glassCancellation?.Cancel();
        _contentVersion++;
        _glassDirty = false;
        foreach (var panel in _panels) panel.Dispose();
        if (_quality.Reduced)
            MarkGlassDirty();
        else
        {
            _image?.ReleaseOptics(keepBlur: _quality.Mode == GlassMode.Frosted);
            if (_image is not null) _builtWantBlur = _quality.Mode == GlassMode.Frosted && _image.Blur is not null;
        }
        if (_busy && _request is { } active && !MatchesCurrent(active, Bounds.Size))
        {
            _imageCancellation?.Cancel();
            _needsRebuild = true;
        }
        BackgroundDiagnostics.Write("glass-fallback", $"from={previous} to={_quality.Mode} reason={reason} reducedResolution={_quality.Reduced} {detail}");
        InvalidateVisual();
        NotifyBackdropChanged();
        GlassFallbackApplied?.Invoke(previous, _quality.Mode, reason);
    }

    /// <summary>玻璃背后那块画面的采样器（清晰图 / 留白处的模糊填充 / 纯底色 / 明暗遮罩）。</summary>
    private LayerBackdrop BuildBackdrop(double scale, int layerW, int layerH)
    {
        var device = new Size(layerW, layerH);
        var blurImageSize = _image?.Blur?.PixelSize ?? default;
        var sharpPixels = _image?.SharpPixels;
        var sharpPixelsSize = _image?.SharpPixelsSize ?? default;
        var blurPixels = _image?.BlurPixels;

        // 折射采样必须走跟外面那张清晰图**同一套** ComputeDestRect，里外才能严丝合缝。
        return new LayerBackdrop
        {
            Sharp = sharpPixels,
            SharpSize = sharpPixelsSize,
            SharpDest = sharpPixels is null
                ? default
                : BackgroundImageMap.ComputeDestRect(sharpPixelsSize, device, _stretch),
            Blur = blurPixels,
            BlurSize = blurImageSize,
            BlurDest = blurPixels is null
                ? default
                : BackgroundImageMap.ComputeDestRect(blurImageSize, device, _stretch),
            // 留白处的填充与模糊那一路是同一张快照，别再拷一份（拷一次就是 8 MB 垃圾）
            Fill = blurPixels,
            FillSize = blurPixels is null ? default : blurImageSize,
            FillDest = blurPixels is null
                ? default
                : BackgroundImageMap.ComputeDestRect(blurImageSize, device, (int)BackgroundImageStretch.FillCrop),
            ThemeBackground = _themeBg,
            VeilAlpha = Math.Abs(_dim) < 0.5 ? 0.0 : Math.Min(1.0, Math.Abs(_dim) / 100.0),
            VeilColor = _dim < 0 ? Colors.Black : Colors.White,
            LayerWidth = layerW,
            LayerHeight = layerH,
        };
    }

    /// <summary>一块玻璃的折射图与它的缓存账。全部字段只在 UI 线程上读写。</summary>
    private sealed class GlassPanel
    {
        public required GlassTarget Target { get; init; }

        /// <summary>当前矩形（每轮布局同步一次）。</summary>
        public Rect Rect;
        public double Radius;
        /// <summary>这一块请求的档位（来自组件设置的文字材质）。</summary>
        public GlassMode Mode = GlassMode.Liquid;
        public double RasterScale;
        public int RasterPixels;

        /// <summary>手上这张位图是按哪份参数烘的；与当前值对不上就得重烘。</summary>
        public Rect BakedRect;
        public double BakedRadius = -1;
        public int BakedVersion = -1;
        public double BakedScale = -1;

        public WriteableBitmap? Bitmap;   // 这块的折射图（只有这块那么大，不是整屏）
        public uint[]? Canvas;            // 烘它的复用缓冲，尺寸跟位图一致

        /// <summary>位图外接框在层里的整数设备像素原点（落位用，见 DrawPanel）。</summary>
        public int Px;
        public int Py;

        public bool NeedsBake;

        public void Dispose()
        {
            Bitmap?.Dispose();
            Bitmap = null;
            Canvas = null;
        }
    }

    /// <summary>一趟烘焙里的一块：参数在 UI 线程上取好，后台只读它。</summary>
    private sealed class BakeJob
    {
        public required GlassPanel Panel { get; init; }
        public Rect Rect;
        public double Radius;
        public int Version;
        public double Scale;
        public LiquidGlassStyle Style;
        public IBackdropSampler? Sampler;

        public int Px;
        public int Py;
        public int Width;
        public int Height;
        public double PanelX;
        public double PanelY;
        public double PanelWidth;
        public double PanelHeight;
        public double RadiusDevice;

        public uint[]? Canvas;    // 复用的缓冲（尺寸对得上才有值）
        public uint[]? Result;    // 算出来的像素；null = 这一块算崩了
    }

    /// <summary>折射那层的参数（长度一律物理像素）。参数起点照液态玻璃那套配方来。</summary>
    private LiquidGlassStyle BuildStyle(double scale)
    {
        // 用户那条「折射强度」滑块 0~100 映射到位移量：50 是个「看得清但不晕」的中档
        var k = Math.Clamp(_refraction, 0, 100) / 100.0;

        return new LiquidGlassStyle
        {
            RefractionHeight = 22 * scale,
            RefractionAmount = 48 * k * scale,
            Dispersion = 0.04,
            HighlightWidth = 2.0 * scale,
            HighlightFalloff = 5,
            HighlightStrength = 0.5,
            LightAngle = 128 * Math.PI / 180,
            BevelLight = 0.35,
            TintAlpha = Math.Clamp(_glassOpacity, 0, 100) / 100.0 * 0.8,
            TintIsLight = _chrome.IsLight,
            // 磨砂浓度：背后那张花壁纸原样透过玻璃、压在字底下就会把字淹掉，
            // 这条滑块就是给可读性兜底的（苹果那版栽的也是这个坑）
            Frost = Math.Clamp(_frost, 0, 100) / 100.0,
            RimFrost = 0.35,
        };
    }

    /// <summary>
    /// 玻璃背后那块画面的采样器。把「清晰图 / 留白处的模糊填充 / 纯底色 / 明暗遮罩」四件事一起收掉，
    /// 烘焙那边只管问「这个坐标上背后是什么颜色」。
    /// </summary>
    private sealed class LayerBackdrop : IBackdropSampler
    {
        public uint[]? Sharp;
        public PixelSize SharpSize;
        public Rect SharpDest;

        /// <summary>同一张图的模糊副本，落位与 <see cref="Sharp"/> 完全一致。</summary>
        public uint[]? Blur;
        public PixelSize BlurSize;
        public Rect BlurDest;

        public uint[]? Fill;
        public PixelSize FillSize;
        public Rect FillDest;

        public Color ThemeBackground;
        public double VeilAlpha;
        public Color VeilColor;

        public int LayerWidth;
        public int LayerHeight;

        public ColorSample Sample(double x, double y)
            => Fetch(Sharp, SharpSize, SharpDest, x, y);

        public ColorSample SampleBlurred(double x, double y)
            => Fetch(Blur, BlurSize, BlurDest, x, y);

        private ColorSample Fetch(uint[]? pixels, PixelSize size, Rect dest, double x, double y)
        {
            // 贴边折射会把采样坐标推出层外，钳回来（等效于把边缘像素拉长，不会带出黑边）
            x = x < 0 ? 0 : x >= LayerWidth ? LayerWidth - 1 : x;
            y = y < 0 ? 0 : y >= LayerHeight ? LayerHeight - 1 : y;

            var (r, g, b) = SampleBitmap(pixels, size, dest, x, y);
            if (r < 0)
            {
                (r, g, b) = SampleBitmap(Fill, FillSize, FillDest, x, y);
                if (r < 0)
                {
                    r = ThemeBackground.R / 255.0;
                    g = ThemeBackground.G / 255.0;
                    b = ThemeBackground.B / 255.0;
                }
            }

            if (VeilAlpha > 0.001)
            {
                var vr = VeilColor.R / 255.0;
                var vg = VeilColor.G / 255.0;
                var vb = VeilColor.B / 255.0;
                r += (vr - r) * VeilAlpha;
                g += (vg - g) * VeilAlpha;
                b += (vb - b) * VeilAlpha;
            }

            return new ColorSample(r, g, b, 1);
        }
    }

    /// <summary>双线性采样。落在图外返回 (-1,-1,-1) 表示没取到。</summary>
    private static (double R, double G, double B) SampleBitmap(uint[]? pixels, PixelSize size, Rect dest,
                                                              double x, double y)
    {
        if (pixels is null || size.Width < 1 || size.Height < 1) return (-1, -1, -1);
        if (dest.Width <= 0 || dest.Height <= 0) return (-1, -1, -1);
        if (x < dest.X || x >= dest.Right || y < dest.Y || y >= dest.Bottom) return (-1, -1, -1);

        var fx = (x - dest.X) * (size.Width / dest.Width) - 0.5;
        var fy = (y - dest.Y) * (size.Height / dest.Height) - 0.5;

        var x0 = (int)Math.Floor(fx);
        var y0 = (int)Math.Floor(fy);
        var tx = fx - x0;
        var ty = fy - y0;

        var xa = Math.Clamp(x0, 0, size.Width - 1);
        var xb = Math.Clamp(x0 + 1, 0, size.Width - 1);
        var ya = Math.Clamp(y0, 0, size.Height - 1);
        var yb = Math.Clamp(y0 + 1, 0, size.Height - 1);

        var p00 = pixels[ya * size.Width + xa];
        var p10 = pixels[ya * size.Width + xb];
        var p01 = pixels[yb * size.Width + xa];
        var p11 = pixels[yb * size.Width + xb];

        var w00 = (1 - tx) * (1 - ty);
        var w10 = tx * (1 - ty);
        var w01 = (1 - tx) * ty;
        var w11 = tx * ty;

        return (Red(p00) * w00 + Red(p10) * w10 + Red(p01) * w01 + Red(p11) * w11,
                Green(p00) * w00 + Green(p10) * w10 + Green(p01) * w01 + Green(p11) * w11,
                Blue(p00) * w00 + Blue(p10) * w10 + Blue(p01) * w01 + Blue(p11) * w11);
    }

    // 位图里存的是预乘过的值，取出来要除回去，否则半透明像素会整体偏暗
    private static double Red(uint p) => Unpremultiply((p >> 16) & 0xFF, p >> 24);
    private static double Green(uint p) => Unpremultiply((p >> 8) & 0xFF, p >> 24);
    private static double Blue(uint p) => Unpremultiply(p & 0xFF, p >> 24);

    private static double Unpremultiply(uint channel, uint alpha)
        => alpha == 0 ? 0 : Math.Min(1.0, channel / (double)alpha);

    // ===== 位图：解码 + 烘模糊底图 =====

    private void RequestRebuild()
    {
        _needsRebuild = true;
        if (Bounds.Width > 1) TryStartRebuild(Bounds.Size);
    }

    private bool WantBlurNow()
        => _glassMode is (int)GlassMode.Frosted or (int)GlassMode.Liquid
           || (_stretch == (int)BackgroundImageStretch.Fit && !IsAutomaticFallback);

    private bool MatchesCurrent(BuildRequest request, Size size)
        => request.ExternalVersion == _externalVersion
           && request.Path == _imagePath && request.Stretch == _stretch
           && request.Blur == WantBlurNow() && request.CaptureSamples == ShouldCaptureSamples
           && Math.Abs(request.Radius - _blurRadius) < 0.01
           && SamePixelBudget(request.Pixels, WantedPixelSize(size));

    private void TryStartRebuild(Size size)
    {
        if (!CanWork || !_needsRebuild || size.Width < 2 || size.Height < 2 || _adjusting) return;
        if (_busy)
        {
            if (_request is { } active && !MatchesCurrent(active, size)) _imageCancellation?.Cancel();
            return;
        }
        var request = new BuildRequest(_imagePath, WantedPixelSize(size), _stretch, _blurRadius, WantBlurNow(),
            CaptureSamples: ShouldCaptureSamples, _externalPixels, _externalSize, _externalVersion);
        _needsRebuild = false;
        _request = request;
        _reqPixel = request.Pixels;
        if (request.ExternalPixels is null
            && BackdropPreloadCache.TryTake(request.Path, request.Pixels, request.Stretch, request.Radius, request.Blur) is { } ready)
        {
            if (!request.CaptureSamples) ready.ReleaseOptics(keepBlur: request.Blur);
            Adopt(ready, request.Pixels, request.Blur, request.Path, request.Radius);
            BackgroundDiagnostics.Write("build-preloaded",
                $"viewport={request.Pixels} source={ready.SourceSize} sharp={ready.Sharp?.PixelSize} opticalMiB={ready.OpticalBytes / 1048576.0:F1}");
            return;
        }
        _busy = true;
        var cancellation = _imageCancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        BackgroundDiagnostics.Write("build-start", $"pixels={request.Pixels} mode={_glassMode}");
        Task.Run(() =>
        {
            BackdropImageSet? result = null;
            Exception? failure = null;
            try
            {
                result = request.ExternalPixels is { } externalPixels
                    ? BackdropImageSet.BuildFromPixels(externalPixels, request.ExternalSize, request.Pixels,
                        request.Stretch, request.Radius, request.Blur, token, request.CaptureSamples)
                    : BackdropImageSet.Build(request.Path, request.Pixels, request.Stretch, request.Radius,
                        request.Blur, token, request.CaptureSamples);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { failure = ex; }
            Dispatcher.UIThread.Post(() =>
            {
                _busy = false;
                if (ReferenceEquals(_imageCancellation, cancellation)) _imageCancellation = null;
                cancellation.Dispose();
                var accepted = false;
                try
                {
                    if (!CanWork) return;
                    if (token.IsCancellationRequested || !MatchesCurrent(request, Bounds.Size))
                    {
                        _needsRebuild = true;
                        return;
                    }
                    if (failure is not null) BackgroundDiagnostics.Write("build-error", $"pixels={request.Pixels}", failure);
                    if (result is null) return;
                    if (result.BuildError is not null) BackgroundDiagnostics.Write("image-error", $"pixels={request.Pixels}", result.BuildError);
                    _needsRebuild = false;
                    Adopt(result, request.Pixels, request.Blur, request.Path, request.Radius);
                    accepted = true;
                    BackdropPreloadCache.ReleaseIfMatches(request.Path, request.Pixels, request.Stretch, request.Radius, request.Blur);
                    BackgroundDiagnostics.Write("build-complete",
                        $"viewport={request.Pixels} source={result.SourceSize} sharp={result.Sharp?.PixelSize} opticalMiB={result.OpticalBytes / 1048576.0:F1} mode={(GlassMode)_glassMode}");
                }
                finally
                {
                    if (!accepted) result?.Dispose();
                    result = null; // 已完成的回调不再持有旧图，即使调度器暂留委托也可回收。
                    if (CanWork)
                    {
                        TryStartRebuild(Bounds.Size);
                        TryStartBake();
                    }
                }
            });
        });
    }

    /// <summary>把烘好的一套（预烘的或自己烘的）挂上去，顶掉旧的那一套。</summary>
    private void Adopt(BackdropImageSet set, PixelSize pixels, bool wantBlur, string path, double radius)
    {
        _image?.Dispose();
        _image = set;
        _builtPixel = pixels;
        _builtWantBlur = wantBlur;
        _builtPath = path;
        _builtRadius = radius;
        _contentVersion++;   // 底下的画面换了一张：手上那些块的折射像素全不作数了
        MarkGlassDirty();

        // 正在 Render 里（课前预烘命中缓存那条路径）：这一帧本来就会拿新图重画，不需要再标脏。
        // 在渲染循环里标脏会抛 InvalidOperationException，CI 会判成插件严重错误并禁用插件。
        if (!_inRenderPass) InvalidateVisual();
        NotifyBackdropChanged();
    }

    private static unsafe void CopyInto(ILockedFramebuffer frame, uint[] pixels, int width, int height)
    {
        var stride = frame.RowBytes;
        var origin = (byte*)frame.Address;
        var rowBytes = (long)width * 4;

        fixed (uint* src = pixels)
        {
            for (var y = 0; y < height; y++)
                Buffer.MemoryCopy(src + (long)y * width, origin + (long)y * stride, rowBytes, rowBytes);
        }
    }

}
