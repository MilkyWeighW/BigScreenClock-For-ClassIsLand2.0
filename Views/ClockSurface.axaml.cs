using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.ViewModels;

namespace LargeScreenClockRevived.Views;

/// <summary>
/// 大屏时钟的全部内容。全屏窗口（<see cref="FullScreenClockWindow"/>）与设置页的预览放的都是这一份，
/// 预览只是把它等比缩小塞进预览框 —— 两边的字号、颜色、位置出自同一份布局，不可能对不上。
///
/// <see cref="IsPreview"/> = true 的那份（设置页里的）只负责「长得一样」：不往设置里写回位置、
/// 不起弹幕定时器、鼠标事件也由外层掐掉，免得预览反过来改动真实状态。
/// </summary>
public partial class ClockSurface : UserControl
{
    /// <summary>
    /// 这一份是设置页里的预览吗？
    /// 预览按真实屏幕尺寸（等比缩放到预览框里的是整个面），所以实测尺寸、行位置与大屏一模一样。
    /// </summary>
    public static readonly StyledProperty<bool> IsPreviewProperty =
        AvaloniaProperty.Register<ClockSurface, bool>(nameof(IsPreview));

    public bool IsPreview
    {
        get => GetValue(IsPreviewProperty);
        set => SetValue(IsPreviewProperty, value);
    }

    /// <summary>
    /// 设计基准宽度（默认 1920）：**只给预览宿主算布局用**，大屏本身不读它。
    ///
    /// 设置页的预览按「大屏那块屏幕的逻辑尺寸」摆放，缩小到预览框里靠 LayoutTransform；
    /// 宿主拿这两个值就知道这块面本来该有多宽/多高，从而算出正确的缩放比例。
    /// 默认 1920×1080 保证没接这一项的旧宿主行为不变。
    /// </summary>
    public static readonly StyledProperty<double> SurfaceDesignWidthProperty =
        AvaloniaProperty.Register<ClockSurface, double>(nameof(SurfaceDesignWidth), 1920d);

    public double SurfaceDesignWidth
    {
        get => GetValue(SurfaceDesignWidthProperty);
        set => SetValue(SurfaceDesignWidthProperty, value);
    }

    /// <summary>设计基准高度（默认 1080），用途见 <see cref="SurfaceDesignWidth"/>。</summary>
    public static readonly StyledProperty<double> SurfaceDesignHeightProperty =
        AvaloniaProperty.Register<ClockSurface, double>(nameof(SurfaceDesignHeight), 1080d);

    public double SurfaceDesignHeight
    {
        get => GetValue(SurfaceDesignHeightProperty);
        set => SetValue(SurfaceDesignHeightProperty, value);
    }

    /// <summary>
    /// 内容层（时钟/日期/组件所在的整层）：供调试、截图工具单独取这一层用。
    /// 命名不叫 ContentLayer 是为了不和 XAML 里 x:Name 生成的同名字段冲突。
    /// </summary>
    public Control ContentLayerRoot => ContentLayer;

    /// <summary>
    /// 背景层本身：全屏窗口按背景类型（原生模糊 / 网页背景）切换窗口透明与 DWM 模糊时，
    /// 需要拿它问「这一种背景要不要窗口透明」（BackgroundLayer.NeedsTransparentWindow）。
    /// 只读暴露：外面只能读取/调用它的方法，换不了这一层。
    /// </summary>
    public new BackgroundLayer Background => BackLayer;

    /// <summary>
    /// 背景层的圆角。大屏全屏时是 0；设置页的预览是一张圆角卡片，要设成和卡片一样的圆角，
    /// 否则背景图会在卡片四角露出方角（Border 的 ClipToBounds 只裁矩形，不裁圆角）。
    /// </summary>
    public CornerRadius BackdropCornerRadius
    {
        get => BackLayer.CornerRadius;
        set => BackLayer.CornerRadius = value;
    }

    public ClockSurface()
    {
        InitializeComponent();

        SizeChanged += (_, _) =>
        {
            UpdateSizeDependentLayout();
            ScheduleGlassCapture();   // 玻璃采样的背景快照按大屏尺寸拍，尺寸变了要重拍
        };
        DataContextChanged += (_, _) =>
        {
            UpdateSizeDependentLayout();
            SetupBackdrop();
            UpdatePreviewPlaceholders();
            SyncVolumeSegments();
            SyncStickerHosts();
            ApplyComponentVisibility();
            ApplyComponentOrder();
        };

        // 时钟/音量条的上下位置：主体区或两块自身的尺寸一变（换字号、开关注音条、内容行数变化）就重算
        // 地震提醒的「左右绽开」：横向从中间展开，不从下往上冒。
        // 显示与否在外层那格上（整屏正中的覆盖层），卡片本身一直存在，所以盯的是外层。
        EarthquakeAlertBlock.RenderTransformOrigin = RelativePoint.Center;
        EarthquakeAlertLayer.PropertyChanged += OnEarthquakeAlertPropertyChanged;

        BodyArea.SizeChanged += (_, _) => ApplyBodyPositions();
        // 时钟整条（四段 + 分隔符）一起量：任一子段落显隐/字号变化都会让 ClockStrip 重新量尺寸，
        // 所以听整条的 SizeChanged 就够了，不必逐个监听四个段。
        ClockStrip.SizeChanged += (_, _) => ApplyBodyPositions();
        VolumePanel.SizeChanged += (_, _) => ApplyBodyPositions();
        VolumeHost.SizeChanged += (_, _) => ApplyBodyPositions();
        Loaded += (_, _) => ApplyBodyPositions();
        Loaded += (_, _) => ScheduleGlassCapture();
        Loaded += (_, _) => UpdatePreviewPlaceholders();
        Loaded += (_, _) =>
        {
            // 重新进可视树时把贴纸位图补回来（离开时全放掉了，见 UnhookSignals）
            SyncStickerHosts();
            SyncVolumeSegments();
            ApplyComponentVisibility();
            ApplyComponentOrder();
        };
    }

    // ===== 生命周期：挂上/摘掉那几根「全局事件」的线 =====

    // Plugin.Settings 与 ViewModel 都是长命的单例，挂上去的处理器会让它们反过来攥住这一整棵
    // 视觉树。设置页每打开一次就新建一个 ClockSurface（预览那份），不摘线的话每开一次就漏一整份
    // 控件树 + 背景层的位图，而且之后每次改设置都要多跑一遍 —— 内存一路涨、界面一路钝。
    // 所以挂线只在真正进了视觉树时做，离开时全部摘掉（大屏窗口只是最小化、不脱离树，不受影响）。

