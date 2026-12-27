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

public partial class FullScreenClockWindow : Window
{
    private const int TopmostGuardIntervalMs = 2000;

    private DispatcherTimer? _hideCursorTimer;
    private DispatcherTimer? _fadeOutTimer;

    private static readonly Easing FadeOutEasing = new QuadraticEaseIn();

    private bool _isFadingOut;

    private int _introGeneration;

    private const int IntroAttachRetryLimit = 60;
    private bool _reassertPosted;
    private readonly DispatcherTimer _topmostGuardTimer =
        new() { Interval = TimeSpan.FromMilliseconds(TopmostGuardIntervalMs) };

    private readonly DispatcherTimer _fullTimer =
            new() { Interval = TimeSpan.FromMilliseconds(1500) };

    public FullScreenClockWindow()
    {
        InitializeComponent();
        HookBackgroundModes();
        KeyDown += OnKeyDown;
        PointerMoved += OnPointerMoved;

        PropertyChanged += (_, e) =>
                {
                    if (e.Property == Visual.IsVisibleProperty)
                    {
                        if (!IsVisible) (DataContext as FullScreenClockViewModel)?.ResetPositionLimits();
                        UpdateTopmostGuardTimer();
                    }
                    else if (e.Property == WindowStateProperty)
                    {
                        if (IsVisible && WindowState == WindowState.Normal) ReassertFullScreenSoon();
                        UpdateTopmostGuardTimer();
                    }
                };
        Closed += (_, _) =>
        {
            _topmostGuardTimer.Stop();
            _fullTimer.Stop();
            _fadeOutTimer?.Stop();
            _fadeOutTimer = null;
            _isFadingOut = false;
            _hideCursorTimer?.Stop();
            _hideCursorTimer = null;
            (DataContext as FullScreenClockViewModel)?.ResetPositionLimits();
        };

        _topmostGuardTimer.Tick += (_, _) => ArrangeClassIslandTopmost();
        _fullTimer.Tick += (_, _) => EnsureFullScreenState();

        Opened += (_, _) =>
                {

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
            UpdateTopmostGuardTimer();
        };
    }

    private void UpdateTopmostGuardTimer()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            if (!_topmostGuardTimer.IsEnabled) _topmostGuardTimer.Start();
            if (!_fullTimer.IsEnabled) _fullTimer.Start();
        }
        else
        {
            _topmostGuardTimer.Stop();
            _fullTimer.Stop();
        }
    }

    private void EnsureFullScreenState()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) return;

        if (WindowState != WindowState.FullScreen)
            WindowState = WindowState.FullScreen;

        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero || NativeFullScreen.CoversMonitor(handle)) return;

        if (NativeFullScreen.ForceCoverMonitor(handle)) ArrangeClassIslandTopmost();
    }

    public void ReassertFullScreen()
    {
        try
        {
            EnsureFullScreenState();
        }
        catch
        {

        }
    }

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

        }
    }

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

    public void PrepareForExit()
    {
        _topmostGuardTimer.Stop();
        _fullTimer.Stop();
    }

    public void PrepareForIntro(Bitmap? priorScreenshot = null)
    {
        _introGeneration++;
        Surface?.PrepareIntro(priorScreenshot);

        if (Surface is { } surface) surface.Opacity = 1;
    }

    public void BeginBackgroundIntro(Bitmap? priorScreenshot)
    {
        StartIntroWhenAttached(++_introGeneration, priorScreenshot, 0);
    }

    private void StartIntroWhenAttached(int generation, Bitmap? priorScreenshot, int attempt)
    {
        if (generation != _introGeneration) return;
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

    public void HideWithFade(int durationMs)
    {

        if (_isFadingOut) return;

        _fadeOutTimer?.Stop();
        _fadeOutTimer = null;

        void SetFade(double value)
        {
            if (Surface is { } surface) surface.Opacity = value;
            else Opacity = value;
        }

        if (!IsVisible)
        {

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

            var eased = FadeOutEasing.Ease(t);
            SetFade(1 - eased);

            if (t < 1) return;

            timer.Stop();
            if (ReferenceEquals(_fadeOutTimer, timer)) _fadeOutTimer = null;
            _isFadingOut = false;
            SetFade(1);
            Hide();
        };
        timer.Start();
    }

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
#if DEBUG
        if (e.Key == Key.F9)
        {
            Surface.ToggleDebugOutlines();
            e.Handled = true;
            return;
        }
#endif

        if (e.Key is Key.Escape or Key.F11)
        {
            (DataContext as FullScreenClockViewModel)?.ExitFullScreen();
            e.Handled = true;
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        Cursor = Cursor.Default;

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
