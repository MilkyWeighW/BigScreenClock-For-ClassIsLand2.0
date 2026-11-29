using System;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.ViewModels;

namespace LargeScreenClockRevived.Views;

/// <summary>
/// 全屏窗口。窗口本身只管窗口的事（全屏、躲鼠标、Esc/F11 退出），
/// 画面全在 <see cref="ClockSurface"/> 里 —— 设置页的预览放的也是它。
///
/// 置顶：窗口自己 Topmost；ClassIsland 的「顶部课表栏」（主界面）也要显示并且压在这块大屏之上，
/// 所以显示/激活时、以及可见期间每 1.5 秒都会重排一次 Z 序（见 <see cref="CiTopmostGuard"/>）。
/// 只提升主界面这一个窗口，不碰设置页等其它窗口。
/// </summary>
public partial class FullScreenClockWindow : Window
{
    private const int TopmostGuardIntervalMs = 2000;

    /// <summary>
    /// 躲光标的延迟取消源：鼠标一动就作废上一次的延迟，换一个新的。
    /// 每次 PointerMoved 都 new 一个却从不 Dispose 会一路漏 CTS 与它的 timer 注册（旧代码的问题），
    /// 这里改成「取消并释放旧的、换新的」，窗口关闭时统一清掉最后一个。
    /// </summary>
    private DispatcherTimer? _hideCursorTimer;
    private DispatcherTimer? _fadeOutTimer;

    /// <summary>
    /// 退出淡出的缓动曲线（ease-in：起步慢、越走越快）。
    /// 退出是「离开」，收尾要加速收掉；开屏是「到来」，用的是 ease-out，两者方向相反、观感才成对。
    /// 只影响曲线形状，时长仍由调用方按 AnimationSpeed 换算后传进来。
    /// </summary>
    private static readonly Easing FadeOutEasing = new QuadraticEaseIn();

    /// <summary>退出淡出是否正在进行：同一时刻只允许一条淡出动画（连按 Esc / 多个关闭请求共用这一道门）。</summary>
    private bool _isFadingOut;
    /// <summary>开屏动画的代号：每次 Hide/PrepareForIntro/新 Show 都作废掉还没起跑的延迟开场。</summary>
    private int _introGeneration;
    /// <summary>等 ClockSurface 接上视觉树的最多次数（16ms 一拍，约 1s 兜底，超时就交给控件自己的兜底）。</summary>
    private const int IntroAttachRetryLimit = 60;
    private bool _reassertPosted;
    private readonly DispatcherTimer _topmostGuardTimer =
        new() { Interval = TimeSpan.FromMilliseconds(TopmostGuardIntervalMs) };

    /// <summary>
    /// 全屏看门狗：设置窗口交互 / 系统切前台后，全屏窗口偶尔会被落回 Normal（表现为「窗口化」）。
    /// 光靠 Opened/Activated 兜不住，这里在可见期间低频检查并把状态拉回 FullScreen。
    /// </summary>
    private readonly DispatcherTimer _fullScreenGuardTimer =
        new() { Interval = TimeSpan.FromMilliseconds(1500) };

