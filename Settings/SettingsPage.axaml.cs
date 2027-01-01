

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

[FullWidthPage]
public partial class SettingsPage : SettingsPageBase, INotifyPropertyChanged
{

    private readonly PluginSettings _settings;

    private DispatcherTimer? _previewSyncTimer;

    private bool _previewSyncing;

    private DispatcherTimer? _bgPreviewTimer;

    private DispatcherTimer? _previewTimer;

    private DateTime _previewStart;

    private double _previewProgress;

    private bool _previewReleased;

    private const int BackgroundPreviewDebounceMs = 1000;

    private const int PreviewRefreshProgressMs = 800;

    private const int PreviewRefreshProgressTickMs = 16;

    private static readonly Easing PreviewProgressEasing = new CubicEaseOut();

    private static readonly HashSet<string> BackgroundPreviewKeys = new(StringComparer.Ordinal)
    {
        nameof(PluginSettings.BackgroundKind),
        nameof(PluginSettings.BackgroundDim),
        nameof(PluginSettings.WallpaperZoom),
        nameof(PluginSettings.WallpaperBlurRadius),
        nameof(PluginSettings.BackgroundImageFile),
        nameof(PluginSettings.BackgroundImageStretch),
        nameof(PluginSettings.CurrentScreenZoom),
        nameof(PluginSettings.CurrentScreenDim),
        nameof(PluginSettings.BaseLayer),
    };

    private DispatcherTimer? _layoutAdjustTimer;

    private bool _layoutPinned;

    private IPointer? _layoutPointer;

    private readonly List<Slider> _layoutSliders = new();
    private DispatcherTimer? _layoutPinWatch;

    private readonly ClockViewModelFactory _viewModelFactory;
    private readonly ClockSessionController _clockSessionController;
    private readonly CameraActivityService _cameraService;
    private readonly EarthquakeReader _earthquakeReader;
    private readonly DecibelMeterService _decibelService;
    private readonly SettingsService _settingsService;
    private readonly PresetService _presetService;
    private FullScreenClockViewModel? _previewViewModel;
    private NoiseLevelAnimator? _previewNoiseAnimator;

    private string _cameraHint = "";

    private bool _quakeAvailable;

    public SettingsPage()
        : this(
            Plugin.Settings!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!)
    {
    }

    public SettingsPage(
        PluginSettings settings,
        ClockViewModelFactory viewModelFactory,
        ClockSessionController clockSessionController,
        CameraActivityService cameraService,
        EarthquakeReader earthquakeReader,
        DecibelMeterService decibelService,
        SettingsService settingsService,
        PresetService presetService)
    {
        InitializeComponent();
        _settings = settings;
        _viewModelFactory = viewModelFactory
                            ?? throw new InvalidOperationException("SettingsPage 需要 ClockViewModelFactory");
        _clockSessionController = clockSessionController
                                  ?? throw new InvalidOperationException("SettingsPage 需要 ClockSessionController");
        _cameraService = cameraService
                         ?? throw new InvalidOperationException("SettingsPage 需要 CameraActivityService");
        _earthquakeReader = earthquakeReader
                            ?? throw new InvalidOperationException("SettingsPage 需要 EarthquakeReader");
        _decibelService = decibelService
                          ?? throw new InvalidOperationException("SettingsPage 需要 DecibelMeterService");
        _settingsService = settingsService
                           ?? throw new InvalidOperationException("SettingsPage 需要 SettingsService");
        _presetService = presetService
                         ?? throw new InvalidOperationException("SettingsPage 需要 PresetService");
        InitializeComponentItems();
        RefreshMicrophoneOptions();
        EnsurePreviewViewModel();

        Loaded += (_, _) =>
                {
                    EnsurePreviewViewModel();
                    HookLayoutSliders();
                    RefreshMicrophoneOptions();
                    SubscribeSharedEvents();
                    SubscribeMicrophoneEvents();
                    RestorePreviewBackgroundIfNeeded();
                };

        Unloaded += (_, _) =>
                {
                    UnsubscribeMicrophoneEvents();
                    UnsubscribeSharedEvents();
                    StopLayoutAdjust();
                    ReleasePreviewResources();
                    DisposePreviewViewModel();
                };

        DataContext = this;

#if DEBUG
        InstallDebugSettings();
#endif

        ClockThemeApplier.Apply(_settings, CiIsDark);
        ApplyThemeFromSettings();

        Loaded += (_, _) =>
                {
                    if (_dataLoaded) return;
                    _dataLoaded = true;
                    _ = LoadPageDataAsync();
                };

        StartPreviewSync();

        ActualThemeVariantChanged += (_, _) => ApplyThemeFromSettings();
    }

