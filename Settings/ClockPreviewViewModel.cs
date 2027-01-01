using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Threading;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.ViewModels;

namespace LargeScreenClockRevived.Settings;

public sealed class ClockPreviewViewModel : INotifyPropertyChanged, IDisposable
{
    private const int BackgroundDebounceMs = 1000;
    private const int RefreshProgressMs = 800;
    private const int ProgressTickMs = 16;
    private static readonly Easing ProgressEasing = new CubicEaseOut();

    private static readonly HashSet<string> BackgroundKeys = new(StringComparer.Ordinal)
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

    private readonly PluginSettings _settings;
    private readonly ClockViewModelFactory _factory;
    private readonly DispatcherTimer _syncTimer;
    private readonly DispatcherTimer _layoutTimer;
    private readonly DispatcherTimer _backgroundTimer;
    private readonly DispatcherTimer _progressTimer;
    private readonly DispatcherTimer _layoutAdjustTimer;
    private readonly DispatcherTimer _layoutPinWatch;
    private FullScreenClockViewModel? _viewModel;
    private NoiseLevelAnimator? _animator;
    private DateTime _progressStart;
    private double _progress;
    private bool _syncing;
    private bool _active;
    private bool _layoutPinned;
    private bool _disposed;
    private Size _previewSize = new(1920, 1080);

    public ClockPreviewViewModel(PluginSettings settings, ClockViewModelFactory factory)
    {
        _settings = settings;
        _factory = factory;

        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        _syncTimer.Tick += OnSyncTick;

        _layoutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _layoutTimer.Tick += OnLayoutTick;

        _backgroundTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(BackgroundDebounceMs) };
        _backgroundTimer.Tick += OnBackgroundTick;

