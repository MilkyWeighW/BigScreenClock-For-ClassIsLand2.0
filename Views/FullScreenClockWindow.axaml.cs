using System;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.ViewModels;

namespace LargeScreenClockRevived.Views;

public partial class FullScreenClockWindow : Window
{
    public const int FadeDurationBaseMs = 480;

    private const int TopmostGuardIntervalMs = 2000;

    private DispatcherTimer? _hideCursorTimer;
    private DispatcherTimer? _fadeTimer;

    private static readonly Easing FadeEasing = new QuadraticEaseIn();

    private bool _isFadingOut;
    private int _enterFadeGeneration;
    private bool _reassertPosted;
    private readonly DispatcherTimer _topmostGuardTimer =
        new() { Interval = TimeSpan.FromMilliseconds(TopmostGuardIntervalMs) };

    private readonly DispatcherTimer _fullTimer =
            new() { Interval = TimeSpan.FromMilliseconds(1500) };

    private readonly PluginSettings _windowSettings;

    public FullScreenClockWindow()
        : this(new PluginSettings())
    {
    }

    public FullScreenClockWindow(PluginSettings settings)
    {
        _windowSettings = settings;
        InitializeComponent();
        HookBackgroundModes();
#if DEBUG
        HookDebugWindowMode();
#endif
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
                        if (IsVisible && WindowState == WindowState.Normal && !IsWindowedMode)
                            ReassertFullScreenSoon();
                        UpdateTopmostGuardTimer();
                    }
                };
        Closed += (_, _) =>
        {
            _topmostGuardTimer.Stop();
            _fullTimer.Stop();
            _fadeTimer?.Stop();
            _fadeTimer = null;
            _isFadingOut = false;
            _hideCursorTimer?.Stop();
            _hideCursorTimer = null;
            (DataContext as FullScreenClockViewModel)?.ResetPositionLimits();
        };

        _topmostGuardTimer.Tick += (_, _) => ArrangeClassIslandTopmost();
        _fullTimer.Tick += (_, _) => EnsureFullScreenState();

        Opened += (_, _) =>
                {
                    if (!IsWindowedMode &&
                        WindowState is not (WindowState.FullScreen or WindowState.Minimized))
                    {
                        WindowState = WindowState.FullScreen;
                    }

                    if (!IsWindowedMode) ArrangeClassIslandTopmost();
                    UpdateTopmostGuardTimer();
                };
        Activated += (_, _) =>
        {
            if (!IsWindowedMode)
            {
                EnsureFullScreenState();
                ArrangeClassIslandTopmost();
            }
            UpdateTopmostGuardTimer();
        };
    }

#if !DEBUG
    private bool IsWindowedMode => false;
#endif

    private void UpdateTopmostGuardTimer()
    {
        if (IsVisible && WindowState != WindowState.Minimized && !IsWindowedMode)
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
        if (IsWindowedMode || !IsVisible || WindowState == WindowState.Minimized) return;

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
        if (_reassertPosted || IsWindowedMode) return;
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
        if (!_isFadingOut) return false;
        var from = GetBackgroundProgress();
        StartBackgroundTransition(from, 1, CurrentFadeDurationMs(), null);
        return true;
    }

    public void PrepareForExit()
    {
        _topmostGuardTimer.Stop();
        _fullTimer.Stop();
    }

    public void ShowInDisplayMode()
    {
        if (IsWindowedMode)
        {
            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
            Show();
            return;
        }

        WindowState = WindowState.FullScreen;
        Show();
        WindowState = WindowState.FullScreen;
    }

    public void RestoreDisplayMode()
    {
        if (IsWindowedMode)
        {
            WindowState = WindowState.Normal;
            Show();
            return;
        }

        WindowState = WindowState.Normal;
        Show();
        WindowState = WindowState.FullScreen;
    }

    public async Task PrepareForFadeInAsync()
    {
        _enterFadeGeneration++;
        _fadeTimer?.Stop();
        _fadeTimer = null;
        _isFadingOut = false;

        if (Surface is { } surface)
        {
            await surface.PrepareForFadeInAsync();
        }
        else
        {
            Opacity = 0;
        }
    }

    public void BeginEnterFade()
    {
        var generation = ++_enterFadeGeneration;
        StartEnterFadeWhenReady(generation, 0);
    }

    private void StartEnterFadeWhenReady(int generation, int attempt)
    {
        if (generation != _enterFadeGeneration) return;
        if (!IsVisible || Surface is not { } surface || !surface.IsAttachedToVisualTree())
        {
            if (attempt < 90)
            {
                DispatcherTimer.RunOnce(
                    () => StartEnterFadeWhenReady(generation, attempt + 1),
                    TimeSpan.FromMilliseconds(16));
            }
            else
            {
                SetBackgroundProgress(1);
            }
            return;
        }

        SetBackgroundProgress(0);
        var duration = CurrentFadeDurationMs();
        StartBackgroundTransition(0, 1, duration, null);
    }

    public static int FadeDurationMs(double animationSpeed)
        => (int)Math.Round(FadeDurationBaseMs / Math.Clamp(animationSpeed, 0.5, 2.0));

    private int CurrentFadeDurationMs()
        => FadeDurationMs(_windowSettings.AnimationSpeed);

    public void HideWithFade()
    {
        if (_isFadingOut) return;
        _enterFadeGeneration++;

        if (!IsVisible)
        {
            SetBackgroundProgress(1);
            Hide();
            Surface?.ReleaseHiddenResources();
            return;
        }

        var from = GetBackgroundProgress();
        StartBackgroundTransition(from, 0, CurrentFadeDurationMs(), () =>
        {
            Hide();
            Surface?.ReleaseHiddenResources();
        });
    }

    private double GetBackgroundProgress() => Surface?.BackgroundAnimationProgress ?? Opacity;

    private void SetBackgroundProgress(double value)
    {
        if (Surface is { } surface) surface.SetBackgroundAnimationProgress(value);
        else Opacity = value;
    }

    private void StartBackgroundTransition(double from, double to, int durationMs, Action? completed)
    {
        _fadeTimer?.Stop();
        _fadeTimer = null;

        from = Math.Clamp(from, 0, 1);
        to = Math.Clamp(to, 0, 1);
        _isFadingOut = to <= 0;

        void SetFade(double value)
        {
            SetBackgroundProgress(value);
        }

        if (durationMs <= 0)
        {
            SetFade(to);
            _isFadingOut = false;
            completed?.Invoke();
            return;
        }

        if (!IsVisible)
        {
            _isFadingOut = false;
            return;
        }

        SetFade(from);
        var steps = Math.Max(1, durationMs / 16);
        var interval = Math.Max(1, durationMs / steps);
        var start = DateTime.UtcNow;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(interval) };
        _fadeTimer = timer;
        timer.Tick += (_, _) =>
        {
            var elapsed = (DateTime.UtcNow - start).TotalMilliseconds;
            var t = Math.Clamp(elapsed / durationMs, 0, 1);
            var eased = FadeEasing.Ease(t);
            SetFade(from + (to - from) * eased);

            if (t < 1) return;

            timer.Stop();
            if (ReferenceEquals(_fadeTimer, timer)) _fadeTimer = null;
            _isFadingOut = false;
            SetFade(to);
            completed?.Invoke();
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
        if (e.Key == Key.F8)
        {
            _windowSettings.DebugWindowedMode = !_windowSettings.DebugWindowedMode;
            e.Handled = true;
            return;
        }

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