    private async Task LoadPageDataAsync()
    {
        try
        {
            await Task.Yield();
            _quakeAvailable = await Task.Run(CheckEarthquakePlugin);
            OnPropertyChanged(nameof(ShowEarthquakePluginHint));
            RefreshMicrophoneOptions();
            await LoadCameraDevicesAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsPage] 延迟加载失败: {ex}");
        }
    }

    private void SubscribeSharedEvents()
    {
        _settings.PropertyChanged -= OnSettingsPropertyChanged;
        _settings.PropertyChanged += OnSettingsPropertyChanged;
    }

    private void UnsubscribeSharedEvents()
    {
        _settings.PropertyChanged -= OnSettingsPropertyChanged;

        _previewSyncTimer?.Stop();
        _bgPreviewTimer?.Stop();
        _layoutPreviewTimer?.Stop();
        StopPreviewProgress();
    }

    private bool _dataLoaded;

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {

        if (e.PropertyName is nameof(PluginSettings.MicrophoneDeviceId)
            or nameof(PluginSettings.MicrophoneDeviceName))
        {
            OnPropertyChanged(nameof(SelectedMicrophoneOption));
            OnPropertyChanged(nameof(MicrophoneLabel));
        }

        if (e.PropertyName is { } name && BackgroundPreviewKeys.Contains(name))
        {
            ScheduleBackgroundPreviewRefresh();
            return;
        }

        if (e.PropertyName is nameof(PluginSettings.ComponentLayouts))
        {

            ScheduleLayoutPreviewSync();
            return;
        }

        SchedulePreviewSync();
    }

    public FullScreenClockViewModel? PreviewVm => _previewViewModel;

    private void EnsurePreviewViewModel()
    {
        if (_previewViewModel is not null) return;

        var viewModel = _viewModelFactory.Create();
        var animator = new NoiseLevelAnimator();
        animator.ProgressChanged += OnPreviewNoiseProgressChanged;
        viewModel.NoiseProgressTargetChanged += OnPreviewNoiseTargetChanged;
        _previewViewModel = viewModel;
        _previewNoiseAnimator = animator;
        OnPropertyChanged(nameof(PreviewVm));
    }

    private void DisposePreviewViewModel()
    {
        if (_previewViewModel is not { } viewModel) return;

        viewModel.NoiseProgressTargetChanged -= OnPreviewNoiseTargetChanged;
        if (_previewNoiseAnimator is not null)
        {
            _previewNoiseAnimator.ProgressChanged -= OnPreviewNoiseProgressChanged;
            _previewNoiseAnimator.Dispose();
        }
        _previewNoiseAnimator = null;
        viewModel.Dispose();
        _previewViewModel = null;
        OnPropertyChanged(nameof(PreviewVm));
    }

    private void OnPreviewNoiseTargetChanged(object? sender, double target)
        => _previewNoiseAnimator?.SetTarget(target);

    private void OnPreviewNoiseProgressChanged(double value)
    {
        if (_previewViewModel is not { } viewModel) return;
        if (Dispatcher.UIThread.CheckAccess()) viewModel.SetAnimatedProgress(value);
        else Dispatcher.UIThread.Post(() => viewModel.SetAnimatedProgress(value));
    }

    private Size _previewSize = new(1920, 1080);

    public double PreviewSourceWidth => _previewSize.Width;

    public double PreviewSourceHeight => _previewSize.Height;

    public double PreviewWidth => _previewSize.Width * PluginSettings.PreviewRenderScale;

    public double PreviewHeight => _previewSize.Height * PluginSettings.PreviewRenderScale;

    public ScaleTransform PreviewScaleTransform { get; } =
            new(PluginSettings.PreviewRenderScale, PluginSettings.PreviewRenderScale);

    public double PreviewRefreshProgress
    {
        get => _previewProgress;
        private set
        {
            if (Math.Abs(_previewProgress - value) < 0.01) return;
            _previewProgress = value;
            OnPropertyChanged(nameof(PreviewRefreshProgress));
        }
    }

    private void UpdatePreviewSize()
    {
        try
        {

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
            _previewSize = new Size(1920, 1080);
        }

        OnPropertyChanged(nameof(PreviewSourceWidth));
        OnPropertyChanged(nameof(PreviewSourceHeight));
        OnPropertyChanged(nameof(PreviewWidth));
        OnPropertyChanged(nameof(PreviewHeight));
    }

    private void StartPreviewSync()
    {
        UpdatePreviewSize();

        _previewSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        _previewSyncTimer.Tick += (_, _) =>
        {
            _previewSyncTimer!.Stop();

            StartPreviewProgress();

            _previewSyncing = true;
            try { _previewViewModel?.RefreshForPreview(); }
            finally { _previewSyncing = false; }
        };

        Loaded += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            UpdatePreviewSize();
            _previewSyncing = true;
            try { _previewViewModel?.RefreshForPreview(); }
            finally { _previewSyncing = false; }
        }, DispatcherPriority.Background);
    }

    private void SchedulePreviewSync(bool immediate = false)
    {
        if (_previewSyncing) return;

        if (immediate)
        {
            _previewSyncTimer?.Stop();
            _previewSyncing = true;
            try { _previewViewModel?.RefreshForPreview(); }
            finally { _previewSyncing = false; }
            return;
        }

        if (_bgPreviewTimer is { IsEnabled: true }) return;

        if (_previewSyncTimer is not { } timer) return;
        timer.Stop();
        timer.Start();
    }

    private DispatcherTimer? _layoutPreviewTimer;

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
                try { _previewViewModel?.RefreshForPreview(); }
                finally { _previewSyncing = false; }
            };
        }

        _layoutPreviewTimer.Stop();
        _layoutPreviewTimer.Start();
    }

    private void ScheduleBackgroundPreviewRefresh()
    {
        if (_previewSyncing) return;

        _bgPreviewTimer ??= CreateBackgroundPreviewTimer();
        _bgPreviewTimer.Stop();
        _bgPreviewTimer.Start();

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

    private void RefreshPreviewAfterBackgroundChange()
    {
        _previewSyncing = true;
        try { _previewViewModel?.RefreshForPreview(); }
        finally { _previewSyncing = false; }

        StartPreviewProgress();
    }

    private void StartPreviewProgress()
    {
        PreviewRefreshProgress = 0;
        _previewStart = DateTime.UtcNow;

        _previewTimer ??= CreatePreviewProgressTimer();
        if (!_previewTimer.IsEnabled) _previewTimer.Start();
    }

    private DispatcherTimer CreatePreviewProgressTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PreviewRefreshProgressTickMs) };
        timer.Tick += (_, _) =>
        {
            var elapsedMs = (DateTime.UtcNow - _previewStart).TotalMilliseconds;
            var linear = Math.Clamp(elapsedMs / PreviewRefreshProgressMs, 0, 1);

            PreviewRefreshProgress = PreviewProgressEasing.Ease(linear) * 100;
            if (linear >= 1) timer.Stop();
        };
        return timer;
    }

    private void StopPreviewProgress() => _previewTimer?.Stop();

    private void ReleasePreviewResources()
    {
        try
        {
            PreviewClockSurface.Background.ReleaseBitmaps();
        }
        catch (Exception ex)
        {

            Debug.WriteLine($"[SettingsPage] 释放预览背景位图失败：{ex.Message}");
        }

        _previewReleased = true;
        WallpaperCacheService.TrimMemoryCache();
    }

    private void RestorePreviewBackgroundIfNeeded()
    {
        if (!_previewReleased) return;
        _previewReleased = false;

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