        _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ProgressTickMs) };
        _progressTimer.Tick += OnProgressTick;

        _layoutAdjustTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _layoutAdjustTimer.Tick += OnLayoutAdjustTick;

        _layoutPinWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _layoutPinWatch.Tick += OnLayoutPinWatchTick;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public FullScreenClockViewModel? PreviewVm => _viewModel;

    public bool IsActive => _active;

    public bool HasPendingTimers =>
        _syncTimer.IsEnabled || _layoutTimer.IsEnabled || _backgroundTimer.IsEnabled ||
        _progressTimer.IsEnabled || _layoutAdjustTimer.IsEnabled || _layoutPinWatch.IsEnabled;

    public double SourceWidth => _previewSize.Width;

    public double SourceHeight => _previewSize.Height;

    public double PreviewWidth => _previewSize.Width * PluginSettings.PreviewRenderScale;

    public double PreviewHeight => _previewSize.Height * PluginSettings.PreviewRenderScale;

    public double PreviewAspectRatio => _previewSize.Height <= 0 ? 16.0 / 9.0 : _previewSize.Width / _previewSize.Height;

    public ScaleTransform ScaleTransform { get; } =
        new(PluginSettings.PreviewRenderScale, PluginSettings.PreviewRenderScale);

    public double RefreshProgress
    {
        get => _progress;
        private set
        {
            if (Math.Abs(_progress - value) < 0.01) return;
            _progress = value;
            OnPropertyChanged();
        }
    }

    public Func<bool>? IsLayoutPointerBusy { get; set; }

    public void Activate(Size? screenSize = null)
    {
        if (_disposed) return;
        if (screenSize is { Width: > 0, Height: > 0 } size)
            UpdateSize(size);
        EnsureViewModel();
        if (_active) return;

        _active = true;
        _syncTimer.Start();

        _syncing = true;
        try { _viewModel?.RefreshForPreview(); }
        finally { _syncing = false; }

        StartProgress();
    }

    public void Deactivate()
    {
        _active = false;
        StopTimers();
        _layoutPinned = false;
        _settings.AdjustingLayout = false;

        if (_viewModel is { } viewModel)
        {
            viewModel.NoiseProgressTargetChanged -= OnNoiseTargetChanged;
            viewModel.Dispose();
        }

        if (_animator is not null)
        {
            _animator.ProgressChanged -= OnNoiseProgressChanged;
            _animator.Dispose();
        }

        _animator = null;
        _viewModel = null;
        OnPropertyChanged(nameof(PreviewVm));
    }

    public void UpdateSize(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        if (Math.Abs(_previewSize.Width - size.Width) < 0.01 &&
            Math.Abs(_previewSize.Height - size.Height) < 0.01)
            return;

        _previewSize = size;
        OnPropertyChanged(nameof(SourceWidth));
        OnPropertyChanged(nameof(SourceHeight));
        OnPropertyChanged(nameof(PreviewWidth));
        OnPropertyChanged(nameof(PreviewHeight));
        OnPropertyChanged(nameof(PreviewAspectRatio));
    }

    public void OnSettingsChanged(string? propertyName)
    {
        if (!_active) return;
        if (string.IsNullOrEmpty(propertyName))
        {
            ScheduleLayoutRefresh();
            return;
        }

        if (BackgroundKeys.Contains(propertyName))
        {
            ScheduleBackgroundRefresh();
            return;
        }

        if (propertyName is nameof(PluginSettings.ComponentLayouts))
        {
            ScheduleLayoutRefresh();
            return;
        }

        ScheduleRefresh();
    }

    public void ScheduleRefresh()
    {
        if (!_active || _syncing) return;
        _syncTimer.Stop();
        _syncTimer.Start();
    }

    public void ScheduleLayoutRefresh()
    {
        if (!_active || _syncing) return;
        _layoutTimer.Stop();
        _layoutTimer.Start();
    }

    public void ScheduleBackgroundRefresh()
    {
        if (!_active || _syncing) return;
        _backgroundTimer.Stop();
        _backgroundTimer.Start();
        _progressTimer.Stop();
        RefreshProgress = 0;
    }

    public void RefreshNow()
    {
        if (!_active) return;
        _syncTimer.Stop();
        _backgroundTimer.Stop();
        _layoutTimer.Stop();
        StartProgress();
        RefreshCore();
    }

    public void FlushPending()
    {
        if (!_active) return;
        if (_syncTimer.IsEnabled || _layoutTimer.IsEnabled || _backgroundTimer.IsEnabled)
            RefreshNow();
    }

    public void BeginLayoutPointerDrag()
    {
        _layoutPinned = true;
        BeginLayoutAdjust();
        _layoutPinWatch.Start();
    }

    public void EndLayoutPointerDrag()
    {
        _layoutPinned = false;
        _layoutPinWatch.Stop();
        BeginLayoutAdjust();
    }

    public void BeginLayoutAdjust()
    {
        if (!_active) return;
        _settings.AdjustingLayout = true;
        _layoutAdjustTimer.Stop();
        _layoutAdjustTimer.Start();
    }

    public void EndLayoutAdjust()
    {
        _layoutPinned = false;
        _layoutPinWatch.Stop();
        _layoutAdjustTimer.Stop();
        _settings.AdjustingLayout = false;
    }

    private void EnsureViewModel()
    {
        if (_viewModel is not null) return;
        var viewModel = _factory.Create();
        var animator = new NoiseLevelAnimator();
        animator.ProgressChanged += OnNoiseProgressChanged;
        viewModel.NoiseProgressTargetChanged += OnNoiseTargetChanged;
        viewModel.SetAnimatedProgress(animator.Current);
        _viewModel = viewModel;
        _animator = animator;
        OnPropertyChanged(nameof(PreviewVm));
    }

    private void StopTimers()
    {
        _syncTimer.Stop();
        _layoutTimer.Stop();
        _backgroundTimer.Stop();
        _progressTimer.Stop();
        _layoutAdjustTimer.Stop();
        _layoutPinWatch.Stop();
    }

    private void RefreshCore()
    {
        _syncing = true;
        try { _viewModel?.RefreshForPreview(); }
        finally { _syncing = false; }
    }

    private void StartProgress()
    {
        RefreshProgress = 0;
        _progressStart = DateTime.UtcNow;
        if (!_progressTimer.IsEnabled) _progressTimer.Start();
    }

    private void OnSyncTick(object? sender, EventArgs e)
    {
        _syncTimer.Stop();
        StartProgress();
        RefreshCore();
    }

    private void OnLayoutTick(object? sender, EventArgs e)
    {
        _layoutTimer.Stop();
        RefreshCore();
    }

    private void OnBackgroundTick(object? sender, EventArgs e)
    {
        _backgroundTimer.Stop();
        RefreshCore();
        StartProgress();
    }

    private void OnProgressTick(object? sender, EventArgs e)
    {
        var elapsedMs = (DateTime.UtcNow - _progressStart).TotalMilliseconds;
        var linear = Math.Clamp(elapsedMs / RefreshProgressMs, 0, 1);
        RefreshProgress = ProgressEasing.Ease(linear) * 100;
        if (linear >= 1) _progressTimer.Stop();
    }

    private void OnLayoutAdjustTick(object? sender, EventArgs e)
    {
        if (_layoutPinned)
        {
            if (!_layoutPinWatch.IsEnabled) _layoutPinWatch.Start();
            return;
        }

        _layoutAdjustTimer.Stop();
        _settings.AdjustingLayout = false;
    }

    private void OnLayoutPinWatchTick(object? sender, EventArgs e)
    {
        if (!_layoutPinned) return;
        if (IsLayoutPointerBusy?.Invoke() == true) return;
        _layoutPinned = false;
        _layoutPinWatch.Stop();
        BeginLayoutAdjust();
    }

    private void OnNoiseTargetChanged(object? sender, double target)
        => _animator?.SetTarget(target);

    private void OnNoiseProgressChanged(double value)
    {
        if (_viewModel is not { } viewModel) return;
        if (Dispatcher.UIThread.CheckAccess()) viewModel.SetAnimatedProgress(value);
        else Dispatcher.UIThread.Post(() => viewModel.SetAnimatedProgress(value));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Deactivate();
    }
}