    private bool _settingsHooked;
    private FullScreenClockViewModel? _hookedVm;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        HookSignals();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        UnhookSignals();
    }

    private void HookSignals()
    {
        if (!_settingsHooked && Plugin.Settings is { } settings)
        {
            settings.PropertyChanged += OnPluginSettingsChanged;
            _settingsHooked = true;
        }

        if (_hookedVm is null && DataContext is FullScreenClockViewModel vm)
        {
            vm.PropertyChanged += OnClockViewModelPropertyChanged;
            vm.NoisyDisplaySegments.CollectionChanged += OnNoisySegmentsChanged;
            _hookedVm = vm;
        }
    }

    private void UnhookSignals()
    {
        if (_settingsHooked && Plugin.Settings is { } settings)
            settings.PropertyChanged -= OnPluginSettingsChanged;
        _settingsHooked = false;

        if (_hookedVm is { } vm)
        {
            vm.PropertyChanged -= OnClockViewModelPropertyChanged;
            vm.NoisyDisplaySegments.CollectionChanged -= OnNoisySegmentsChanged;
        }
        _hookedVm = null;

        // 贴纸位图与实例监听随这一份面一起放掉：设置页每打开一次就新建一个 ClockSurface（预览那份），
        // 不放的话每开一次设置页就多留一份原图大小的位图，还挂着长命的设置对象。
        UnhookStickerInstances();
        ReleaseAllStickerBitmaps();

        // 音量分段条上挂的绑定随这一份面一起摘掉：段对象活在长命的 VM 里，
        // 不摘的话每开一次设置页预览就多留一份控件树。
        DisposeVolumeSegmentBindings();
        CancelContentIntro();
        StopContentIntroFade();
    }

    private void OnNoisySegmentsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        => UpdatePreviewPlaceholders();

    private void OnPluginSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // 贴纸：换图/换填充方式/增删实例后重新同步（换图要重新解码，删实例要摘掉组件壳）。
        // 实例内部的 PropertyChanged 与集合变更都会被 PluginSettings 冒泡成一次 ImageInstances 通知，
        // 这里接住就够了，不用自己再挂一遍集合事件。
        // 旧版单图字段已不再参与渲染（见 ResolveStickerSources），这里也就没必要再听它。
        if (e.PropertyName is nameof(PluginSettings.ImageInstances))
        {
            SyncStickerHosts();
            ApplyComponentVisibility();
            return;
        }

        // 组件页（启用/排序/大小/位置）改的是 ComponentLayout 字典里的对象；
        // PluginSettings 会在任何一份布局变动时冒泡一个 ComponentLayouts 通知，这里接住：
        // 显隐与分区顺序重算，位置再排一遍（大小/位置本身由 ComponentHost 自己跟）。
        if (e.PropertyName is nameof(PluginSettings.ComponentLayouts))
        {
            ApplyComponentVisibility();
            ApplyComponentOrder();
            ApplyBodyPositions();
            return;
        }

        // 设置页拖滑块改的是同一个 PluginSettings 实例 → 立刻重排，不用等重开窗口
        if (e.PropertyName is nameof(PluginSettings.ClockPositionPercent)
            or nameof(PluginSettings.VolumePositionPercent)
            or nameof(PluginSettings.ShowDecibelMeter))
        {
            ApplyBodyPositions();
            UpdatePreviewPlaceholders();
            return;
        }

        // 预览里的假内容跟着这两项开关走；不涉及背景层，不用重绘背景
        if (e.PropertyName is nameof(PluginSettings.ShowNoisyCounter)
            or nameof(PluginSettings.ShowCourseInfo))
        {
            UpdatePreviewPlaceholders();
            return;
        }

        OnBackdropSettingsChanged(sender, e);
    }

    // ===== 背景层 =====

    /// <summary>背景层只初始化一次（DataContext 可能来不止一次）。</summary>
    private bool _backdropBound;

    /// <summary>
    /// 当前这一轮内容层开屏的令牌。快速 Hide→Show 时旧轮可能还挂在背景层时间线上：
    /// 新一轮开始 / PrepareIntro / 离开视觉树都会 Cancel 旧令牌，旧轮醒过来一检查就直接退出，
    /// 不会再把 ContentLayer 置 1，也不会再起第二条淡入定时器（以前那个 _introRunning 布尔门会直接
    /// 吞掉第二次开屏，导致内容层一直停在 0）。
    /// </summary>
    private CancellationTokenSource? _contentIntroCts;

    /// <summary>
    /// 接上背景层：套一次静态值，并挂好「设置页改了背景相关项 → 立刻生效」这条线。
    ///
    /// 背景层不参与布局（组件的 Margin / 尺寸一个都没动），ApplyBodyPositions 那套定位与写回不受影响。
    /// </summary>
    private void SetupBackdrop()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;

        if (!_backdropBound)
        {
            _backdropBound = true;

            // 设置页里改背景相关项 → 立刻生效，不用重开窗口。
            // 挂线统一走 HookSignals（进视觉树时挂、离开时摘）。
            HookSignals();
        }

        // 文字材质不再是「垫在文字后面的面板」：这一层只提供字形纹理烘焙服务，
        // 一块面板目标都不登记、也不画任何面板（面板登记已在 ComponentHost 里整体拆除）。
        Backdrop.GlassTargets = Array.Empty<GlassTarget>();

        ApplyButtonHalo();
        ApplyBackdrop();
    }

    /// <summary>
    /// 窗口显示之前调用：先把内容层收起来，避免窗口出现的第一帧把整个界面「闪」出来。
    /// 真正的开屏过渡仍由 <see cref="BeginIntro"/> 驱动；窗口没走过渡（比如预览）时不会被这个影响。
    /// </summary>
    public void PrepareIntro()
    {
        if (IsPreview) return;
        // 作废还在等背景层的那一轮：它的 await 醒来后不能再动 ContentLayer。
        CancelContentIntro();
        StopContentIntroFade();
        // 只负责瞬时收起：淡入改由 PlayIntroAsync 用 DispatcherTimer 显式驱动，
        // 不再给 ContentLayer 挂 Transitions —— 那份过渡很容易被别处（合理地）清掉，表现就是硬切。
        ContentLayer.Opacity = 0;
        // 背景层同样瞬时收掉：否则第二次开屏的第一帧会先露出上一轮的壁纸，再开始过渡。
        BackLayer.PrepareForIntro();
    }

    /// <summary>
    /// 由全屏窗口在「窗口显示之后」显式调用，每次显示都重演一遍开屏过渡。
    /// <paramref name="priorScreenshot"/> 是窗口显示前拍好的当前屏幕（干净、不含大屏自己）。
    /// </summary>
    public void BeginIntro(Bitmap? priorScreenshot)
    {
        _ = PlayIntroAsync(priorScreenshot);
    }

    /// <summary>
    /// 开屏过渡：设置页预览不演。
    /// 背景层负责「截图压暗 → 交叉淡入新背景」，这里负责让整层内容跟着一起淡入。
    /// 动画时长跟着设置里的「动画速率」走。
    /// </summary>
    private async Task PlayIntroAsync(Bitmap? priorScreenshot)
    {
        if (IsPreview) return;

        // 新一次开屏直接覆盖旧流程（快速 Hide→Show 时上一轮可能还等在背景层时间线上）。
        // 旧轮的回调与 await 之后都会检查自己那枚令牌，被取消就什么都不做；
        // 这样既不会吞掉第二次开屏，也不会出现两套淡入定时器同时改 ContentLayer。
        CancelContentIntro();
        var cts = new CancellationTokenSource();
        _contentIntroCts = cts;

        if (Plugin.Settings is not { } settings)
        {
            // 没有设置就演不了：别把内容层留在隐藏状态，直接显示
            try
            {
                StopContentIntroFade();
                ContentLayer.Opacity = 1;
            }
            finally
            {
                FinishContentIntro(cts);
            }
            return;
        }

        var fadeMs = Math.Max(16, (int)Math.Round(520 / Math.Clamp(settings.AnimationSpeed, 0.5, 2.0)));
        try
        {
            StopContentIntroFade();
            ContentLayer.Opacity = 0;
            await BackLayer.PlayIntroAsync(settings, () =>
            {
                // 被新一轮开屏 / PrepareIntro 取代：旧轮的回调不许再动内容层。
                if (cts.IsCancellationRequested) return;
                StartContentIntroFade(fadeMs);
            }, priorScreenshot);

            // 这一轮已经被取代：后面的兜底不能再动内容层，否则会把新轮的淡入打回去/再起一条定时器。
            if (cts.IsCancellationRequested) return;

            // 兜底：背景过渡被中途取消（窗口又 Hide 了等）时回调可能没跑到，
            // 别让内容层一直停在隐藏状态。只在「淡入根本没开始」时补一次 ——
            // 定时器已经在跑就别重开（重开会把 opacity 从当前值拉回 0 再淡一遍，看着像闪一下）。
            if (_contentIntroTimer is null && ContentLayer.Opacity < 0.99) StartContentIntroFade(fadeMs);

            // 开屏时背景可能还在淡入：等它演完再拍一张真实背景给玻璃采样
            ScheduleGlassCapture();
        }
        catch (Exception ex)
        {
            // 任何异常都不能把内容层留在 0（大屏看起来会像没画东西）：记录后直接显示。
            BackgroundDiagnostics.Write("intro-error", "content-intro", ex);
            if (!cts.IsCancellationRequested)
            {
                StopContentIntroFade();
                ContentLayer.Opacity = 1;
            }
        }
        finally
        {
            // 只有「仍是当前这一轮」才收尾：被取代的旧轮不能清掉新一轮的令牌。
            if (ReferenceEquals(_contentIntroCts, cts))
            {
                _contentIntroCts = null;

                // 这一轮已到终点，内容层必须可见：淡入定时器还在跑就让它自己走到 1（别在这里硬置 1
                // 打断一次正常淡入）；只有根本没在跑、又还藏着时才直接显示，保证任何路径都不会停在 0。
                if (_contentIntroTimer is null && ContentLayer.Opacity < 0.99)
                {
                    StopContentIntroFade();
                    ContentLayer.Opacity = 1;
                }
            }
            cts.Dispose();
        }
    }

    /// <summary>内容层淡入的驱动定时器（16ms 一帧，把 Opacity 从 0 推到 1）。</summary>
    private DispatcherTimer? _contentIntroTimer;

    /// <summary>
    /// 显式驱动内容层淡入：每 16ms 按 <see cref="CubicEaseOut"/> 把 ContentLayer.Opacity 从 0 推到 1，
    /// 到点后停在 1 并停表。
    ///
    /// 为什么不用 Transitions：ContentLayer 上那份过渡会被 PrepareIntro / 重新开屏 / 别处的
    /// Transitions 赋值清掉，一被清掉就「啪」地硬切，也就是用户反馈的「开屏动画又丢了」。
    /// 现在只有这个定时器在改透明度，谁清谁都不影响。时间基准用 Stopwatch（不数 Tick），掉帧不会拉长总时长。
    /// </summary>
    private void StartContentIntroFade(int durationMs)
    {
        StopContentIntroFade();

        if (durationMs <= 0)
        {
            ContentLayer.Opacity = 1;
            return;
        }

        var easing = new CubicEaseOut();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            var t = Math.Clamp(elapsed.Elapsed.TotalMilliseconds / durationMs, 0.0, 1.0);
            ContentLayer.Opacity = t >= 1.0 ? 1.0 : easing.Ease(t);
            if (t >= 1.0) StopContentIntroFade();
        };
        _contentIntroTimer = timer;
        timer.Start();
    }

    /// <summary>停掉内容层淡入定时器（重开屏 / 这份面离树时调用，避免留下悬挂回调）。</summary>
    private void StopContentIntroFade()
    {
        _contentIntroTimer?.Stop();
        _contentIntroTimer = null;
    }

    /// <summary>
    /// 作废「当前这一轮内容层开屏」：取消它的令牌并清掉「在跑」的标记。
    /// 被取消的那一轮醒过来后既不会改 ContentLayer，也不会再起淡入定时器；
    /// 它自己持有的令牌实例仍由它的 finally 负责 Dispose。
    /// </summary>
    private void CancelContentIntro()
    {
        var cts = _contentIntroCts;
        _contentIntroCts = null;
        if (cts is null) return;
        try { cts.Cancel(); }
        catch { /* 已经 Dispose 过：忽略 */ }
    }

    /// <summary>收尾一轮开屏：只清自己那枚令牌（被取代的旧轮不碰新轮的），并释放令牌。</summary>
    private void FinishContentIntro(CancellationTokenSource cts)
    {
        if (ReferenceEquals(_contentIntroCts, cts))
            _contentIntroCts = null;
        cts.Dispose();
    }

    // ===== 组件的显隐与分区内顺序 =====

    /// <summary>
    /// 每个组件最终的显隐 = 「设置里这个组件的启用开关」与「这一刻它该不该出现」（VM 的显示条件）的与。
    /// 两件事都落在外壳 <see cref="ComponentHost"/> 的 IsVisible 上（不能只隐藏内层：StackPanel 的
    /// Spacing 会把零宽的孩子也算进去，关掉一个会留下一条空档）。
    /// </summary>
    private void ApplyComponentVisibility()
    {
        var settings = Plugin.Settings;
        var vm = DataContext as FullScreenClockViewModel;

        void Set(ComponentHost host, Func<FullScreenClockViewModel, bool>? condition)
        {
            var enabled = settings is null || settings.GetComponentLayout(host.ComponentId).Enabled;
            var wanted = condition is null || (vm is not null && condition(vm));
            host.IsVisible = enabled && wanted;
        }

        // 时钟四段各有自己的启用开关；分隔符不参与组件布局，只在相邻两段都显示时跟着出现
        Set(HourHost, null);
        Set(MinuteHost, null);
        Set(SecondHost, null);
        Set(MillisecondHost, null);
        UpdateClockSeparators();

        // 日期 / 吵闹计数没有额外的显隐条件，只看启用开关
        Set(DateHost, null);
        Set(CounterHost, null);

        Set(WeatherHost, v => v.ShowWeatherInFirstRow);
        Set(RainHost, v => v.ShowRainMergedInFirstRow);
        Set(CountdownHost, v => v.ShowCountdownMergedInFirstRow);
        Set(TextHost, v => v.ShowTextMergedInFirstRow);
        Set(AlertDetailHost, v => v.HasExpandedAlert);
        Set(EarthquakeHost, v => v.ShowEarthquakeAlert);

        // 下面这几个的「开不开」已经收口到组件自己的启用开关（旧配置在启动时迁移成 Enabled），
        // 大屏侧只负责按时隐藏，不再看旧的 ShowXxx 设置。
        Set(VolumeHost, null);
        Set(CourseHost, null);
        Set(ReminderPanelHost, null);
        Set(ProgressHost, null);

        // 贴纸：每个实例各自看「自己的启用开关 + 有没有图」，没图/坏图不留空壳
        SetStickerVisibility();
    }

    // ===== 音量胶囊分段条 =====

    /// <summary>音量分段条上每个控件对应的数据段（固定 5 段：安静/良好/一般/吵闹/嘈杂）。</summary>
    private readonly List<VolumeSegmentItem> _volumeSegmentItems = new();

    /// <summary>每段上挂的绑定；重建 / 这份面离树时统一摘掉，避免长命的段对象攥住控件。</summary>
    private readonly List<IDisposable> _volumeSegmentBindings = new();

    /// <summary>
    /// 把 VM 的五档分段同步成控件。段数固定为 5，只有换 DataContext 时才重建；平时什么都不做：
    /// 各段的 Weight / Fill 由绑定自己更新，<see cref="VolumeSegmentBorder"/> 上的
    /// Transitions 负责宽度与颜色的平滑过渡。段里不放任何子控件（没有文字），只画底色。
    /// </summary>
    private void SyncVolumeSegments()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;

        var segments = vm.VolumeSegments;
        if (_volumeSegmentItems.Count == segments.Count)
        {
            var same = true;
            for (var i = 0; i < segments.Count; i++)
            {
                if (ReferenceEquals(_volumeSegmentItems[i], segments[i])) continue;
                same = false;
                break;
            }
            if (same) return;
        }

        DisposeVolumeSegmentBindings();
        VolumeSegmentBar.Children.Clear();

        foreach (var segment in segments)
        {
            // 一根细线：段里不放文字/子控件，只有底色（已到段=档位色、未到段=20% 透明度的灰）。
            var border = new VolumeSegmentBorder();
            _volumeSegmentBindings.Add(border.Bind(VolumeSegmentBorder.WeightProperty,
                new Binding(nameof(VolumeSegmentItem.Weight)) { Source = segment }));
            _volumeSegmentBindings.Add(border.Bind(Border.BackgroundProperty,
                new Binding(nameof(VolumeSegmentItem.Fill)) { Source = segment }));
            _volumeSegmentBindings.Add(border.Bind(Border.CornerRadiusProperty,
                new Binding(nameof(VolumeSegmentItem.CornerRadius)) { Source = segment }));

            _volumeSegmentItems.Add(segment);
            VolumeSegmentBar.Children.Add(border);
        }
    }

    /// <summary>摘掉音量分段条上的全部绑定并清空控件（换 DataContext / 这份面离树时调用）。</summary>
    private void DisposeVolumeSegmentBindings()
    {
        foreach (var binding in _volumeSegmentBindings) binding.Dispose();
        _volumeSegmentBindings.Clear();
        _volumeSegmentItems.Clear();
        VolumeSegmentBar.Children.Clear();
    }

    // ===== 贴纸（自定义图片组件，1.4.0.0 起支持多个实例）=====
    //
    // 1.3.1.1 只有一个固定 ImageHost + 一张 CustomImageFile。1.4.0.0 起**只认贴纸实例**：
    //   * 每个 Plugin.Settings.ImageInstances 里的实例生成一个 ComponentHost（自带 ComponentId =
    //     "image:<实例id>"），每个实例因此有自己的布局键，位置/大小/不透明度互不影响；
    //   * 旧的单图字段（CustomImageFile）不再参与大屏渲染：老配置在启动时已经迁移成一个贴纸实例，
    //     继续读旧字段会让「贴纸」与「自定义图片」两份逻辑同时画同一张图（用户实测就是两张图重叠）；
    //   * 位图按**文件路径**缓存：同一张图被多个实例引用时只解码一份；实例删掉/换图后，
    //     没有被任何实例引用的位图延后一帧释放（渲染线程可能还在读）。

    /// <summary>一个贴纸实例在大屏上的可视部分（外壳 + 图片 + 当前状态）。</summary>
    private sealed class StickerVisual
    {
        public required ComponentHost Host { get; init; }
        public required Image Image { get; init; }
        public required string ComponentId { get; init; }
        public string? Path { get; set; }
        public bool Available { get; set; }
    }

    private readonly Dictionary<string, StickerVisual> _stickers = new(StringComparer.Ordinal);

    /// <summary>路径 → 已解码位图。多实例共用一张图时只解码一次，拖滑块不会反复读盘。</summary>
    private readonly Dictionary<string, Bitmap> _stickerBitmaps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>已经挂上 PropertyChanged 的贴纸实例（见 <see cref="HookStickerInstances"/>）。</summary>
    private readonly HashSet<ImageInstance> _hookedStickerInstances = new();

    /// <summary>填充方式：0 完整显示 / 1 铺满裁切 / 2 拉伸（与设置页下拉一致）。</summary>
    private static Stretch ToStretch(int value) => value switch
    {
        1 => Stretch.UniformToFill,
        2 => Stretch.Fill,
        _ => Stretch.Uniform,
    };

    /// <summary>
    /// 算出这一刻该画哪些图：**只按贴纸实例列表**。
    /// 旧版单图字段不再参与渲染 —— 1.4.0.0 启动时已把它迁移成一个贴纸实例；
    /// 两边都读会让同一张图被画两遍（贴纸叠在旧的「自定义图片」组件上，用户看到的就是两张图重叠）。
    /// </summary>
    private List<(string ComponentId, string? Path, int Stretch)> ResolveStickerSources()
    {
        var sources = new List<(string, string?, int)>();
        if (Plugin.Settings is not { } settings) return sources;

        foreach (var instance in settings.ImageInstances)
            sources.Add((instance.ComponentId, ComponentImageStore.ResolvePath(instance.File), instance.Stretch));

        return sources;
    }

    /// <summary>
    /// 让贴纸层和设置里的实例列表对齐：多了就建壳、少了就摘壳、换图就换位图。
    /// 增删实例、换图、改填充方式都会走到这里（设置对象把这些变化冒泡成一次 ImageInstances 通知）。
    /// </summary>
    private void SyncStickerHosts()
    {
        // 实例自己的 File/Stretch 变化也要能立刻反映到画面上。
        // 这里不禁依赖 PluginSettings 的冒泡：从 Settings.json 反序列化出来的实例不一定被
        // 设置对象订阅过（那边只订阅了新加入集合的实例），这里自己挂一份最稳。
        HookStickerInstances();

        var sources = ResolveStickerSources();
        var wanted = new HashSet<string>(sources.Select(s => s.ComponentId), StringComparer.Ordinal);

        // 先摘掉已经不存在的实例：连外壳一起从贴纸层移走，不留看不见的空壳
        foreach (var id in _stickers.Keys.Where(id => !wanted.Contains(id)).ToList())
        {
            var removed = _stickers[id];
            StickerLayer.Children.Remove(removed.Host);
            removed.Image.Source = null;
            _stickers.Remove(id);
        }

        foreach (var source in sources)
        {
            if (!_stickers.TryGetValue(source.ComponentId, out var visual))
            {
                // 枚举写全名：ClockSurface 自己也有 HorizontalAlignment/VerticalAlignment 属性，
                // 不限定类型名的话左边会被解析成 this.HorizontalAlignment（实例属性）。
                var host = new ComponentHost
                {
                    ComponentId = source.ComponentId,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    // 与 1.3.1.1 的单图默认位置一致：主体区右侧居中、右边留 40
                    Margin = new Thickness(0, 0, 40, 0),
                    IsHitTestVisible = false,
                };
                var image = new Image
                {
                    Stretch = ToStretch(source.Stretch),
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                };
                host.Content = image;
                StickerLayer.Children.Add(host);
                visual = new StickerVisual { Host = host, Image = image, ComponentId = source.ComponentId };
                _stickers[source.ComponentId] = visual;
            }

            visual.Image.Stretch = ToStretch(source.Stretch);
            visual.Path = source.Path;

            var bitmap = GetStickerBitmap(source.Path);
            visual.Available = bitmap is not null;
            if (!ReferenceEquals(visual.Image.Source, bitmap)) visual.Image.Source = bitmap;

            ApplyStickerSize(visual);
        }

        ReleaseUnusedStickerBitmaps();
        SetStickerVisibility();
    }

    /// <summary>让「已挂监听的实例集合」与设置里的 ImageInstances 对齐（多退少补）。</summary>
    private void HookStickerInstances()
    {
        if (Plugin.Settings is not { } settings) return;

        var current = new HashSet<ImageInstance>(settings.ImageInstances);

        foreach (var instance in _hookedStickerInstances.Where(i => !current.Contains(i)).ToList())
        {
            instance.PropertyChanged -= OnStickerInstancePropertyChanged;
            _hookedStickerInstances.Remove(instance);
        }

        foreach (var instance in current.Where(i => !_hookedStickerInstances.Contains(i)))
        {
            instance.PropertyChanged += OnStickerInstancePropertyChanged;
            _hookedStickerInstances.Add(instance);
        }
    }

    /// <summary>摘掉所有实例监听（离开可视树时调用，别让长命的设置对象攥住这一份面）。</summary>
    private void UnhookStickerInstances()
    {
        foreach (var instance in _hookedStickerInstances)
            instance.PropertyChanged -= OnStickerInstancePropertyChanged;
        _hookedStickerInstances.Clear();
    }

    /// <summary>贴纸实例换了图/改了填充方式 → 重新同步（换图要重新解码）。</summary>
    private void OnStickerInstancePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ImageInstance.File)
            or nameof(ImageInstance.Stretch)
            or null
            or "")
        {
            SyncStickerHosts();
        }
    }

    /// <summary>取（并缓存）一张图的位图；读不出来返回 null —— 坏图当没选图，别让整面墙跟着崩。</summary>
    private Bitmap? GetStickerBitmap(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (_stickerBitmaps.TryGetValue(path, out var cached)) return cached;

        try
        {
            // 贴纸是用户自选的图片，可能是一张几千万像素的原图：直接 new Bitmap 会把整张解到内存里。
            // 先读文件头拿源尺寸，比屏幕（逻辑宽）还大才按宽解码——和壁纸那条「绝不放大」的规矩一致。
            using var stream = File.OpenRead(path);
            var sourceSize = ImageHeader.ReadSize(stream);
            stream.Position = 0;

            var maxWidth = Math.Max(256, (int)Math.Round(Bounds.Width > 0 ? Bounds.Width : 1920));
            var bitmap = sourceSize is { } size && size.Width > maxWidth
                ? Bitmap.DecodeToWidth(stream, maxWidth, BitmapInterpolationMode.HighQuality)
                : new Bitmap(stream);

            _stickerBitmaps[path] = bitmap;
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>释放已经没有实例引用的位图（延后一帧：渲染线程可能还在读）。</summary>
    private void ReleaseUnusedStickerBitmaps()
    {
        if (_stickerBitmaps.Count == 0) return;

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var visual in _stickers.Values)
        {
            if (!string.IsNullOrWhiteSpace(visual.Path)) used.Add(visual.Path);
        }

        // 1.4.0.1 为修「Bitmap 空引用崩溃」把所有 Dispose 删了、只丢引用等 GC；
        // 但 4K 上一张原图很大，GC 不紧不慢，反复开关大屏就会攒内存。
        // 现在改成「先断引用（移出缓存；对应 Image.Source 在移除实例时已置空），
        // 再排到 UI 线程后台空闲时安全释放」——既不释放还挂在 Image.Source 上的位图（崩溃根因），
        // 也不用干等 GC。
        var released = new List<Bitmap>();
        foreach (var path in _stickerBitmaps.Keys.Where(path => !used.Contains(path)).ToList())
        {
            if (_stickerBitmaps.Remove(path, out var bitmap) && bitmap is not null)
                released.Add(bitmap);
        }

        foreach (var bitmap in released)
            DisposeBitmapWhenDetached(bitmap);
    }

    /// <summary>整面内容层离开可视树时把贴纸位图全放掉：设置页预览每开一次都会建一份新的面。</summary>
    private void ReleaseAllStickerBitmaps()
    {
        // 先把视觉树里的引用全部断掉（贴纸的 Source 是直接赋值的，没有绑定需要还原）：
        // 这是「先断引用、下一轮再 Dispose」里的第一步，缺了它下面就会释放正被渲染线程读取的位图。
        foreach (var visual in _stickers.Values)
            visual.Image.Source = null;

        if (_stickerBitmaps.Count == 0) return;

        var bitmaps = _stickerBitmaps.Values.ToList();
        _stickerBitmaps.Clear();

        foreach (var bitmap in bitmaps)
            DisposeBitmapWhenDetached(bitmap);
    }

    /// <summary>
    /// 安全释放一张贴纸位图：排到 UI 线程后台优先级、并且在真正 Dispose 前再查一遍引用，
    /// 确认这一刻没有任何 Image.Source 还挂着它。1.4.0.1 的崩溃正是「还挂在 Image.Source 上就释放」，
    /// 只断引用又会让大图永远等 GC；两步合起来才既安全又能真降内存。
    /// </summary>
    private void DisposeBitmapWhenDetached(Bitmap? bitmap)
    {
        if (bitmap is null) return;

        Dispatcher.UIThread.Post(() =>
        {
            foreach (var visual in _stickers.Values)
            {
                if (ReferenceEquals(visual.Image.Source, bitmap))
                    return;   // 又被某个 Image 挂回去了（同图复用）：这一轮不释放
            }

            try { bitmap.Dispose(); } catch { /* 已被别处释放：忽略 */ }
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// 贴纸尺寸：按屏幕宽度的 30% 作基准边长、保持原图长宽比（再大靠组件的「大小倍率」放大），
    /// 高度不超过屏幕六成，免得一张竖图顶到顶栏 —— 与 1.3.1.1 的算法完全一致。
    /// </summary>
    private void ApplyStickerSize(StickerVisual visual)
    {
        if (visual.Image.Source is not Bitmap bitmap) return;
        if (bitmap.PixelSize is not { Width: > 0, Height: > 0 } pixel) return;
        if (Bounds.Width <= 0) return;   // 还没量出尺寸，等下一次 SizeChanged

        var baseWidth = Math.Max(80, Bounds.Width * 0.30);
        var width = baseWidth;
        var height = baseWidth * pixel.Height / pixel.Width;
        var maxHeight = Bounds.Height * 0.60;
        if (height > maxHeight)
        {
            height = maxHeight;
            width = height * pixel.Width / pixel.Height;
        }

        if (Math.Abs(visual.Image.Width - width) > 0.5) visual.Image.Width = width;
        if (Math.Abs(visual.Image.Height - height) > 0.5) visual.Image.Height = height;
    }

    /// <summary>每个贴纸的显隐 = 它自己的启用开关 且 图还在；两个条件缺一就整块隐藏（不占位）。</summary>
    private void SetStickerVisibility()
    {
        var settings = Plugin.Settings;
        foreach (var visual in _stickers.Values)
        {
            var enabled = settings is null || settings.GetComponentLayout(visual.ComponentId).Enabled;
            visual.Host.IsVisible = enabled && visual.Available;
        }
    }

    /// <summary>
    /// 同一分区内的先后：Order 小的在前（null 按组件清单顺序）。
    /// 现在只有「顶部第一行」的四块（天气/降雨/倒计时/文本）真的能换位——它们挤在同一个
    /// StackPanel 里，换个顺序就是换位置；预警详情与日期各自钉在中间/右边，主体、底部同理，
    /// 顺序对它们只影响设置页里排在列表第几位。
    /// </summary>
    private void ApplyComponentOrder()
    {
        if (Plugin.Settings is not { } settings) return;

        var ordered = new[] { WeatherHost, RainHost, CountdownHost, TextHost }
            .OrderBy(h => EffectiveOrder(settings, h.ComponentId))
            .ToArray();

        var flow = TopMergeFlow.Children;
        for (var target = 0; target < ordered.Length; target++)
        {
            var current = flow.IndexOf(ordered[target]);
            if (current != target) flow.Move(current, target);
        }

        // 时钟和音量条谁在上也看 Order（在 ApplyBodyPositions 里按它分支）
        ApplyBodyPositions();
    }

    /// <summary>组件的有效位次：设置里排过就用它，没排过按组件清单的顺序。</summary>
    private static int EffectiveOrder(PluginSettings settings, string componentId)
    {
        if (settings.GetComponentLayout(componentId).Order is { } order) return order;

        var all = ComponentCatalog.All;
        for (var i = 0; i < all.Count; i++)
            if (string.Equals(all[i].Id, componentId, StringComparison.Ordinal))
                return i;
        return int.MaxValue;
    }

    private void OnClockViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // 这些属性决定「这个组件这会儿该不该出现」（合并到顶部行/弹幕/提醒面板等），
        // 组件自己的启用开关由 ApplyComponentVisibility 一起算进去。
        if (e.PropertyName is nameof(FullScreenClockViewModel.ShowWeatherInFirstRow)
            or nameof(FullScreenClockViewModel.ShowRainMergedInFirstRow)
            or nameof(FullScreenClockViewModel.ShowCountdownMergedInFirstRow)
            or nameof(FullScreenClockViewModel.ShowTextMergedInFirstRow)
            or nameof(FullScreenClockViewModel.HasExpandedAlert)
            or nameof(FullScreenClockViewModel.ShowDecibelMeter)
            or nameof(FullScreenClockViewModel.ShowCourseInfo)
            or nameof(FullScreenClockViewModel.ShowReminderPanel)
            or nameof(FullScreenClockViewModel.ShowCourseProgress)
            or nameof(FullScreenClockViewModel.ShowEarthquakeAlert))
        {
            ApplyComponentVisibility();
            ApplyBodyPositions();
        }

        // 换主题 / 自动配色下换背景色 → 背景底色、明暗遮罩跟着变
        if (e.PropertyName is nameof(FullScreenClockViewModel.Chrome)
            or nameof(FullScreenClockViewModel.BackgroundColor))
        {
            ApplyButtonHalo();
            ApplyBackdrop();
        }

        // 预览占位内容跟着这些状态走（上课了就把假内容撤掉）
        if (e.PropertyName is nameof(FullScreenClockViewModel.CourseInfoText)
            or nameof(FullScreenClockViewModel.IsRecordingVisible)
            or nameof(FullScreenClockViewModel.ShowDecibelMeter))
        {
            UpdatePreviewPlaceholders();
        }
    }

    /// <summary>
    /// 设置页预览专供：补一份「假内容」。
    ///
    /// 预览不是另画的小样，而是把大屏这面墙原样缩小 —— 所以没在上课时，课程信息、左下角计数、
    /// 「正在记录」本来就是空的，想调这几项字号，预览里什么也看不到。这里在**预览那一份**里
    /// 补一行示意文字，只在真实内容为空时显示。
    /// 不碰 ViewModel：大屏与预览共用同一个实例，往 VM 里塞假数据会污染真实大屏。
    /// </summary>
    private void UpdatePreviewPlaceholders()
    {
        var vm = DataContext as FullScreenClockViewModel;
        var preview = IsPreview && vm is not null;

        var counterOn = Plugin.Settings?.ShowNoisyCounter ?? true;
        PreviewCounterPlaceholder.IsVisible = preview && counterOn && vm!.NoisyDisplaySegments.Count == 0;
        PreviewCoursePlaceholder.IsVisible = preview && string.IsNullOrWhiteSpace(vm!.CourseInfoText);
        PreviewRecordingPlaceholder.IsVisible = preview && vm!.ShowDecibelMeter && !vm.IsRecordingVisible;
    }

    /// <summary>
    /// 给「最小化 / 退出」两个按钮的字描一圈同色系的柔光。
    ///
    /// 这两个键以前靠一块很实的黑/白底片保证可读，底片一淡就糊、够实又成了一堆亮色里杵一块砖。
    /// 可读性改由这圈柔光扛：深色主题白字配黑晕、明亮主题黑字配白晕，
    /// 底片于是可以只留一点同色系的淡彩，看着是「同一家族里挑出来的一个」，而不是贴上去的黑块。
    /// </summary>
    private void ApplyButtonHalo()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;

        // 两个控件不能共用一个 Effect 实例，各建一份
        foreach (var button in new[] { MinimizeButton, ExitButton })
        {
            if (button.Content is not Control content) continue;
            content.Effect = new DropShadowEffect
            {
                Color = vm.Chrome.IsLight ? Colors.White : Colors.Black,
                OffsetX = 0,
                OffsetY = 0,
                BlurRadius = 4,
                Opacity = 0.9,
            };
        }
    }

    private void OnBackdropSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginSettings.BackgroundKind)
            or nameof(PluginSettings.BackgroundImageFile)
            or nameof(PluginSettings.BackgroundImageStretch)
            or nameof(PluginSettings.BackgroundDim)
            or nameof(PluginSettings.BackgroundColor)
            or nameof(PluginSettings.WallpaperZoom)
            or nameof(PluginSettings.WallpaperBlurRadius)
            or nameof(PluginSettings.AdjustingLayout)
            or nameof(PluginSettings.BackgroundEnabled))
            ApplyBackdrop();
    }

    /// <summary>把当前的背景设置推给背景层。</summary>
    private void ApplyBackdrop()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;
        if (Plugin.Settings is not { } settings) return;

        BackLayer.Apply(settings, IsPreview);
        ApplyQuakeFrost(vm);
        RefreshGlassBackdrop(settings);
        ScheduleGlassCapture();
    }

    // ===== 组件玻璃底（上游 BackdropLayer / LiquidGlass）=====

    /// <summary>玻璃层手里有没有「按真实背景拍的像素快照」；有的话整层不再压暗（拍的时候已经压过）。</summary>
    private bool _glassUsesSnapshot;

    /// <summary>背景快照排队标记：同一轮里多次请求只拍一张。</summary>
    private bool _glassCaptureScheduled;

    /// <summary>
    /// 把玻璃档位与采样参数推给玻璃层。档位上限恒为 Liquid：这一层现在**不画任何面板**，
    /// 只负责按 <see cref="ComponentHost"/> 每个 TextBlock 的矩形烘「字形玻璃」纹理，
    /// 档位取各自的 <see cref="ComponentLayout.TextMaterial"/>（见 BackdropLayer.TryBakeGlyphGlass）。
    /// </summary>
    private void RefreshGlassBackdrop(PluginSettings settings)
    {
        if (DataContext is not FullScreenClockViewModel vm) return;

        Backdrop.SetPalette(vm.Chrome, Color.TryParse(settings.BackgroundColor, out var bg) ? bg : Colors.Black);
        Backdrop.DrawBackground = false;   // 背景由 BackgroundLayer 画（壁纸 / 网页 / 截图），这层只画玻璃
        Backdrop.Apply(
            // 快照拍不到时才退回按自定义图片文件采样；壁纸/截屏/网页没有稳定文件路径
            settings.BackgroundEnabled && (BackgroundKind)settings.BackgroundKind == BackgroundKind.CustomImage
                ? BackgroundImageStore.ResolvePath(settings.BackgroundImageFile)
                : null,
            settings.BackgroundImageStretch,
            _glassUsesSnapshot ? 0 : settings.BackgroundDim,
            (int)GlassMode.Liquid,
            35, 24, 55, 45,          // glassOpacity / blurRadius / refraction / frost（上游默认值）
            adjusting: settings.AdjustingLayout,
            autoGlassFallback: false, // 按用户要求：自动降档先关死
            resetAdaptiveQuality: false);
    }

    /// <summary>背景改了 / 尺寸变了 / 开屏结束时排一次「拍真实背景」。Dispatcher 后台优先级，同一轮只拍一张。</summary>
    private void ScheduleGlassCapture()
    {
        if (_glassCaptureScheduled) return;
        _glassCaptureScheduled = true;
        Dispatcher.UIThread.Post(CaptureGlassBackground, DispatcherPriority.Background);
    }

    /// <summary>
    /// 把 <see cref="BackgroundLayer"/> 当前显示的画面拍成像素，交给玻璃层当采样源。
    /// 这样玻璃里透出来的就是真实背景（壁纸 / 自定义图片 / 当前画面截屏），而不是按文件猜。
    /// 采样分辨率折到约 1920 宽：玻璃本来就糊，没必要按 4K 拷一份。
    /// </summary>
    private unsafe void CaptureGlassBackground()
    {
        _glassCaptureScheduled = false;
        if (Plugin.Settings is not { } settings) return;
        if (DataContext is not FullScreenClockViewModel) return;

        // 网页背景在独立 WebView2 窗口里，这块 BackgroundLayer 是透明的，拍不到；
        // 纯色也没有「图」可采。这两种档不喂快照，退回底色采样（颜色会不准，见回报）。
        if (!settings.BackgroundEnabled
            || (BackgroundKind)settings.BackgroundKind is BackgroundKind.WebPage or BackgroundKind.SolidColor)
        {
            ClearGlassSnapshot(settings);
            return;
        }

        var size = BackLayer.Bounds.Size;
        if (size.Width < 8 || size.Height < 8) return;

        // 按逻辑像素 1:1 拍：RenderTargetBitmap 是在 visual 自己的坐标里画的，
        // 这里给的像素尺寸就等于布局尺寸，采样坐标与玻璃层的层内坐标天然对齐（不受 DPI 影响）。
        var pxW = Math.Max(64, (int)Math.Round(size.Width));
        var pxH = Math.Max(64, (int)Math.Round(size.Height));

        try
        {
            using var snapshot = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96, 96));
            snapshot.Render(BackLayer);

            // RenderTargetBitmap 本身没有 Lock：借一张 WriteableBitmap 转一手，再拷成裸像素。
            var pixels = new uint[pxW * pxH];
            using (var staging = new WriteableBitmap(new PixelSize(pxW, pxH), new Vector(96, 96),
                       PixelFormat.Bgra8888, AlphaFormat.Premul))
            {
                using var frame = staging.Lock();
                snapshot.CopyPixels(frame, AlphaFormat.Premul);
                fixed (uint* dst = pixels)
                {
                    var rowBytes = pxW * 4;
                    for (var y = 0; y < pxH; y++)
                        Buffer.MemoryCopy((byte*)frame.Address + (long)y * frame.RowBytes,
                            (byte*)dst + (long)y * rowBytes, rowBytes, rowBytes);
                }
            }

            // 玻璃本来就糊，采样没必要按 4K 存：抽稀到 ≤1920 宽，省内存也省 StackBlur 时间
            var step = Math.Max(1, pxW / 1920);
            if (step > 1)
            {
                var ow = Math.Max(1, pxW / step);
                var oh = Math.Max(1, pxH / step);
                var small = new uint[ow * oh];
                for (var y = 0; y < oh; y++)
                for (var x = 0; x < ow; x++)
                    small[y * ow + x] = pixels[(long)y * step * pxW + (long)x * step];
                pixels = small;
                pxW = ow;
                pxH = oh;
            }

            // 几乎全透明（网页档 / 背景还没出来）就别喂，否则玻璃里会是黑的
            var opaque = 0;
            for (var i = 0; i < pixels.Length; i += 97)
                if ((pixels[i] >> 24) > 0) opaque++;
            var sampled = Math.Max(1, pixels.Length / 97);
            if (opaque * 10 < sampled)
            {
                ClearGlassSnapshot(settings);
                return;
            }

            _glassUsesSnapshot = true;
            Backdrop.SetExternalBackground(pixels, new PixelSize(pxW, pxH));
            RefreshGlassBackdrop(settings);
        }
        catch
        {
            // 拍不到就退回按文件/底色采样：颜色会不准，但不崩
            ClearGlassSnapshot(settings);
        }
    }

    private void ClearGlassSnapshot(PluginSettings settings)
    {
        if (!_glassUsesSnapshot) return;
        _glassUsesSnapshot = false;
        Backdrop.SetExternalBackground(null, default);
        RefreshGlassBackdrop(settings);
    }

    /// <summary>
    /// 地震预警那层「整屏压色」：用一条半透明底色压暗/压亮整屏，
    /// 卡片自己的底色再叠一层，保证正中那张卡片跳得出来。
    /// QuakeVeil 是兜底：近乎不透明，把别的都盖住。
    /// </summary>
    private void ApplyQuakeFrost(FullScreenClockViewModel vm)
    {
        var light = vm.Chrome.IsLight;

        QuakeSheet.Background = new SolidColorBrush(light
            ? Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x59, 0x00, 0x00, 0x00));

        EqFrost.Background = new SolidColorBrush(light
            ? Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xC8, 0x12, 0x14, 0x1A));

        QuakeVeil.Background = new SolidColorBrush(light
            ? Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xE8, 0x08, 0x08, 0x0C));
    }

    /// <summary>
    /// 随尺寸变化的几个宽度：提醒面板最大宽 = 屏幕宽 × 2/3；第一行提醒合并阈值 = 屏幕宽 × 1/3；
    /// 底部课程信息最大宽 = 整行宽（去掉页面左右各 40 的边距）× 1/2，超了由 Viewbox 缩字而不是裁掉。
    /// </summary>
    private void UpdateSizeDependentLayout()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;
        if (Bounds.Width <= 0) return;  // 还没量出尺寸，别把课程信息压成 0 宽
        vm.ReminderPanelMaxWidth = Bounds.Width * 2.0 / 3.0;
        vm.MergeThreshold = Bounds.Width / 3.0;
        vm.CourseInfoMaxWidth = Math.Max(160, (Bounds.Width - 80) / 2.0);
        // 地震提醒块：整窗宽去掉页面左右各 40 的边距，再留出内边距与描边
        vm.EarthquakeAlertMaxWidth = Math.Max(240, Bounds.Width - 80 - 72);

        // 贴纸：每个实例按屏幕宽度重新算一遍尺寸（算法见 ApplyStickerSize，与 1.3.1.1 单图一致）
        foreach (var sticker in _stickers.Values)
            ApplyStickerSize(sticker);

        ApplyBodyPositions();
    }

    /// <summary>
    /// 地震提醒弹出动画：整块横向从中间向两侧绽开。
    /// 地震预警插件在 CI 里是往下摊开的，跟大屏这面墙不搭，这里改成左右展开。
    /// 用的是 Avalonia 对 RenderTransform 的原生插值（TransformOperations），缩放中心在正中。
    /// </summary>
    private static readonly Animation QuakeRevealAnimation = new()
    {
        Duration = TimeSpan.FromMilliseconds(380),
        Easing = new CubicEaseOut(),
        FillMode = FillMode.Forward,
        Children =
        {
            new KeyFrame { Cue = new Cue(0d), Setters = { new Setter(Visual.RenderTransformProperty, QuakeScale(0.04)) } },
            new KeyFrame { Cue = new Cue(1d), Setters = { new Setter(Visual.RenderTransformProperty, QuakeScale(1)) } },
        },
    };

    /// <summary>只做横向缩放的变换（1 = 原样，越接近 0 越窄）。</summary>
    private static TransformOperations QuakeScale(double scaleX)
    {
        var builder = new TransformOperations.Builder(1);
        builder.AppendScale(scaleX, 1);
        return builder.Build();
    }

    private void OnEarthquakeAlertPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty) return;

        if (!EarthquakeAlertLayer.IsVisible) return;

        EarthquakeAlertBlock.RenderTransform = QuakeScale(0.04);   // 先归零，免得动画起来前闪一帧整块
        try
        {
            _ = QuakeRevealAnimation.RunAsync(EarthquakeAlertBlock);
        }
        catch
        {
            EarthquakeAlertBlock.RenderTransform = QuakeScale(1);  // 动画起不来就直接显示，别把提醒吞了
        }
    }

    /// <summary>时钟与音量条之间至少留出的距离（音量条顶上来时的联动依据）。</summary>
    private const double ClockVolumeGap = 24;

    /// <summary>音量条宽度 / 时钟文字宽度。只作一根细线，比时钟短很多，不横贯半个屏幕。</summary>
    private const double VolumeBarWidthRatio = 0.42;

    /// <summary>正在套用布局（也是往设置里写回实际位置的时候），用来挡住写回引发的重入。</summary>
    private bool _applyingLayout;

    /// <summary>
    /// 时钟、音量条各自的上下位置。设置里存的是「该块中心落在主体区高度的百分之几」（0 最上、100 最下），
    /// 这里按主体区的实测高度换算成上边距，再钳进这一轮算出来的可落范围（滑块的范围也是同一个）。
    ///
    /// 两块从上到下依次是：时钟、音量条（设置里把音量条挪到时钟前面时顺序反过来），谁都不许越界：
    /// - 时钟不出主体区（顶不出上沿、底不出下沿）；
    /// - 音量条上不了时钟头顶，下不出主体区——再往下就压到「最小化 / 退出」那一行了。
    ///
    /// 音量条的下限是固定的，时钟的下限跟着音量条走——所以音量条往上顶，时钟的可落范围就收紧、
    /// 被一并顶上去；反过来往下拖时钟，时钟停在音量条上沿，不会把音量条挤下去。
    /// 不用另记「这次拖的是哪一个」。
    ///
    /// 钳完的位置会写回设置，滑块范围也同步过去：滑块显示的、能拖的就是屏幕上的实际情况。
    /// 预览那一份（<see cref="IsPreview"/>）只照这套摆位，既不改设置、也不动滑块范围——
    /// 预览的尺寸和大屏一致，摆出来的位置本就一样，但它不该有「改设置」这份副作用。
    /// </summary>
    private void ApplyBodyPositions()
    {
        if (Plugin.Settings is not { } settings) return;
        if (_applyingLayout) return;                   // 写回设置引发的重入，一次就够
        var areaHeight = BodyArea.Bounds.Height;
        if (areaHeight <= 0) return;   // 布局还没跑，等下一轮 SizeChanged

        _applyingLayout = true;
        try
        {
            // 地震提醒是整屏正中的浮层，不参与这里的限位：它来去都不该把时钟顶走
            const double topLimit = 0.0;

            // 音量条宽度按时钟整条的实测宽度收一截（时钟字号一变它就跟着变）。
            // 以前与时钟等宽，看着像一条和时钟一样长的横幅；收窄后更像仪表。
            // 值没变就不赋值，免得 SizeChanged 再进来一轮。
            var clockWidth = ClockStrip.Bounds.Width;
            if (clockWidth > 0)
            {
                var barWidth = Math.Round(clockWidth * VolumeBarWidthRatio);
                if (Math.Abs(VolumePanel.Width - barWidth) > 0.5)
                    VolumePanel.Width = barWidth;
            }

            // 组件化以后 Margins 落在 ComponentHost（时钟是整条 ClockStrip）上，
            // 所以量高度、摆位置都对着外壳/整条做；内层高度（字号决定）由 ClockStrip 的实测高度体现。
            var clockHeight = ClockStrip.Bounds.Height;
            var volumeVisible = VolumeHost.IsVisible;
            var volumeHeight = VolumeHost.Bounds.Height;

            // 谁在上由组件顺序决定：默认（时钟排在音量条前面）与改造前逐像素一致；
            // 把音量条拖到时钟前面就镜像过来——音量条贴顶、时钟被挤到它下面。
            // 时钟拆成四段后，整条在主体区里仍算「一块」：取四段里最靠前的位次来比。
            var clockFirst = ClockOrder(settings) <= EffectiveOrder(settings, "volume");

            double clockTop, clockLower, clockUpper;
            double volumeTop, volumeLower, volumeUpper;

            if (clockFirst)
            {
                clockLower = topLimit;                                       // 时钟不出主体区上沿
                volumeLower = topLimit + clockHeight + ClockVolumeGap;      // 音量条上不了时钟头顶
                volumeUpper = Math.Max(0, areaHeight - volumeHeight);       // 再往下就压到按钮那一行

                volumeTop = volumeVisible
                    ? Math.Min(Math.Max(TopFor(settings.VolumePositionPercent, areaHeight, volumeHeight), volumeLower), volumeUpper)
                    : 0.0;

                // 时钟：上不出主体区，下压不到音量条上。装不下时宁可两块挨上也别越界
                var clockRoomTop = volumeVisible ? volumeTop - ClockVolumeGap - clockHeight : areaHeight - clockHeight;
                clockUpper = Math.Max(clockLower, clockRoomTop);
                clockTop = Math.Clamp(TopFor(settings.ClockPositionPercent, areaHeight, clockHeight), clockLower, clockUpper);
            }
            else
            {
                // 音量条在上：先把它摆在主体区上半段（上不下邻居，下不出主体区），
                // 时钟再被压到它下面；两者仍各自守着自己的滑块位置。
                volumeLower = topLimit;
                volumeUpper = Math.Max(0, areaHeight - volumeHeight);
                volumeTop = volumeVisible
                    ? Math.Clamp(TopFor(settings.VolumePositionPercent, areaHeight, volumeHeight), volumeLower, volumeUpper)
                    : 0.0;

                clockLower = volumeVisible ? volumeTop + volumeHeight + ClockVolumeGap : topLimit;
                clockUpper = Math.Max(clockLower, areaHeight - clockHeight);
                clockTop = Math.Clamp(TopFor(settings.ClockPositionPercent, areaHeight, clockHeight), clockLower, clockUpper);
            }

            if (volumeVisible) SetTop(VolumeHost, volumeTop);
            SetTop(ClockStrip, clockTop);

            // 只摆位置，不回写设置：
            // 位置由「组件的位置偏移」负责，这里只是按默认锚点排好；
            // 以前把钳过的实际位置写回 ClockPositionPercent / VolumePositionPercent，
            // 会让两个滑块互相顶（时钟被音量条上限钳住 → 写回 → 看起来像被改掉），
            // 而且「一键重置」刚恢复默认值就被下一轮布局写回去，表现为重置不生效。
        }
        finally
        {
            _applyingLayout = false;
        }
    }

    /// <summary>时钟整条的位次：取四个子组件里最靠前的那个（整条在主体区里算一块）。</summary>
    private static int ClockOrder(PluginSettings settings)
    {
        var order = int.MaxValue;
        foreach (var id in PluginSettings.ClockComponentIds)
            order = Math.Min(order, EffectiveOrder(settings, id));
        return order;
    }

    /// <summary>
    /// 时钟条的分隔符：不参与组件布局（没有自己的布局项），只在相邻两段都显示时出现，
    /// 免得只开「分」时前面无故多一个冒号。
    /// </summary>
    private void UpdateClockSeparators()
    {
        HourMinuteSeparator.IsVisible = HourHost.IsVisible && MinuteHost.IsVisible;
        MinuteSecondSeparator.IsVisible = MinuteHost.IsVisible && SecondHost.IsVisible;
        SecondMillisecondSeparator.IsVisible = SecondHost.IsVisible && MillisecondHost.IsVisible;
    }

    /// <summary>按「中心落在区域高度的百分之几」算出该块的上边距（未钳制，钳制在各调用处按优先级做）。</summary>
    private static double TopFor(double percent, double areaHeight, double height)
        => percent / 100.0 * areaHeight - height / 2.0;

    /// <summary>摆好一块的上边距。只在真的变了才写：写过边距还会再跑一轮 SizeChanged，不比较会来回抖。</summary>
    private static void SetTop(Control block, double top)
    {
        if (Math.Abs(block.Margin.Top - top) > 0.5)
            block.Margin = new Thickness(0, top, 0, 0);
    }

    /// <summary>「点击后滚完这一遍就收」已生效：这期间重复点击不生效。</summary>
    private bool _alertMarqueeOncePlaying;

    /// <summary>把正在循环的弹幕改成「接着当前进度滚，滚完这一遍就收」（点击触发）。
    /// 只在弹幕真的在滚时非空；null 表示没在播或已经在收尾状态。</summary>
    private Action? _marqueeStopAfterThisPass;

    /// <summary>触屏/触控笔按住中：这段时间按悬停算（一直循环），抬手才当「点了一下」收尾。</summary>
    private bool _touchPressActive;

    /// <summary>鼠标悬停某条预警：在顶部弹幕带显示其详情并循环滚动（自动切换，不需要先收起旧条）。</summary>
    private void AlertPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is not Control c || c.DataContext is not AlertDisplayItem item) return;
        if (DataContext is not FullScreenClockViewModel vm) return;

        if (e.Pointer.Type == PointerType.Mouse) _touchPressActive = false;   // 换成鼠标了，清掉触屏状态

        vm.ExpandedAlertDetail = item.Detail;
        // 顶部只有一个弹幕 ScrollViewer。先停旧弹幕再重新启动：悬停另一条时 Text 已变，
        // 不能靠 SizeChanged 触发，显式重启。悬停态 = 一直循环滚。
        StopMarquee(AlertDetailScroll);
        StartMarquee(AlertDetailScroll, once: false);
    }

    /// <summary>点击某条预警：详情弹幕滚完一整遍后自动收起。
    /// 一遍没滚完时重复点击不生效。</summary>
    private void AlertPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control c || c.DataContext is not AlertDisplayItem item) return;
        if (_alertMarqueeOncePlaying) return;   // 已经在收尾的那一遍里，忽略
        if (DataContext is not FullScreenClockViewModel vm) return;

        // 触屏/触控笔按下不是「点击」：按下时也会触发 PointerEntered，那是「手指/笔尖放在上面」，
        // 该按悬停处理（一直循环滚）。若当成点击，就会变成「按住不动只滚一遍」——
        // 教室大屏正是触屏，抬手时（PointerExited）再按点击收尾。
        if (e.Pointer.Type != PointerType.Mouse)
        {
            _touchPressActive = true;
            return;
        }

        vm.ExpandedAlertDetail = item.Detail;

        // 鼠标点之前必然已经悬停，弹幕早就在循环滚了：接着当前进度往下滚，滚完这一遍再收，
        // 不重头开始播（用户 2026-09-19 反馈：点头重播很出戏）。
        if (_marqueeStopAfterThisPass is { } stopAfterThisPass)
        {
            _alertMarqueeOncePlaying = true;
            stopAfterThisPass();
            return;
        }

        // 没在播（触屏上直接点，没有悬停态）：从头滚一遍。
        StopMarquee(AlertDetailScroll);
        StartMarquee(AlertDetailScroll, once: true);
    }

    /// <summary>鼠标移出该条预警：收起顶部弹幕。点击触发的单次播放不受影响——
    /// 触屏抬手也会产生 PointerExited，不能让它把「滚完一遍」打断。</summary>
    private void AlertPointerExited(object? sender, PointerEventArgs e)
    {
        if (_alertMarqueeOncePlaying) return;

        // 触屏抬手 = 轻点了一下：别在抬手瞬间把弹幕掐掉，让它滚完当前这一遍再收（等同鼠标点击）。
        if (_touchPressActive)
        {
            _touchPressActive = false;
            if (_marqueeStopAfterThisPass is { } stopAfterThisPass)
            {
                _alertMarqueeOncePlaying = true;
                stopAfterThisPass();
                return;
            }

            StopMarquee(AlertDetailScroll);
            StartMarquee(AlertDetailScroll, once: true);
            return;
        }

        if (DataContext is not FullScreenClockViewModel vm) return;
        vm.ExpandedAlertDetail = null;
        StopMarquee(AlertDetailScroll);
    }

    /// <summary>停止弹幕：停定时器、清平移、清启动标记（下次 StartMarquee 才能重新启动）。</summary>
    private void StopMarquee(ScrollViewer sv)
    {
        if (sv.Tag is DispatcherTimer timer) timer.Stop();
        if (sv.Content is Control content) content.RenderTransform = null;
        sv.Tag = null;
        _marqueeStopAfterThisPass = null;
        _alertMarqueeOncePlaying = false;
    }

    /// <summary>预警详情弹幕：文字超宽时自动横向滚动（从右向左），不用手动拖动滚动条。</summary>
    private void DetailScroll_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // 组件化后宿主隐藏时内层 IsVisible 仍是 true，所以要按「实际有没有显示」来判断
        if (sender is ScrollViewer sv && sv.IsEffectivelyVisible)
            StartMarquee(sv, once: false);
    }

    private void StartMarquee(ScrollViewer sv, bool once)
    {
        // 预览那份不起弹幕：设置页里没必要为了看一眼排版常驻一个 16 毫秒的定时器
        if (IsPreview) return;

        if (!sv.IsEffectivelyVisible) return;   // 单行/双行只有当前布局那个可见，隐藏版跳过
        if (sv.Tag is not null) return;         // 已启动过，防反复触发重复动画

        _alertMarqueeOncePlaying = once;        // 先立标记：布局就绪前的这几帧也挡住重复点击
        // 同步挂平移、先把文字推到视口右侧外（布局未完成前 viewport 未知，用大偏移占位）：
        // 这样「重开弹幕的瞬间」不会有一帧把原文整段占满显示框（此前 translate.X 默认 0，
        // 首个 Tick 之前会闪一下完整开头）。
        var translate = new TranslateTransform { X = 1e6 };
        if (sv.Content is Control c0) c0.RenderTransform = translate;
        sv.Tag = translate;               // 占位标记；StopMarquee 会清掉，挂起的回调据此退出
        StartMarqueeWhenReady(sv, translate, 0, once);
    }

    /// <summary>等布局完成（ScrollViewer.Extent 就绪）后再初始化弹幕；未就绪则下一帧重试。</summary>
    private void StartMarqueeWhenReady(ScrollViewer sv, TranslateTransform translate, int attempt, bool once)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(sv.Tag, translate)) return;   // 鼠标已移开被 StopMarquee 取消

            // 文字宽度取 TextBlock 在无限宽约束下量出的 DesiredSize（NoWrap → 就是文字真实宽度）。
            // 不能用 sv.Extent：ScrollViewer 的 Extent 有「不小于视口宽」的下限，短文字会被抬到视口宽，
            // 按它算一遍的行程就会在文字离场后多空跑 (视口宽 − 文字宽)/speed 秒——
            // 天气预警详情长（超过视口）所以看不出来，摄像头那条详情短，正好暴露出这个空档。
            var extent = sv.Extent.Width;
            var viewport = sv.Viewport.Width;  // 可见区宽度
            var tb = sv.Content as TextBlock;
            var hasText = tb != null && !string.IsNullOrEmpty(tb.Text);
            var desired = tb?.DesiredSize.Width ?? 0;   // 无限宽约束下量出的文字自然宽度
            var textWidth = desired > 0
                ? Math.Min(desired, extent)            // 兜底：量不出或量得比 Extent 还大就用 Extent
                : extent;

            // 文本已设但宽度还没量出来 → 布局尚未完成，下一帧再试（最多 5 次）。
            // Extent 有「不小于视口宽」的下限，短文字时它一上来就非 0，所以这里必须看 DesiredSize。
            if (hasText && (extent <= 0 || desired <= 0) && attempt < 5)
            {
                StartMarqueeWhenReady(sv, translate, attempt + 1, once);
                return;
            }

            // 经典弹幕（和 B 站一样）：文字整体从「视口右侧外」进场，一路匀速向左，滚出左侧后
            // 再从右侧重新进场，中途不停顿（行程 = 视口宽 + 文字宽，尾部一离场就立刻循环重播）。
            const double speed = 100.0;                        // 像素/秒
            var total = (textWidth + viewport) / speed;        // 滚一整遍的时长

            translate.X = viewport;                           // 起步位置：视口右侧外
            var start = DateTime.UtcNow;

            // 收尾截止时刻（相对 start 的秒数）：PositiveInfinity = 一直循环滚。
            // 点击预警时由 _marqueeStopAfterThisPass 改成「滚完当前这一遍就收」——
            // 取当前这一遍的结尾，所以是接着往下滚、不重头播。
            var stopAfter = once ? total : double.PositiveInfinity;
            _marqueeStopAfterThisPass = () =>
            {
                var e = (DateTime.UtcNow - start).TotalSeconds;
                var phase = e % total;                       // 当前这一遍已经走了多少秒
                // 距离这一遍结束不到 2 秒就再多滚一遍，免得点完立刻就收、像没反应
                stopAfter = e - phase + (total - phase < 2.0 ? 2 : 1) * total;
            };

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += (_, _) =>
            {
                var elapsed = (DateTime.UtcNow - start).TotalSeconds;

                // 一遍滚完（文字从右侧外进场、滚到左侧外）就收起详情，并放开重复点击的限制
                if (elapsed >= stopAfter)
                {
                    timer.Stop();
                    if (sv.Content is Control cc) cc.RenderTransform = null;
                    sv.Tag = null;
                    _marqueeStopAfterThisPass = null;
                    _alertMarqueeOncePlaying = false;
                    if (DataContext is FullScreenClockViewModel vm) vm.ExpandedAlertDetail = null;
                    return;
                }

                // 用 elapsed 对总循环时长取模实现无限循环重播，
                // 这样最左边的字一开始也在视口外右侧，不会一开场就被裁掉。
                translate.X = viewport - (elapsed % total) * speed;
            };
            timer.Start();
            sv.Tag = timer;   // 持有引用防 GC，同时作为「已启动」标记
        });
    }

    /// <summary>右上角日期连点计数（间隔超过 3 秒视为中断）</summary>
    private int _dateClickCount;
    private DateTime _lastDateClick = DateTime.MinValue;

    private void DateText_PointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        var now = DateTime.Now;
        if ((now - _lastDateClick).TotalSeconds > 3) _dateClickCount = 0;
        _lastDateClick = now;
        _dateClickCount++;

        if (_dateClickCount >= 7)
        {
            _dateClickCount = 0;
            ShowAboutPopup();
        }
    }

    private AboutPopupWindow? _aboutWindow;

    private void ShowAboutPopup()
    {
        if (_aboutWindow != null && _aboutWindow.IsVisible) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;   // 预览那份不在窗口里，点了也不弹

        var vm = DataContext as FullScreenClockViewModel;
        var settings = Plugin.Settings;

        // 窗口底色跟**背景图明暗**走：暗图黑底白字、亮图白底黑字（不是跟界面主题走——
        // 暗色界面压在一张很亮的壁上时，深色方片会突兀得像贴上去的）。
        // 只有「自定义图片」这类能算出明暗的背景才这么判；壁纸/纯色仍跟随界面主题。
        var light = vm?.Chrome.IsLight ?? false;
        if (settings is not null
            && (BackgroundKind)settings.BackgroundKind == BackgroundKind.CustomImage
            && ClockThemeApplier.BackgroundIsDark(settings) is { } imageDark)
            light = !imageDark;

        _aboutWindow = new AboutPopupWindow(light);
        _aboutWindow.Closed += (_, _) => _aboutWindow = null;
        _aboutWindow.Show(owner); // 以全屏窗口为 Owner（置顶、随主窗口关闭）
    }

    private void ExitButton_Click(object? sender, RoutedEventArgs e)
    {
        (DataContext as FullScreenClockViewModel)?.ExitFullScreen();
    }

    private void MinimizeButton_Click(object? sender, RoutedEventArgs e)
    {
        (DataContext as FullScreenClockViewModel)?.Minimize();
    }

    /// <summary>
    /// 鼠标进入计数区域：把指针状态转给 VM。
    /// 「暂未记录到吵闹」现在不再用悬停弹层，而是在计数片段后补一行小字（第 9 条），
    /// 显不显示由 VM 的 ShowNoiseIdleHint 决定，这里只负责告诉它鼠标在不在附近。
    /// </summary>
    private void CounterArea_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (DataContext is FullScreenClockViewModel vm) vm.SetNoiseHintPointer(true);
    }

    /// <summary>鼠标离开计数区域：同样转给 VM，由它收起小字提示。</summary>
    private void CounterArea_PointerExited(object? sender, PointerEventArgs e)
    {
        if (DataContext is FullScreenClockViewModel vm) vm.SetNoiseHintPointer(false);
    }
}

