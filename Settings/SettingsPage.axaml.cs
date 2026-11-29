// ===== SettingsPage 拆分之一：字段、构造与生命周期、右栏实时预览、属性变更通知 =====
// 职责：唯一的字段声明处、页面构造与 Loaded/Unloaded 订阅配对、「致所有用户的一封信」弹窗时机、
//       右栏实时预览的尺寸与防抖刷新（背景类设置 1 秒防抖 + 刷新进度条）、页面收起时的资源释放、
//       INotifyPropertyChanged 的通知出口。
//       其余职责见同目录：SettingsPage.Appearance.cs（主题与外观）、SettingsPage.Background.cs（背景图）、
//       SettingsPage.Layout.cs（字号与位置）、SettingsPage.Data.cs（课程/摄像头/分贝与记录参数）。

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Timers;
using System.Windows.Input;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Enums.SettingsWindow;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.ViewModels;
using LargeScreenClockRevived.Views;
using Microsoft.Extensions.DependencyInjection;

namespace LargeScreenClockRevived.Settings;

[SettingsPageInfo("com.largescreenclockrevived.settings", "大屏时钟", SettingsPageCategory.External)]
// 全宽页：不加这个，CI 会把页面标题限制在 960 宽并居中，窗口一变大标题就往中间跑，
// 和下面铺满的设置卡片对不齐。加了这个标题固定靠左（左距与卡片一致），缩放窗口不再移动。
[FullWidthPage]
public partial class SettingsPage : SettingsPageBase, INotifyPropertyChanged
{
    // ===== 字段（唯一声明处）=====
    // 拆成 partial 之后所有实例字段都集中在这里，其它部分只使用、不重复声明。

    private readonly PluginSettings _settings;
    private List<string> _allCourseNames = new();

    public ObservableCollection<CourseSelectionItem> SelectedCourses { get; } = new();

    private DispatcherTimer? _previewSyncTimer;

    /// <summary>正在刷新预览。刷新过程本身可能牵动设置（换主题那类），别让它再排一轮、来回刷。</summary>
    private bool _previewSyncing;

    /// <summary>
    /// 背景类设置的防抖定时器（约 1 秒）：拖模糊半径/景深放大时会连着改很多次，
    /// 每次都在这里重新计时，用户停手满 1 秒才真正刷一次预览。
    /// </summary>
    private DispatcherTimer? _backgroundPreviewTimer;

    /// <summary>预览刷新进度（0~100）的推进定时器；只驱动 <see cref="PreviewRefreshProgress"/>。</summary>
    private DispatcherTimer? _previewProgressTimer;

    /// <summary>本轮进度条从 0 开始的时刻（UTC）。</summary>
    private DateTime _previewProgressStartedAt;

    private double _previewRefreshProgress;

    /// <summary>上次收起时是否主动放掉过预览位图：CI 复用同一页面实例时，再次 Loaded 得把背景补回来。</summary>
    private bool _previewResourcesReleased;

    /// <summary>背景类设置的防抖窗口（毫秒）：停手这么久才刷新；这段时间里进度条停在 0。</summary>
    private const int BackgroundPreviewDebounceMs = 1000;

    /// <summary>刷完后进度条从 0 跑到 100 的时长（毫秒）。</summary>
    private const int PreviewRefreshProgressMs = 800;

    /// <summary>进度条的推进间隔（毫秒，约 60fps）。</summary>
    private const int PreviewRefreshProgressTickMs = 16;

    /// <summary>
    /// 进度条的缓动曲线（ease-out：起步快、收尾慢）。
    /// 进度值按曲线算而不是线性累加：线性 0→100 看起来是匀速爬，刷新完成却是个瞬时事件，
    /// 先快后慢地靠到 100 更像「正在收尾」，观感也顺滑。
    /// 时长仍是固定的 <see cref="PreviewRefreshProgressMs"/>：它是刷新完成的反馈，
    /// 不属于开屏/退场过渡，不跟 AnimationSpeed 走（否则调慢动画时进度条也会变得拖沓）。
    /// </summary>
    private static readonly Easing PreviewProgressEasing = new CubicEaseOut();

