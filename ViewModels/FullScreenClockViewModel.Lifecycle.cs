

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Timers;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using ClassIsland.Core;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Icons;
using ClassIsland.Core.Models.Components;
using ClassIsland.Shared.Enums;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.NoiseDetection;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.Views;
using Microsoft.Extensions.DependencyInjection;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel : INotifyPropertyChanged
{

    private ILessonsService? _lessonsService;
    private bool _lessonsReady;

    private int _refreshQueued;

    private DateTime _lastDateTextDay;

    private int _showSeq;
    private bool _runtimeOn;
    private bool _micStopped;

    private ILessonsService? LessonsService
    {
        get
        {
            if (!_lessonsReady)
            {
                _lessonsReady = true;
                try { _lessonsService = _serviceProvider.GetService<ILessonsService>(); }
                catch { _lessonsService = null; }
            }

            return _lessonsService;
        }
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

    private async Task ShowAsync()
    {
        if (_disposed) return;
        try
        {
            var showSeq = ++_showSeq;

            _window?.CancelHideFade();

            CiTimeService.Invalidate();
            CiThemeReader.Invalidate();
            EnsureCiThemeSubscribed();

            ShowDecibelMeter = _settings.ShowDecibelMeter;
            ShowCourseInfo = _settings.ShowCourseInfo;
            ClockFontSize = _settings.ClockFontSize;
            CourseInfoFontSize = _settings.CourseInfoFontSize;
            CountFontSize = _settings.CountFontSize;

            ApplyThemePalette();
            RefreshClockFont();

            RefreshAppearanceBindings();
            RefreshRemindersNow();

            UpdateEarthquakeAlert();

            if (_window == null)
            {
                _window = new FullScreenClockWindow { DataContext = this };
                _window.Closed += (_, _) =>
                {
                    IsWindowVisible = false;
                    CancelMinimizePause();
                    _paused = false;
                    StopRuntime();
                    SetMainWindowVisible(true);
                    _window = null;
                };

                _window.Activated += (_, _) => EnsureFullScreen();

                _window.ActualThemeVariantChanged += (_, _) => ApplyThemePalette();
            }

            if (_window.IsVisible)
            {

                if (_window.WindowState == WindowState.Minimized)
                {

                    var restoreShotTask = Task.Run(() => ScreenCaptureService.CapturePrimaryScreen(0.0, IntroScreenshotMaxWidth()));
                    var restoreCurrentScreenTask = WallpaperService.CaptureCurrentScreenForShowAsync();
                    var restoreShot = await restoreShotTask;
                    await restoreCurrentScreenTask;

                    if (showSeq != _showSeq || _window is null) return;

                    _window.PrepareForIntro(restoreShot);
                    _window.WindowState = WindowState.Normal;
                    _window.Show();
                    _window.WindowState = WindowState.FullScreen;

                    _window.BeginBackgroundIntro(restoreShot);
                    _window.ReassertFullScreen();
                    DispatcherTimer.RunOnce(() => _window?.ReassertFullScreen(), TimeSpan.FromMilliseconds(60));
                }

                ResumeFromMinimizePause();
                IsWindowVisible = true;
                RefreshAll();
                return;
            }

            _counter.StartNewClass();
            _counter.SetBreak(false);
            _currentClassName = "";
            _isInBreak = false;
            _noiseSig = "";
            CourseInfoText = "";
            LoadTodaySchedule();

            _classStartTime = LookupCiClassStart() ?? LookupCurrentClassStart() ?? _classStartTime;
            EnsureRuntime();
            RefreshAll();

            var introShotTask = Task.Run(() => ScreenCaptureService.CapturePrimaryScreen(0.0, IntroScreenshotMaxWidth()));
            var currentScreenTask = WallpaperService.CaptureCurrentScreenForShowAsync();
            var introShot = await introShotTask;
            await currentScreenTask;

            if (showSeq != _showSeq || _window is null) return;

            _window.PrepareForIntro(introShot);
            _window.WindowState = WindowState.FullScreen;
            _window.Show();

            _window.WindowState = WindowState.FullScreen;
            _window.BeginBackgroundIntro(introShot);

            _window.ReassertFullScreen();
            DispatcherTimer.RunOnce(() => _window?.ReassertFullScreen(), TimeSpan.FromMilliseconds(60));
            DispatcherTimer.RunOnce(() => _window?.ReassertFullScreen(), TimeSpan.FromMilliseconds(320));
            IsWindowVisible = true;

        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Clock] Show failed: {ex}");
        }
    }

    public void Minimize()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_window == null || !IsWindowVisible) return;
            _window.WindowState = WindowState.Minimized;
            ShowCiMainWindow();

            _decibelService.StopMonitoring();
            _micStopped = true;

            ScheduleMinimizePause();
        });
    }

    private System.Timers.Timer? _pauseTimer;
    private bool _paused;

    private void ScheduleMinimizePause()
    {
        CancelMinimizePause();
        if (!_settings.PauseWhenMinimized) return;

        var minutes = Math.Clamp(_settings.MinimizePauseMinutes, 1, 30);
        var timer = new System.Timers.Timer(minutes * 60_000.0) { AutoReset = false };
        timer.Elapsed += (_, _) =>
        {
            timer.Dispose();
            Dispatcher.UIThread.Post(() =>
            {

                if (!ReferenceEquals(_pauseTimer, timer)) return;
                _pauseTimer = null;
                if (_window is null || !IsWindowVisible) return;
                if (_window.WindowState != WindowState.Minimized) return;
                PauseForMinimize();
            });
        };
        _pauseTimer = timer;
        timer.Start();
    }

    private void CancelMinimizePause()
    {
        _pauseTimer?.Dispose();
        _pauseTimer = null;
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
            LoadTodaySchedule();
            _classStartTime = LookupCiClassStart() ?? LookupCurrentClassStart() ?? _classStartTime;
        }

        EnsureRuntime();
        RefreshAll();
    }

    private static void ShowCiMainWindow()
    {
        if (AppBase.Current?.MainWindow is not { } main) return;
        main.Show();
        main.WindowState = WindowState.Normal;
        main.Activate();
    }

    private void EnsureFullScreen()
    {
        if (_window == null || !IsWindowVisible || !_window.IsVisible) return;
        if (_window.WindowState is WindowState.FullScreen or WindowState.Minimized) return;
        ResumeFromMinimizePause();
        _window.Show();
        _window.WindowState = WindowState.FullScreen;

    }

    public void Hide()
    {
        Dispatcher.UIThread.Post(() =>
        {

            _showSeq++;

            CancelMinimizePause();
            _paused = false;

            if (_window is { } window)
            {

                window.PrepareForExit();

                StopRuntime();

                var speed = Math.Clamp(_settings.AnimationSpeed, 0.5, 2.0);
                window.HideWithFade((int)Math.Round(480 / speed));
            }

            if (_window is null) StopRuntime();
            IsWindowVisible = false;
            SetMainWindowVisible(true);
        });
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
            return;
        }

        _runtimeOn = true;
        _micStopped = false;
        SubscribeToClassEvents();
        StartUpdateTimer();
        StartAntiScreensaver();
        _decibelService.StartMonitoring();
        if (_settings.ShowCameraReminder) _cameraService.StartMonitoring();
        HitokotoService.Start();
    }

    private void StopRuntime()
    {
        _runtimeOn = false;
        _micStopped = false;
        StopUpdateTimer();
        StopAntiScreensaver();
        _decibelService.StopMonitoring();
        _cameraService.StopMonitoring();
        UnsubscribeToClassEvents();
        _progressAnimTimer?.Stop();
        HitokotoService.Stop();
    }

    private void StartUpdateTimer()
    {
        if (_updateTimer != null) return;
        _updateTimer = new System.Timers.Timer(1000);
        _updateTimer.Elapsed += (_, _) =>
        {

            if (Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
            Dispatcher.UIThread.Post(() =>
            {
                try { RefreshAll(); }
                finally { Interlocked.Exchange(ref _refreshQueued, 0); }
            });
        };
        _updateTimer.AutoReset = true;
        _updateTimer.Start();
    }

    private void StopUpdateTimer()
    {
        if (_updateTimer == null) return;
        _updateTimer.Stop();
        _updateTimer.Dispose();
        _updateTimer = null;
    }

    private string BuildDateText(DateTime now)
    {
        var solar = now.ToString("yyyy年M月d日 dddd");
        return _settings.DateStyle switch
        {
            1 => LunarDateText.ShortText(now) is { } lunar ? solar + " · " + lunar : solar,
            2 => LunarDateText.ClassicalText(now, _settings.ClassicalDateTemplate) ?? solar,
            _ => solar,
        };
    }

    private void RefreshAll()
    {

        var realNow = DateTime.Now;

        if (_scheduleDate != realNow.Date) ReloadTodayScheduleAsync();

        var now = CiTimeService.Now;
        CurrentTime = now.ToString("HH:mm:ss");

        if (now.Date != _lastDateTextDay || string.IsNullOrEmpty(CurrentDate))
        {
            _lastDateTextDay = now.Date;
            CurrentDate = BuildDateText(now);
        }

        UpdateDateSubtitle();

        if (LessonsService is { } lessons)
        {
            try { CurrentCourseName = lessons.CurrentSubject?.Name ?? ""; }
            catch { }
        }

        UpdateCourseInfo(NowVirtual);

        UpdateNoisyDisplay();

        UpdateAlertItems();

        UpdateEarthquakeAlert();

        _reminderTick++;
        if (_reminderTick % 3 == 0) RefreshComponents();
        if ((DateTime.Now - _lastWeatherRead).TotalSeconds >= 60)
        {
            _lastWeatherRead = DateTime.Now;
            RefreshWeather();
        }
    }

    private void SetMainWindowVisible(bool visible)
    {
        try
        {
            var lifetime = Avalonia.Application.Current?.ApplicationLifetime;
            if (lifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                foreach (var win in desktop.Windows)
                {
                    if (win == _window) continue;
                    var typeName = win.GetType().FullName ?? "";
                    if (typeName.Contains("MainWindow"))
                    {

                        if (visible && !win.IsVisible) win.Show();
                        else if (!visible && win.IsVisible) win.Hide();
                        break;
                    }
                }
            }
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;

    private void StartAntiScreensaver()
    {
        _sleepTimer?.Dispose();
        _sleepTimer = new System.Timers.Timer(25 * 60 * 1000);
        _sleepTimer.Elapsed += (_, _) => Dispatcher.UIThread.Post(ApplyAntiScreensaver);
        _sleepTimer.Start();
        ApplyAntiScreensaver();
    }

    private static void ApplyAntiScreensaver()
        => SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);

    private void StopAntiScreensaver()
    {
        _sleepTimer?.Dispose();
        _sleepTimer = null;

        SetThreadExecutionState(ES_CONTINUOUS);
    }

    private static int IntroScreenshotMaxWidth()
    {
        var width = ScreenCaptureService.GetPrimaryScreenPixelSize().Width;
        return width > 0 ? Math.Max(640, width / 2) : 0;
    }

    public void ExitFullScreen() => Hide();
}