    public FullScreenClockWindow()
    {
        InitializeComponent();
        HookBackgroundModes();
        KeyDown += OnKeyDown;
        PointerMoved += OnPointerMoved;

        // 窗口收起时没有限位在起作用了，把滑块范围放回整段（不然上次地震留下的下限会一直卡着设置页）
        PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty)
            {
                if (!IsVisible) (DataContext as FullScreenClockViewModel)?.ResetPositionLimits();
                UpdateTopmostGuardTimer();
            }
            else if (e.Property == WindowStateProperty && IsVisible && WindowState == WindowState.Normal)
            {
                // 从全屏被落回 Normal（点设置页、系统切前台等）：下一拍立刻拉回全屏
                ReassertFullScreenSoon();
            }
        };
        Closed += (_, _) =>
        {
            _topmostGuardTimer.Stop();
            _fadeOutTimer?.Stop();
            _fadeOutTimer = null;
            _isFadingOut = false;
            _hideCursorTimer?.Stop();
            _hideCursorTimer = null;
            (DataContext as FullScreenClockViewModel)?.ResetPositionLimits();
        };

        _topmostGuardTimer.Tick += (_, _) => ArrangeClassIslandTopmost();
        _fullScreenGuardTimer.Tick += (_, _) => EnsureFullScreenState();

        // 显示后、每次被激活时都重排一次 Z 序：CI 课表栏始终压在大屏上面
        Opened += (_, _) =>
        {
            // 复用的窗口 Hide→Show 时，平台侧有概率把状态落回 Normal（表现为「窗口化」）。
            // 每次真正显示出来都兜一次全屏；最小化恢复交给 Activated→EnsureFullScreen。
            if (WindowState is not (WindowState.FullScreen or WindowState.Minimized))
            {
                WindowState = WindowState.FullScreen;
            }

            ArrangeClassIslandTopmost();
            UpdateTopmostGuardTimer();
        };
        Activated += (_, _) =>
        {
            EnsureFullScreenState();
            ArrangeClassIslandTopmost();
        };
    }

    /// <summary>可见期间周期性重排 Z 序，并兜底全屏状态；不可见时两支定时器都停掉。</summary>
    private void UpdateTopmostGuardTimer()
    {
        if (IsVisible)
        {
            if (!_topmostGuardTimer.IsEnabled) _topmostGuardTimer.Start();
            if (!_fullScreenGuardTimer.IsEnabled) _fullScreenGuardTimer.Start();
        }
        else
        {
            _topmostGuardTimer.Stop();
            _fullScreenGuardTimer.Stop();
        }
    }

    /// <summary>
    /// 把窗口拉回全屏：先纠 Avalonia 的状态，再按 Win32 的窗口矩形兜一次底。
    /// 「窗口化」有两种成因——状态属性真的变回 Normal，或属性还报 FullScreen 但原生窗口已被平台缩小，
    /// 所以两步都要做；最小化状态不去打扰。
    /// </summary>
    private void EnsureFullScreenState()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) return;

        if (WindowState != WindowState.FullScreen)
            WindowState = WindowState.FullScreen;

        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero || NativeFullScreen.CoversMonitor(handle)) return;

        // SetWindowPos 会把自己顶到最上面，摆回去之后再把课表栏抬回来
        if (NativeFullScreen.ForceCoverMonitor(handle)) ArrangeClassIslandTopmost();
    }

    /// <summary>供 ViewModel 在 Show 之后补几拍用：不依赖定时器，立刻做一次全屏兜底。</summary>
    public void ReassertFullScreen()
    {
        try
        {
            EnsureFullScreenState();
        }
        catch
        {
            // 兜底失败不影响大屏本身
        }
    }

    /// <summary>下一拍（等平台把 Normal 应用完）再拉一次全屏，避免和平台状态互相打架。</summary>
    private void ReassertFullScreenSoon()
    {
        if (_reassertPosted) return;
        _reassertPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _reassertPosted = false;
            EnsureFullScreenState();
        }, DispatcherPriority.Background);
    }

    /// <summary>把大屏与 CI 课表栏的 Z 序重排一遍（课表栏在上）；拿不到窗口句柄时静默跳过。</summary>
    private void ArrangeClassIslandTopmost()
    {
        try
        {
            var clockHandle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (clockHandle == IntPtr.Zero) return;

            CiTopmostGuard.Arrange(clockHandle, FindClassIslandMainWindowHandle());
        }
        catch
        {
            // 置顶失败不影响大屏本身
        }
    }

    /// <summary>
    /// 取消正在进行的退出淡出（淡出途中用户又把大屏叫回来时用），并把透明度复位。
    /// 返回是否真的取消了一段淡出：调用方据此区分「隐藏过程中被叫回来」与普通的重复显示。
    /// </summary>
    public bool CancelHideFade()
    {
        var wasFading = _isFadingOut;
        _isFadingOut = false;
        _fadeOutTimer?.Stop();
        _fadeOutTimer = null;
        Opacity = 1;
        if (Surface is { } surface) surface.Opacity = 1;
        return wasFading;
    }

    /// <summary>
    /// 退出前的准备：立刻停止置顶守卫，别在窗口淡出的这半秒里还去抬 CI 课表栏——
    /// 那会表现为课表栏在退出瞬间闪一下。
    /// </summary>
    public void PrepareForExit()
    {
        _topmostGuardTimer.Stop();
        _fullScreenGuardTimer.Stop();
    }

    /// <summary>
    /// 窗口显示前调用：先把大屏内容层收起来，避免第一帧把完整界面闪出来。
    /// 真正开屏过渡还是 <see cref="BeginBackgroundIntro"/> 在 Show 之后触发。
    /// </summary>
    public void PrepareForIntro(Bitmap? priorScreenshot = null)
    {
        _introGeneration++;   // 作废上一次 Show 排下、还没起跑的延迟开场
        Surface?.PrepareIntro(priorScreenshot);
        // 上一次退出淡出若被打断，整面可能停在半透明：下次开屏从全不透明开始。
        if (Surface is { } surface) surface.Opacity = 1;
    }

    /// <summary>
    /// 让画面重演一遍开屏过渡。由 ViewModel 在窗口 <see cref="Window.Show()"/> 之后调用；
    /// <paramref name="priorScreenshot"/> 是 Show 之前拍的干净屏幕截图。
    /// </summary>
    public void BeginBackgroundIntro(Bitmap? priorScreenshot)
    {
        StartIntroWhenAttached(++_introGeneration, priorScreenshot, 0);
    }

    /// <summary>
    /// 等到 ClockSurface 真正接上视觉树再起开屏动画。
    ///
    /// 为什么不能直接调：Window.Show() 之后的首轮布局是异步的，而 CI 冷启动 / 上课提醒那一拍
    /// UI 线程很忙，布局可能比 BackgroundLayer 内部「等挂接」的 480ms 还晚；那一等超时，这次开屏
    /// 就退化成直接显示。自动打开（开机、首次自动触发）恰好都撞在这种繁忙时刻，手动打开时窗口
    /// 早已挂好，于是看起来像「只有自动打开没动画」。这里用 16ms 重试把等待挪到动画入口之前，
    /// 接上再演；超过兜底次数仍没接上就照旧交给 ClockSurface 自己的退化路径，绝不会一直藏着内容层。
    /// </summary>
    private void StartIntroWhenAttached(int generation, Bitmap? priorScreenshot, int attempt)
    {
        if (generation != _introGeneration) return;   // 又被 Hide / 新一次 Show 作废了
        if (!IsVisible) return;
        if (Surface is not { } surface) return;

        if (!surface.IsAttachedToVisualTree() && attempt < IntroAttachRetryLimit)
        {
            DispatcherTimer.RunOnce(
                () => StartIntroWhenAttached(generation, priorScreenshot, attempt + 1),
                TimeSpan.FromMilliseconds(16));
            return;
        }

        surface.BeginIntro(priorScreenshot);
    }

    /// <summary>
    /// 退出大屏：整窗淡出后再真正隐藏，避免背景与组件「啪」地消失。
    /// 淡出本身是 ease-in（起步慢、越走越快），时长由调用方按「动画速率」换算
    /// （0.5×≈960ms、1×≈480ms、2×≈240ms，都落在可接受区间）。
    /// 动画结束把 Opacity 复位成 1，下次显示时开屏从全不透明开始。
    /// </summary>
    public void HideWithFade(int durationMs)
    {
        // 重入门：连按 Esc、或同时收到「下课自动退出 / 托盘关闭」两个请求时，只让第一条真正起动画。
        // 否则每条都新建一个 16ms 定时器、各自写 Opacity、各自 Hide()：既反复重绘，
        // 后一条还会在窗口已经隐藏之后再动一次透明度，把已藏起来的窗口重新拉出来闪一下。
        if (_isFadingOut) return;

        _fadeOutTimer?.Stop();
        _fadeOutTimer = null;

        // 淡出作用在画面上（ClockSurface），不改窗口本身的 Opacity：
        // 全屏透明窗口每帧重设 Window.Opacity 会走分层窗口 alpha 合成，4K 下非常贵——
        // 用户感知就是「点退出后卡半秒」。画面层淡出只重绘场景内容。
        void SetFade(double value)
        {
            if (Surface is { } surface) surface.Opacity = value;
            else Opacity = value;
        }

        if (!IsVisible)
        {
            // 窗口已经不在屏幕上：不需要淡出，只保证下一次显示从全不透明开始
            SetFade(1);
            Hide();
            return;
        }

        if (durationMs <= 0)
        {
            SetFade(1);
            Hide();
            return;
        }

        _isFadingOut = true;
        var steps = Math.Max(1, durationMs / 16);
        var interval = Math.Max(1, durationMs / steps);
        var start = DateTime.UtcNow;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(interval) };
        _fadeOutTimer = timer;
        timer.Tick += (_, _) =>
        {
            var elapsed = (DateTime.UtcNow - start).TotalMilliseconds;
            var t = Math.Clamp(elapsed / durationMs, 0, 1);
            // ease-in：透明度先慢慢退、最后一小段快速收掉（「越走越快」）。
            // 以前用的 smoothstep 两端都慢，退出收尾拖沓；QuadraticEaseIn 起步足够缓，
            // 又不像三次方那样前半段几乎不动。
            var eased = FadeOutEasing.Ease(t);
            SetFade(1 - eased);

            if (t < 1) return;

            timer.Stop();
            if (ReferenceEquals(_fadeOutTimer, timer)) _fadeOutTimer = null;
            _isFadingOut = false;   // 淡出结束即复位：下一次 Hide 才能重新起一条动画
            SetFade(1);   // 复位：下次 Show 时开屏动画从全不透明开始
            Hide();
        };
        timer.Start();
    }

    /// <summary>
    /// 找 ClassIsland 主界面（顶部课表栏）的窗口句柄。
    /// 不按枚举所有同进程窗口来猜——那样会把设置页、对话框也一起抬起来。
    /// </summary>
    private static IntPtr FindClassIslandMainWindowHandle()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return IntPtr.Zero;

        foreach (var window in desktop.Windows)
        {
            var typeName = window.GetType().FullName;
            if (typeName is null || !typeName.Contains("MainWindow", StringComparison.Ordinal)) continue;
            if (!window.IsVisible) continue;

            var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle != IntPtr.Zero) return handle;
        }

        return IntPtr.Zero;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.F11)
        {
            (DataContext as FullScreenClockViewModel)?.ExitFullScreen();
            e.Handled = true;
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        Cursor = Cursor.Default;

        // 复用同一个 DispatcherTimer：以前每次移动都 new 一个 CTS + Task.Delay(10s) 再取消，
        // 高频指针移动下每秒会造出几百个定时器注册与任务对象。这里只是把 10 秒的计时重新起算，
        // 零分配，也不产生任何后台任务。
        if (_hideCursorTimer is null)
        {
            _hideCursorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _hideCursorTimer.Tick += (_, _) =>
            {
                _hideCursorTimer!.Stop();
                Cursor = null;
            };
        }

        _hideCursorTimer.Stop();
        _hideCursorTimer.Start();
    }
}