    /// <summary>
    /// 「会重建预览背景」的设置项：只有这些变化才走 1 秒防抖 + 进度条的自动刷新。
    /// 其它设置（字号、颜色、组件布局……）仍旧走原来的 200ms 轻量刷新，不重建背景位图 ——
    /// 拖模糊半径时每拖一格都重建一次预览底，等于反复解码 + 模糊整张图，内存会一路涨；
    /// 1 秒防抖就是为这件事。
    /// 键名按 <see cref="PluginSettings"/> 的属性名收集，漏一个就等于那项不会自动刷新。
    /// </summary>
    private static readonly HashSet<string> BackgroundPreviewKeys = new(StringComparer.Ordinal)
    {
        nameof(PluginSettings.BackgroundKind),
        nameof(PluginSettings.BackgroundDim),
        nameof(PluginSettings.WallpaperZoom),
        nameof(PluginSettings.WallpaperBlurRadius),
        nameof(PluginSettings.BackgroundImageFile),
        nameof(PluginSettings.BackgroundImageStretch),
        nameof(PluginSettings.BackgroundThemeMode),
        nameof(PluginSettings.BackgroundWebUrl),
        nameof(PluginSettings.BackgroundWebFile),
        // 1.4.10 修订：原来的「高斯模糊取图方式」已删，第 3 档改为「当前画面」静态图，
        // 它的景深放大 / 压暗都会重建预览底图，所以跟着走同一条 1 秒防抖 + 进度条。
        nameof(PluginSettings.CurrentScreenZoom),
        nameof(PluginSettings.CurrentScreenDim),
    };

    private DispatcherTimer? _layoutAdjustTimer;

    /// <summary>手还按在位置/字号滑块的手柄上。</summary>
    private bool _layoutPinned;

    /// <summary>按下去那一下的指针，兜底轮询靠它问「还抓着没」（见 <see cref="IsLayoutPointerBusy"/>）。</summary>
    private IPointer? _layoutPointer;

    private readonly List<Slider> _layoutSliders = new();
    private DispatcherTimer? _layoutPinWatch;

    /// <summary>大屏时钟的 ViewModel（全屏时钟窗口和这里是同一个实例），拿它的限位。</summary>
    private readonly FullScreenClockViewModel? _clockViewModel;

    private string _cameraHint = "";

    /// <summary>「地震预警」插件装了没（设置页每次打开新建，构造时查一次）。</summary>
    private readonly bool _earthquakePluginAvailable;

    public SettingsPage()
    {
        InitializeComponent();
        _settings = Plugin.Settings!;
        InitializeComponentItems();   // 「组件」页签的每一行（并补全老配置缺的默认值）
        _earthquakePluginAvailable = CheckEarthquakePlugin();
        try { _clockViewModel = Plugin.ServiceProvider?.GetService<FullScreenClockViewModel>(); } catch { }

        // 这几项订阅的都是**页面外面**的对象（设置、ViewModel），页面一收起就必须摘掉：
        // CI 每打开一次设置页都可能新建一个页面，不摘的话旧页面永远活着，还接着干 UI 活。
        Loaded += (_, _) =>
        {
            HookLayoutSliders();
            SubscribeSharedEvents();
            RestorePreviewBackgroundIfNeeded();
        };
        // 收起顺序：先摘设置订阅（免得清理过程中又排一轮刷新）、再停布局/预览的定时器、
        // 最后把预览那面墙占着的位图与壁纸内存缓存放掉。
        Unloaded += (_, _) =>
        {
            UnsubscribeSharedEvents();
            StopLayoutAdjust();
            ReleasePreviewResources();
        };

        DataContext = this;

        // 预览按当前生效主题呈现：跟随档下 CI 的亮暗就是这里的亮暗
        ClockThemeApplier.Apply(_settings, CiIsDark);
        ApplyThemeFromSettings();
        // 上面这一步刚换过颜色，而 DataContext 早一步就赋好了、绑定已经按旧颜色求过一次值：
        // 不在这里补通知，几个色块会停在切换前那套颜色上（色块与右边 hex 对不上）
        NotifyAllColorsChanged();

        // 课程名要读 CI 的 Settings.json 与档案 JSON、摄像头要枚举设备（几十到几百毫秒）：
        // 推迟到页面真正显示时再做，别让打开设置页的第一帧等它们。只做一次。
        Loaded += (_, _) =>
        {
            if (_dataLoaded) return;
            _dataLoaded = true;
            LoadAllCourseNames();
            RestoreSelectedCourses();
            LoadCameraDevices();
        };

        StartPreviewSync();

        // CI 主题在明亮/黑暗间切换（跟随档）→ 重新套色，预览跟着变
        ActualThemeVariantChanged += (_, _) => ApplyThemeFromSettings();
    }

