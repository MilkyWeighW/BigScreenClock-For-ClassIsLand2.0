using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ClassIsland.Core;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.ViewModels;
using LargeScreenClockRevived.Views;
using Microsoft.Extensions.Hosting;

namespace LargeScreenClockRevived.Services;

public sealed class ClockSessionController : IHostedService, IDisposable
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MillisecondInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan FullScreenReassertDelay = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan FullScreenReassertFallbackDelay = TimeSpan.FromMilliseconds(320);

    private readonly PluginSettings _settings;
    private readonly FullScreenClockViewModel _viewModel;
    private readonly DecibelMeterService _decibelService;
    private readonly CameraActivityService _cameraService;
    private readonly IScheduleProvider _scheduleProvider;
    private readonly IPreventSleepService _preventSleepService;
    private readonly BackgroundCoordinator _backgroundCoordinator;
    private readonly NoiseLevelAnimator _noiseAnimator = new();

    private FullScreenClockWindow? _window;
    private DispatcherTimer? _updateTimer;
    private DispatcherTimer? _millisecondTimer;
    private DispatcherTimer? _minimizePauseTimer;
    private int _showSequence;
    private bool _runtimeOn;
    private bool _micStopped;
    private bool _paused;
    private bool _disposed;

    public ClockSessionController(
        PluginSettings settings,
        FullScreenClockViewModel viewModel,
        DecibelMeterService decibelService,
        CameraActivityService cameraService,
        IScheduleProvider scheduleProvider,
        IPreventSleepService preventSleepService,
        BackgroundCoordinator backgroundCoordinator)
    {
        _settings = settings;
        _viewModel = viewModel;
        _decibelService = decibelService;
        _cameraService = cameraService;
        _scheduleProvider = scheduleProvider;
        _preventSleepService = preventSleepService;
        _backgroundCoordinator = backgroundCoordinator;

        _viewModel.MinimizeRequested += OnMinimizeRequested;
        _viewModel.ExitRequested += OnExitRequested;
        _viewModel.NoiseProgressTargetChanged += OnNoiseProgressTargetChanged;
        _noiseAnimator.ProgressChanged += OnNoiseProgressChanged;
        _settings.PropertyChanged += OnSettingsPropertyChanged;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Dispatcher.UIThread.CheckAccess())
            DisposeCore();
        else
            await Dispatcher.UIThread.InvokeAsync(DisposeCore);
    }

    public void Show()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            _ = ShowAsync();
            return;
        }

        Dispatcher.UIThread.Post(() => _ = ShowAsync());
    }

    public void Hide()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            HideOnUiThread();
            return;
        }

        Dispatcher.UIThread.Post(HideOnUiThread);
    }

    public void Minimize()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            MinimizeOnUiThread();
            return;
        }

        Dispatcher.UIThread.Post(MinimizeOnUiThread);
    }

    private async Task ShowAsync()
    {
        if (_disposed) return;
        try
        {
            var showSeq = ++_showSequence;
            _window?.CancelHideFade();

            await _viewModel.PrepareForShowAsync();
            if (showSeq != _showSequence || _disposed) return;

            if (_window is null)
            {
                _window = CreateWindow();
            }

            if (_window.IsVisible)
            {
                if (_window.WindowState == WindowState.Minimized)
                {
                    await _backgroundCoordinator.CaptureCurrentScreenForShowAsync();
                    if (showSeq != _showSequence || _window is null || _disposed) return;

                    await _window.PrepareForFadeInAsync();
                    if (showSeq != _showSequence || _window is null || _disposed) return;

                    _window.RestoreDisplayMode();
                    _window.BeginEnterFade();
                    _window.ReassertFullScreen();
                    DispatcherTimer.RunOnce(
                        () => { if (showSeq == _showSequence) _window?.ReassertFullScreen(); },
                        FullScreenReassertDelay);
                }

                ResumeFromMinimizePause();
                _viewModel.SetDisplayVisible(true);
                _viewModel.RefreshAll();
                UpdateClockTimers();
                return;
            }

            _viewModel.BeginNewDisplaySession();
            await _viewModel.LoadTodayScheduleAsync();
            if (showSeq != _showSequence || _disposed) return;

            _viewModel.CompleteShowPreparation();
            EnsureRuntime();
            _viewModel.RefreshAll();

            await _backgroundCoordinator.CaptureCurrentScreenForShowAsync();
            if (showSeq != _showSequence || _window is null || _disposed) return;

            await _window.PrepareForFadeInAsync();
            if (showSeq != _showSequence || _window is null || _disposed) return;

            _window.ShowInDisplayMode();
            _window.BeginEnterFade();
            _window.ReassertFullScreen();

            DispatcherTimer.RunOnce(
                () => { if (showSeq == _showSequence) _window?.ReassertFullScreen(); },
                FullScreenReassertDelay);
            DispatcherTimer.RunOnce(
                () => { if (showSeq == _showSequence) _window?.ReassertFullScreen(); },
                FullScreenReassertFallbackDelay);

            _viewModel.SetDisplayVisible(true);
            UpdateClockTimers();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ClockSession] Show failed: {ex}");
        }
    }

    private FullScreenClockWindow CreateWindow()
    {
        var window = new FullScreenClockWindow(_settings) { DataContext = _viewModel };
        window.Closed += OnWindowClosed;
        window.Activated += OnWindowActivated;
        window.ActualThemeVariantChanged += OnWindowThemeVariantChanged;
        window.PropertyChanged += OnWindowPropertyChanged;
        return window;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _showSequence++;
        _viewModel.SetDisplayVisible(false);
        CancelMinimizePause();
        _paused = false;
        StopRuntime();
        SetMainWindowVisible(true);
        ReleaseWindow();
        UpdateClockTimers();
    }

    private void OnWindowActivated(object? sender, EventArgs e) => EnsureFullScreen();

    private void OnWindowThemeVariantChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed) _viewModel.RefreshThemePalette();
        });
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty)
            UpdateClockTimers();
    }

    private void OnMinimizeRequested(object? sender, EventArgs e) => Minimize();

    private void OnExitRequested(object? sender, EventArgs e) => Hide();

    private void OnNoiseProgressTargetChanged(object? sender, double target)
        => _noiseAnimator.SetTarget(target);

    private void OnNoiseProgressChanged(double value)
    {
        if (_disposed) return;
        if (Dispatcher.UIThread.CheckAccess())
            _viewModel.SetAnimatedProgress(value);
        else
            Dispatcher.UIThread.Post(() => _viewModel.SetAnimatedProgress(value));
    }

    private void OnSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginSettings.ComponentLayouts))
            UpdateClockTimers();
    }

    private void MinimizeOnUiThread()
    {
        if (_window is null || !_viewModel.IsWindowVisible) return;
        _window.WindowState = WindowState.Minimized;
        ShowCiMainWindow();
        _decibelService.StopMonitoring();
        _micStopped = true;
        ScheduleMinimizePause();
        UpdateClockTimers();
    }

    private void ScheduleMinimizePause()
    {
        CancelMinimizePause();
        if (!_settings.PauseWhenMinimized) return;

        var minutes = Math.Clamp(_settings.MinimizePauseMinutes, 1, 30);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(minutes) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(_minimizePauseTimer, timer)) _minimizePauseTimer = null;
            if (_window is null || !_viewModel.IsWindowVisible) return;
            if (_window.WindowState != WindowState.Minimized) return;
            PauseForMinimize();
        };
        _minimizePauseTimer = timer;
        timer.Start();
    }

    private void CancelMinimizePause()
    {
        _minimizePauseTimer?.Stop();
        _minimizePauseTimer = null;
    }

    private void PauseForMinimize()
    {
        if (_paused) return;
        _paused = true;
        StopRuntime();
    }

    private void ResumeFromMinimizePause()
    {
        var wasPaused = _paused;
        _paused = false;
        CancelMinimizePause();

        if (wasPaused)
        {
            _ = ReloadScheduleAfterResumeAsync();
        }

        EnsureRuntime();
        _viewModel.RefreshAll();
    }

    private async Task ReloadScheduleAfterResumeAsync()
    {
        try
        {
            await _viewModel.LoadTodayScheduleAsync();
            _viewModel.RefreshClassStartAfterResume();
            _viewModel.RefreshAll();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ClockSession] Reload schedule after resume failed: {ex}");
        }
    }

    private void EnsureFullScreen()
    {
        if (_window is null || !_viewModel.IsWindowVisible || !_window.IsVisible) return;
        if (_window.WindowState is WindowState.FullScreen or WindowState.Minimized) return;
        ResumeFromMinimizePause();
        _window.ShowInDisplayMode();
    }

    private void HideOnUiThread()
    {
        _showSequence++;
        CancelMinimizePause();
        _paused = false;
        _viewModel.CancelPendingWork();

        if (_window is { } window)
        {
            window.PrepareForExit();
            StopRuntime();
            window.HideWithFade();
        }
        else
        {
            StopRuntime();
        }

        _viewModel.SetDisplayVisible(false);
        SetMainWindowVisible(true);
        UpdateClockTimers();
    }

    private void EnsureRuntime()
    {
        if (_disposed) return;
        if (_runtimeOn)
        {
            if (_micStopped)
            {
                _decibelService.StartMonitoring();
                _micStopped = false;
            }

            UpdateClockTimers();
            return;
        }

        _runtimeOn = true;
        _micStopped = false;
        _scheduleProvider.TimeStateChanged -= OnTimeStateChanged;
        _scheduleProvider.TimeStateChanged += OnTimeStateChanged;
        StartUpdateTimer();
        _preventSleepService.Start();
        _decibelService.StartMonitoring();
        if (_settings.ShowCameraReminder) _cameraService.StartMonitoring();
        HitokotoService.Start();
        UpdateClockTimers();

        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && _runtimeOn) _viewModel.HandleClassStateChanged();
        });
    }

    private void StopRuntime()
    {
        _runtimeOn = false;
        _micStopped = false;
        StopUpdateTimer();
        _preventSleepService.Stop();
        _decibelService.StopMonitoring();
        _cameraService.StopMonitoring();
        _scheduleProvider.TimeStateChanged -= OnTimeStateChanged;
        _viewModel.CancelPendingWork();
        _noiseAnimator.Stop();
        HitokotoService.Stop();
        UpdateClockTimers();
    }

    private void OnTimeStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !_runtimeOn) return;
            _viewModel.HandleClassStateChanged();
        });
    }

    private void StartUpdateTimer()
    {
        if (_updateTimer is not null) return;
        _updateTimer = new DispatcherTimer { Interval = UpdateInterval };
        _updateTimer.Tick += (_, _) =>
        {
            if (_disposed || !_runtimeOn || _paused) return;
            _viewModel.RefreshAll();
        };
        _updateTimer.Start();
    }

    private void StopUpdateTimer()
    {
        _updateTimer?.Stop();
        _updateTimer = null;
    }

    private void UpdateClockTimers()
    {
        if (_disposed) return;

        if (_runtimeOn && !_paused && _viewModel.IsWindowVisible &&
            _window is { IsVisible: true, WindowState: not WindowState.Minimized } &&
            _viewModel.IsMillisecondComponentEnabled)
        {
            if (_millisecondTimer is null)
            {
                _millisecondTimer = new DispatcherTimer { Interval = MillisecondInterval };
                _millisecondTimer.Tick += OnMillisecondTick;
            }

            if (!_millisecondTimer.IsEnabled) _millisecondTimer.Start();
            _viewModel.UpdateMillisecondText();
        }
        else if (_millisecondTimer is { IsEnabled: true })
        {
            _millisecondTimer.Stop();
        }
    }

    private void OnMillisecondTick(object? sender, EventArgs e)
    {
        if (!_runtimeOn || _paused || !_viewModel.IsWindowVisible ||
            _window is not { IsVisible: true, WindowState: not WindowState.Minimized } ||
            !_viewModel.IsMillisecondComponentEnabled)
        {
            _millisecondTimer?.Stop();
            return;
        }

        _viewModel.UpdateMillisecondText();
    }

    private void ShowCiMainWindow()
    {
        if (AppBase.Current?.MainWindow is not { } main) return;
        main.Show();
        main.WindowState = WindowState.Normal;
        main.Activate();
    }

    private void SetMainWindowVisible(bool visible)
    {
        try
        {
            var lifetime = Application.Current?.ApplicationLifetime;
            if (lifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;

            foreach (var window in desktop.Windows)
            {
                if (ReferenceEquals(window, _window)) continue;
                var typeName = window.GetType().FullName ?? "";
                if (!typeName.Contains("MainWindow", StringComparison.Ordinal)) continue;

                if (visible && !window.IsVisible) window.Show();
                else if (!visible && window.IsVisible) window.Hide();
                break;
            }
        }
        catch
        {
            // 主窗口可能已被宿主关闭，显示状态切换失败无后续影响。
        }
    }

    private void ReleaseWindow()
    {
        if (_window is not { } window) return;
        window.Closed -= OnWindowClosed;
        window.Activated -= OnWindowActivated;
        window.ActualThemeVariantChanged -= OnWindowThemeVariantChanged;
        window.PropertyChanged -= OnWindowPropertyChanged;
        _window = null;
    }

    private void DisposeCore()
    {
        if (_disposed) return;
        _disposed = true;

        _showSequence++;
        CancelMinimizePause();
        _paused = false;
        StopRuntime();
        _settings.PropertyChanged -= OnSettingsPropertyChanged;
        _viewModel.MinimizeRequested -= OnMinimizeRequested;
        _viewModel.ExitRequested -= OnExitRequested;
        _viewModel.NoiseProgressTargetChanged -= OnNoiseProgressTargetChanged;
        _noiseAnimator.ProgressChanged -= OnNoiseProgressChanged;
        _noiseAnimator.Dispose();

        if (_window is { } window)
        {
            window.PrepareForExit();
            ReleaseWindow();
            window.Close();
        }
    }

    public void Dispose() => DisposeCore();
}