/// <summary>
/// 音量胶囊分段条里的一段：Border + 一个可动画的权重（等价 CSS 的 flex-grow）。
///
/// 为什么不用 Grid 的星列或直接绑 Width：GridLength / Width 都不是可动画属性，Transitions 动不起来；
/// 而「已到档位段放大」必须真的参与布局（不能靠缩放盖住相邻段），所以把权重做成 StyledProperty，
/// 由 <see cref="VolumeSegmentPanel"/> 按权重分配宽度，Transitions 在 350ms 内逐帧改权重即可。
/// </summary>
public sealed class VolumeSegmentBorder : Border
{
    public static readonly StyledProperty<double> WeightProperty =
        AvaloniaProperty.Register<VolumeSegmentBorder, double>(nameof(Weight), 1.0);

    /// <summary>CSS 的 cubic-bezier(.2,.9,.3,1)（Avalonia 没有同名曲线，用样条近似）。</summary>
    private static readonly Easing WidthEasing = new SplineEasing(0.2, 0.9, 0.3, 1);

    public VolumeSegmentBorder()
    {
        Transitions = new Transitions
        {
            // 参考样式的 background .35s / flex-grow .35s cubic-bezier(.2,.9,.3,1)
            new BrushTransition
            {
                Property = BackgroundProperty,
                Duration = TimeSpan.FromMilliseconds(350),
            },
            new DoubleTransition
            {
                Property = WeightProperty,
                Duration = TimeSpan.FromMilliseconds(350),
                Easing = WidthEasing,
            },
        };
    }