    /// <summary>
    /// 挂 / 摘「页面外面那些对象」的订阅。配对调用的地方在 Loaded / Unloaded 里。
    /// 先减后加，免得 CI 复用页面时（Loaded 来了两遍）叠成两份。
    /// </summary>
    private void SubscribeSharedEvents()
    {
        _settings.PropertyChanged -= OnSettingsPropertyChanged;
        _settings.PropertyChanged += OnSettingsPropertyChanged;
    }

    private void UnsubscribeSharedEvents()
    {
        _settings.PropertyChanged -= OnSettingsPropertyChanged;

        // 页面都收起来了，没必要再为「设置变了」去刷新看不见的预览。
        // 三个定时器都是 DispatcherTimer，跑着就会攥着这一页不放，一并停掉。
        _previewSyncTimer?.Stop();
        _backgroundPreviewTimer?.Stop();
        _layoutPreviewTimer?.Stop();
        StopPreviewProgress();
    }

    /// <summary>课程名/摄像头这些「读盘 + 枚举」是否已经做过（见构造函数里的 Loaded）。</summary>
    private bool _dataLoaded;

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 主题色可能由 platform 侧在 CI 主题切换时改写：设置页这半边的强调色预览要跟着重取一次
        if (e.PropertyName is nameof(PluginSettings.ThemeAccentColor)
            or nameof(PluginSettings.FollowClassIslandAccent))
            NotifyThemeAccentChanged();

        // 背景/模糊半径这类会重建整张预览底的设置：等用户停手约 1 秒再刷一次，
        // 拖滑块期间不再每一格都重建（每次都解码 + 模糊一张图，内存会一路涨）。
        if (e.PropertyName is { } name && BackgroundPreviewKeys.Contains(name))
        {
            ScheduleBackgroundPreviewRefresh();
            return;
        }

        // 1.4.3.0：组件页调的是布局对象（位置 / 大小 / 拉伸 / 顺序 / 启用）——这类改动要即时反映，
        // 不参与 1 秒防抖：拖着位置滑块还要等一秒才动，手感会碎。其余设置统一等停手 1 秒再刷。
        if (e.PropertyName is nameof(PluginSettings.ComponentLayouts))
        {
            // 拖位置/大小滑块时每个刻度都会冒泡一次，这里按 16ms 合并：
            // RefreshForPreview 会重算颜色/字体并递归遍历 CI 组件树，同步逐次执行会把一帧塞满。
            ScheduleLayoutPreviewSync();
            return;
        }