    /// <summary>段宽权重（等价 CSS flex-grow）：数值越大，占整条的比例越大。</summary>
    public double Weight
    {
        get => GetValue(WeightProperty);
        set => SetValue(WeightProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // 权重是布局输入：一变就让所在面板重排。过渡期间每帧改一次 → 宽度逐帧平滑变化，无需定时器。
        if (change.Property == WeightProperty && Parent is Layoutable panel)
            panel.InvalidateMeasure();
    }
}

/// <summary>
/// 音量分段条的自定义面板：按每段的 <see cref="VolumeSegmentBorder.Weight"/> 分配宽度（等价 CSS flex-grow），
/// 段与段紧密相接、总宽正好铺满。权重之和为 0（理论上不会发生）时退化成等宽。
/// </summary>
public sealed class VolumeSegmentPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height;
        if (Children.Count == 0) return new Size(width, height);

        var total = TotalWeight();
        foreach (var child in Children)
            child.Measure(new Size(Math.Max(0, width * WeightOf(child) / total), height));

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var total = TotalWeight();
        var x = 0.0;
        for (var i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            var childWidth = finalSize.Width * WeightOf(child) / total;
            // 末段吃掉累计舍入误差，右边缘正好压在胶囊末端
            if (i == Children.Count - 1) childWidth = Math.Max(0, finalSize.Width - x);
            child.Arrange(new Rect(x, 0, Math.Max(0, childWidth), finalSize.Height));
            x += childWidth;
        }
        return finalSize;
    }

    private double TotalWeight()
    {
        var total = 0.0;
        foreach (var child in Children) total += WeightOf(child);
        return total > 0 ? total : Math.Max(1, Children.Count);
    }

    private static double WeightOf(Control child)
        => child is VolumeSegmentBorder segment ? Math.Max(0.01, segment.Weight) : 1.0;
}