        SchedulePreviewSync();
    }

    // ===== 右栏的实时预览 =====
    //
    // 预览放的是大屏那面墙本身（ClockSurface），只是等比缩小塞进预览框 —— 布局、字号、
    // 颜色、时钟与音量条的位置全出自同一份 XAML，不存在「预览一套、大屏另一套」。
    // 尺寸按大屏那块屏幕取，预览框整体缩放，所以看到的就是真实比例的观感。

    /// <summary>预览绑的大屏 ViewModel：与大屏用的是 DI 里的同一个单例，
    /// 所以预览里的数据、颜色、字号就是大屏当时真正会显示的那一套。</summary>
    public FullScreenClockViewModel? PreviewVm => _clockViewModel;

    private Size _previewSize = new(1920, 1080);

    /// <summary>
    /// 大屏那块屏幕的逻辑宽度（全屏窗口的 Bounds 就是这个值）。
    /// 预览里的 ClockSurface 按这个尺寸排版，再整体缩 <see cref="PluginSettings.PreviewRenderScale"/>，
    /// 这样预览的换行、字号、边距与真实大屏是同一把尺子，而不是按预览框那点宽度重新排一遍。
    /// </summary>
    public double PreviewSourceWidth => _previewSize.Width;

    /// <summary>大屏那块屏幕的逻辑高度（见 <see cref="PreviewSourceWidth"/>）。</summary>
    public double PreviewSourceHeight => _previewSize.Height;

    /// <summary>
    /// 预览框（外面那层 Panel）的宽度：屏幕逻辑宽度 × <see cref="PluginSettings.PreviewRenderScale"/>。
    /// 预览按最终输出的 20% 渲染，降采样只发生在预览这一侧，不写回设置、也不影响大屏窗口尺寸。
    /// </summary>
    public double PreviewWidth => _previewSize.Width * PluginSettings.PreviewRenderScale;

    /// <summary>预览框的高度：屏幕逻辑高度 × <see cref="PluginSettings.PreviewRenderScale"/>。</summary>
    public double PreviewHeight => _previewSize.Height * PluginSettings.PreviewRenderScale;

    /// <summary>
    /// ClockSurface 的布局缩放（20%）。用 LayoutTransform 而不是 RenderTransform：
    /// 布局阶段就按缩放后的尺寸参与测量，预览框才能正好收下 1920×1080 的样子，
    /// 同时 ClockSurface 内部的实测尺寸仍是整屏值（字号、位置计算与全屏时完全一致）。
    /// 预览位图 backing 只有屏幕的 20%，最后再靠外层 Viewbox 放大回预览框宽度，观感不变。
    /// </summary>
    public ScaleTransform PreviewScaleTransform { get; } =
        new(PluginSettings.PreviewRenderScale, PluginSettings.PreviewRenderScale);

    /// <summary>
    /// 预览刷新进度（0~100）：背景类设置停手后刷新预览时从 0 跑到 100
    /// （进度值按 ease-out 曲线推进，先快后慢）；
    /// 用户还在改（1 秒防抖窗口内）时归 0 并静止，等下一次刷新再跑满。
    /// 绑在预览框下方的细进度条上——重建预览底要解码/模糊背景图，这个进度给出「刷完了」的反馈。
    /// </summary>
    public double PreviewRefreshProgress
    {
        get => _previewRefreshProgress;
        private set
        {
            if (Math.Abs(_previewRefreshProgress - value) < 0.01) return;
            _previewRefreshProgress = value;
            OnPropertyChanged(nameof(PreviewRefreshProgress));
        }
    }

    /// <summary>
    /// 按大屏所在显示器的长宽比定预览尺寸。用逻辑尺寸（物理 ÷ 缩放）而不是物理像素：
    /// 大屏窗口的实测宽度就是逻辑值，字号、边距全是按它算的，预览要跟它同一把尺子。
    /// </summary>
    private void UpdatePreviewSize()
    {
        try
        {
            // 大屏是开在 CI 主窗口所在那块屏幕上的，跟着它取，多屏时预览才对得上
            var top = TopLevel.GetTopLevel(this);
            var screens = top?.Screens;
            var screen = screens?.Primary;
            if (top is Window window && screens?.ScreenFromWindow(window) is { } own)
                screen = own;

            if (screen is { } s && s.Bounds.Width > 0 && s.Bounds.Height > 0)
            {
                var scale = s.Scaling > 0 ? s.Scaling : 1.0;
                _previewSize = new Size(s.Bounds.Width / scale, s.Bounds.Height / scale);
            }
        }
        catch
        {
            _previewSize = new Size(1920, 1080);   // 取不到就按最常见的班级大屏来
        }

        OnPropertyChanged(nameof(PreviewSourceWidth));
        OnPropertyChanged(nameof(PreviewSourceHeight));
        OnPropertyChanged(nameof(PreviewWidth));
        OnPropertyChanged(nameof(PreviewHeight));
    }

    /// <summary>
    /// 预览的刷新：尺寸取一次 + 让 ViewModel 把「平时只在进大屏时才同步一次」的那几项
    /// （字号、颜色、音量条/课程信息开关）从设置里重读一遍。
    ///
    /// 1.4.3.0：防抖统一成 1 秒（除组件位置外）—— 连续改任何设置都只落最后一次，
    /// 保存（SettingsStore + Plugin.SettingsSaveDebouncer）与渲染用同一个节拍。
    /// 组件位置/大小改动走 <see cref="SchedulePreviewSync"/> 的 immediate 分支，立即生效。
    /// 通知只在 UI 线程上发，所以用 DispatcherTimer 而不是 System.Timers.Timer。
    /// </summary>
    private void StartPreviewSync()
    {
        UpdatePreviewSize();

        _previewSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        _previewSyncTimer.Tick += (_, _) =>
        {
            _previewSyncTimer!.Stop();

            // 1.4.3.0：1 秒防抖结束、真正开始渲染时，让预览下面那根进度条从 0 跑到 100。
            // 以前这条进度只在「背景类设置」重刷时出现，其它设置改了是静默重渲染，看不出来。
            StartPreviewProgress();

            _previewSyncing = true;
            try { _clockViewModel?.RefreshForPreview(); }
            finally { _previewSyncing = false; }
        };

        Loaded += (_, _) => UpdatePreviewSize();
        // 设置变化的订阅不在这里挂：它跟着页面的 Loaded/Unloaded 走（见 SubscribeSharedEvents）
        _clockViewModel?.RefreshForPreview();   // 首次进来先把数据填上（没进过大屏时预览也有内容）
    }

    private void SchedulePreviewSync(bool immediate = false)
    {
        if (_previewSyncing) return;

        // 组件位置/大小这类布局改动：立即刷一次，不进防抖等待
        if (immediate)
        {
            _previewSyncTimer?.Stop();
            _previewSyncing = true;
            try { _clockViewModel?.RefreshForPreview(); }
            finally { _previewSyncing = false; }
            return;
        }

        // 背景类设置的 1 秒防抖窗口里不插轻量刷新：这段时间用户还在改，
        // 等停手后由 RefreshPreviewAfterBackgroundChange 统一刷一次，免得同一轮改动手动刷两遍。
        if (_backgroundPreviewTimer is { IsEnabled: true }) return;

        if (_previewSyncTimer is not { } timer) return;
        timer.Stop();
        timer.Start();
    }

    /// <summary>组件布局类改动的预览合并定时器（见 <see cref="ScheduleLayoutPreviewSync"/>）。</summary>
    private DispatcherTimer? _layoutPreviewTimer;

    /// <summary>
    /// 组件位置/大小/拉伸/透明度改动 → 16ms 合并后刷一次预览。
    /// 这些改动每拖动一格就会冒泡一次 <see cref="PluginSettings.ComponentLayouts"/>，
    /// 逐个同步执行 RefreshForPreview（含递归遍历 CI 组件树）会把一帧塞满；
    /// 合并后最坏 60fps 一次，手感与「即时」没有区别。
    /// </summary>
    private void ScheduleLayoutPreviewSync()
    {
        if (_previewSyncing) return;

        if (_layoutPreviewTimer is null)
        {
            _layoutPreviewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _layoutPreviewTimer.Tick += (_, _) =>
            {
                _layoutPreviewTimer!.Stop();
                _previewSyncing = true;
                try { _clockViewModel?.RefreshForPreview(); }
                finally { _previewSyncing = false; }
            };
        }

        _layoutPreviewTimer.Stop();
        _layoutPreviewTimer.Start();
    }

    // ===== 背景类设置的自动刷新（1 秒防抖 + 进度条）=====

    /// <summary>
    /// 背景类设置有变化：进度条归 0 静止，并把 1 秒防抖窗口重新计时。
    /// 拖模糊半径时每拖一格都会走到这里，只有停手满 1 秒才会真正刷一次。
    /// </summary>
    private void ScheduleBackgroundPreviewRefresh()
    {
        if (_previewSyncing) return;

        _backgroundPreviewTimer ??= CreateBackgroundPreviewTimer();
        _backgroundPreviewTimer.Stop();
        _backgroundPreviewTimer.Start();

        StopPreviewProgress();
        PreviewRefreshProgress = 0;
    }

    private DispatcherTimer CreateBackgroundPreviewTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(BackgroundPreviewDebounceMs) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            RefreshPreviewAfterBackgroundChange();
        };
        return timer;
    }

    /// <summary>
    /// 防抖到点：真正刷一次预览，再让进度条从 0 跑到 100。
    ///
    /// 背景位图的重建入口在 ClockSurface/BackgroundLayer（它们自己监听 Plugin.Settings），
    /// 设置页这里把「刷新完成的时机」收拢成停手后一次，并给用户一个完成反馈；
    /// 不在防抖窗口里重复排刷新（见 <see cref="SchedulePreviewSync"/>）。
    /// </summary>
    private void RefreshPreviewAfterBackgroundChange()
    {
        _previewSyncing = true;
        try { _clockViewModel?.RefreshForPreview(); }
        finally { _previewSyncing = false; }

        StartPreviewProgress();
    }

    /// <summary>进度条从 0 跑到 100（约 0.8 秒，ease-out 曲线）：DispatcherTimer 逐帧推进，不阻塞 UI 线程。</summary>
    private void StartPreviewProgress()
    {
        PreviewRefreshProgress = 0;
        _previewProgressStartedAt = DateTime.UtcNow;

        _previewProgressTimer ??= CreatePreviewProgressTimer();
        if (!_previewProgressTimer.IsEnabled) _previewProgressTimer.Start();
    }

    private DispatcherTimer CreatePreviewProgressTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PreviewRefreshProgressTickMs) };
        timer.Tick += (_, _) =>
        {
            var elapsedMs = (DateTime.UtcNow - _previewProgressStartedAt).TotalMilliseconds;
            var linear = Math.Clamp(elapsedMs / PreviewRefreshProgressMs, 0, 1);
            // 按 ease-out 曲线取进度值（不是线性累加）：前几拍就跳到约 6%，越接近 100 走得越慢。
            // 结束时 linear 正好到 1，曲线给 100，进度条不会停在 99.x。
            PreviewRefreshProgress = PreviewProgressEasing.Ease(linear) * 100;
            if (linear >= 1) timer.Stop();
        };
        return timer;
    }

    private void StopPreviewProgress() => _previewProgressTimer?.Stop();

    /// <summary>
    /// 页面收起时把预览占用的位图还回去：设置页每打开一次都会新建一份 ClockSurface（预览那份），
    /// 大屏那套「窗口关掉就放位图」的清理管不到它，不主动放就要等下一次 GC 才收；
    /// 反复开设置页 + 调背景时，内存会一层层叠起来。
    ///
    /// ClockSurface 自己没有公开的「整面释放」方法，但它把内部背景层只读暴露成
    /// <see cref="ClockSurface.Background"/>，<see cref="BackgroundLayer.ReleaseBitmaps"/> 正是
    /// 「这一面不用了」的公开入口；贴纸位图由 ClockSurface 在离开可视树时自己放。
    /// </summary>
    private void ReleasePreviewResources()
    {
        try
        {
            PreviewClockSurface.Background.ReleaseBitmaps();
        }
        catch (Exception ex)
        {
            // 页面正在拆视觉树，控件状态可能已经不可用；释放失败不该把设置页带崩
            Debug.WriteLine($"[SettingsPage] 释放预览背景位图失败：{ex.Message}");
        }

        // 壁纸缓存里留的是整屏位图的强引用；设置页收起后没人再看它，降级成弱引用让 GC 能收。
        _previewResourcesReleased = true;
        WallpaperCacheService.TrimMemoryCache();
    }

    /// <summary>
    /// 页面被 CI 复用（收起再打开）时，预览位图在上次 Unloaded 已被主动放掉，这里让背景层重新套一次。
    /// 全新打开的页面不会走到这里（构造时 DataContext 赋值已经套过一次背景）——
    /// 只有「同一实例第二次进可视树」才需要补，否则每次打开都白解码一遍壁纸。
    /// </summary>
    private void RestorePreviewBackgroundIfNeeded()
    {
        if (!_previewResourcesReleased) return;
        _previewResourcesReleased = false;

        try { PreviewClockSurface.Background.Apply(_settings, true); }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsPage] 恢复预览背景失败：{ex.Message}");
        }
    }

    public new event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged(string propertyName)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
