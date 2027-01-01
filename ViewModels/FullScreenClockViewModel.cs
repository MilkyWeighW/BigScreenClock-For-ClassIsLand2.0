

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
using ClassIsland.Core.Models.Theming;
using ClassIsland.Shared.Enums;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.NoiseDetection;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.Views;
using Microsoft.Extensions.DependencyInjection;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly PluginSettings _settings;
    private readonly DecibelMeterService _decibelService;
    private readonly CameraActivityService _cameraService;
    private readonly IClockProvider _clockProvider;
    private readonly IScheduleProvider _scheduleProvider;
    private readonly IWeatherProvider _weatherProvider;
    private readonly ICiSettingsProvider _ciSettingsProvider;
    private readonly IServiceProvider _serviceProvider;
    private readonly EarthquakeReader _earthquakeReader;
    private readonly NoiseCounter _counter = new();
    private CancellationTokenSource? _scheduleReadCts;
    private CancellationTokenSource? _weatherReadCts;
    private System.Timers.Timer? _updateTimer;
    private FullScreenClockWindow? _window;
    private bool _disposed;

    private LessonTimeline _timeline = LessonTimeline.Empty;
    private CancellationTokenSource? _clockFontCts;

    private static readonly IBrush CountNormalBrush = new SolidColorBrush(Color.Parse(SemanticColors.CountNormalHex(false)));
    private static readonly IBrush CountNoisyBrush = new SolidColorBrush(Color.Parse(SemanticColors.CountNoisyHex(false)));
    private static readonly IBrush CountNormalLightBrush = new SolidColorBrush(Color.Parse(SemanticColors.CountNormalHex(true)));
    private static readonly IBrush CountNoisyLightBrush = new SolidColorBrush(Color.Parse(SemanticColors.CountNoisyHex(true)));

    private IBrush CountNormal => VolumeAccentBrushForStage(2);

    private IBrush CountNoisy => VolumeAccentBrushForStage(5);

    public IBrush CountNormalForeground => CountNormal;

    public IBrush CountNoisyForeground => CountNoisy;

    private static readonly string[] SlotNames = NoiseLevelDisplay.SlotNames;

    private static readonly IBrush[] SlotBrushes = BuildSlotBrushes(LevelSlotCalculator.SlotColors);

    private static readonly IBrush[] SlotTextBrushesDark = BuildSlotBrushes(LevelSlotCalculator.SlotTextColors(false));
    private static readonly IBrush[] SlotTextBrushesLight = BuildSlotBrushes(LevelSlotCalculator.SlotTextColors(true));

    private static readonly IBrush[] SlotReachedBrushesDark = BuildReachedBrushes(false);
    private static readonly IBrush[] SlotReachedBrushesLight = BuildReachedBrushes(true);

    private IBrush? _rainColorBrush;

    private IThemeService? _ciThemeService;
    private bool _ciThemeHooked;
    private bool _ciResourcesHooked;

    private const double SlotFadeDark = 0.35;
    private const double SlotFadeLight = 0.5;

    private static IBrush[] BuildReachedBrushes(bool light)
    {
        var colors = new uint[SlotNames.Length];
        for (var i = 0; i < colors.Length; i++)
            colors[i] = LevelSlotCalculator.ReachedColorOf(i, light);
        return BuildSlotBrushes(colors);
    }

    private static IBrush[] BuildSlotBrushes(uint[] colors)
    {
        var brushes = new IBrush[colors.Length];
        for (var i = 0; i < brushes.Length; i++)
        {
            var c = colors[i];
            brushes[i] = new SolidColorBrush(Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c));
        }
        return brushes;
    }

    private readonly ObservableCollection<NoiseLevelSlotItem> _noiseLevelSlots = new();

    private string _currentTime = "00:00:00";
    private string _currentDate = "";
    private string _currentCourseName = "";
    private string _currentClassName = "";
    private bool _isWindowVisible;
    private bool _isInBreak;
    private DateTime _classStartTime;
    private string _courseInfoText = "";
    private DateTime _scheduleDate;
    private System.Timers.Timer? _sleepTimer;
    private string _noiseSig = "";

    private readonly ReminderData _reminderData = new();

    private readonly List<AlertInfo> _weatherAlerts = new();
    private int _reminderTick;
    private DateTime _lastWeatherRead = DateTime.MinValue;

    public FullScreenClockViewModel(
        PluginSettings settings,
        DecibelMeterService decibelService,
        CameraActivityService cameraService,
        IClockProvider clockProvider,
        IScheduleProvider scheduleProvider,
        IWeatherProvider weatherProvider,
        ICiSettingsProvider ciSettingsProvider,
        IServiceProvider serviceProvider)
    {
        _settings = settings;
        _decibelService = decibelService;
        _cameraService = cameraService;
        _clockProvider = clockProvider;
        _scheduleProvider = scheduleProvider;
        _weatherProvider = weatherProvider;
        _ciSettingsProvider = ciSettingsProvider;
        _serviceProvider = serviceProvider;
        _earthquakeReader = new EarthquakeReader(serviceProvider);

        EnsureCiThemeSubscribed();

        _decibelService.PropertyChanged += OnDecibelPropertyChanged;
        _decibelService.NoiseEventRaised += OnNoiseEventRaised;
        _settings.PropertyChanged += OnSettingsPropertyChanged;
        HitokotoService.Fetched += OnHitokotoFetched;
        HookClockTicker();

        for (var i = 0; i < SlotNames.Length; i++)
            _noiseLevelSlots.Add(new NoiseLevelSlotItem(SlotNames[i], SlotTextBrushesDark[i], SlotReachedBrushesDark[i]));
        ApplySlotTheme();
        UpdateNoiseLevelSlots();
    }

    private DateTime NowVirtual => _clockProvider.GetNow();

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(PluginSettings.ClockFontSize)
            or nameof(PluginSettings.CountFontSize))
        {

            ClockFontSize = _settings.ClockFontSize;
            CountFontSize = _settings.CountFontSize;
        }
        else if (args.PropertyName is nameof(PluginSettings.ShowReminderPanel)
            or nameof(PluginSettings.ShowWeatherReminder)
            or nameof(PluginSettings.ShowTextReminder)
            or nameof(PluginSettings.ShowRainReminder))
        {
            NotifyReminderChanged();
        }
        else if (args.PropertyName is nameof(PluginSettings.ShowEarthquakeReminder))
        {

            UpdateEarthquakeAlert();
        }
        else if (args.PropertyName is nameof(PluginSettings.ShowAlertsReminder)
            or nameof(PluginSettings.ShowCameraReminder)
            or nameof(PluginSettings.CameraAlertFontSize)
            or nameof(PluginSettings.MonitoredCameras))
        {

            if (args.PropertyName is nameof(PluginSettings.ShowCameraReminder))
            {

                if (_settings.ShowCameraReminder && IsWindowVisible && !_paused)
                    _cameraService.StartMonitoring();
                else if (!_settings.ShowCameraReminder) _cameraService.StopMonitoring();
            }
            UpdateAlertItems();
        }
        else if (args.PropertyName is nameof(PluginSettings.ShowEmojiSubtitles))
        {

            OnPropertyChanged(nameof(RainSubtitle));
            OnPropertyChanged(nameof(HasRainSubtitle));
            UpdateWeatherSubtitle();
            UpdateDateSubtitle();
        }
        else if (args.PropertyName is nameof(PluginSettings.ShowBellTime))
        {

            UpdateCourseInfo(NowVirtual);
            RefreshCustomText(NowVirtual);
        }
        else if (args.PropertyName is nameof(PluginSettings.DateStyle)
                 or nameof(PluginSettings.ClassicalDateTemplate))
        {

            CurrentDate = BuildDateText(_clockProvider.GetNow());
        }
        else if (args.PropertyName is nameof(PluginSettings.ComponentLayouts))
        {
            RefreshCustomText(NowVirtual);
            RefreshWeekCourses(NowVirtual, force: true);
        }
    }

    public string CurrentTime
    {
        get => _currentTime;
        set
        {
            if (!SetProperty(ref _currentTime, value)) return;

            UpdateClockParts(value);
        }
    }

    private string _quoteText = "—";

    public string QuoteText
    {
        get => _quoteText;
        private set => SetProperty(ref _quoteText, value);
    }

    private void OnHitokotoFetched(object? sender, string text)
            => Dispatcher.UIThread.Post(() => QuoteText = text, DispatcherPriority.Background);

    public string CurrentDate
    {
        get => _currentDate;
        set => SetProperty(ref _currentDate, value);
    }

    public string CurrentCourseName
    {
        get => _currentCourseName;
        set => SetProperty(ref _currentCourseName, value);
    }

    public bool IsWindowVisible
    {
        get => _isWindowVisible;
        private set { _isWindowVisible = value; OnPropertyChanged(); }
    }

    public string BackgroundColor => _settings.BackgroundColor;
    public string FontColor => _settings.FontColor;
    public string NoiseTitleColor => _settings.NoiseTitleColor;
    public string RainColor => _settings.RainColor;

    public ClockBrushes Chrome { get; private set; } = ClockBrushes.From(ClockTheme.Dark);

    public FontFamily ClockFontFamily { get; private set; } = FontFamily.Parse(DefaultClockFont);

    public FontFeatureCollection ClockFontFeatures { get; } =
            new FontFeatureCollection { FontFeature.Parse("tnum") };

    private const string DefaultClockFont = "Microsoft YaHei UI, SimHei, sans-serif";

    public IBrush RainColorBrush => _rainColorBrush ??= new SolidColorBrush(Color.Parse(RainColor));

    private bool IsPrecipitationWeather => _weatherCode is { } code && CiWeatherReader.RainCodes.Contains(code);

    public IBrush WeatherBrush => IsPrecipitationWeather ? RainColorBrush : Chrome.TextPrimary;

    private void RefreshAppearanceBindings()
    {
        OnPropertyChanged(nameof(BackgroundColor));
        OnPropertyChanged(nameof(FontColor));
        OnPropertyChanged(nameof(NoiseTitleColor));
        OnPropertyChanged(nameof(RainColor));
        OnPropertyChanged(nameof(RainColorBrush));
        OnPropertyChanged(nameof(WeatherBrush));
        OnPropertyChanged(nameof(ClockFontSize));
        OnPropertyChanged(nameof(CountFontSize));
        OnPropertyChanged(nameof(WindowTitle));
        RefreshCustomText(NowVirtual);
    }

    private static bool CiIsDark => Application.Current?.ActualThemeVariant != ThemeVariant.Light;

    private void RefreshChrome()
    {
        Chrome = ClockBrushes.From(ClockThemeApplier.ResolvePalette(_settings, CiIsDark));

        _rainColorBrush = null;
        OnPropertyChanged(nameof(Chrome));
        OnPropertyChanged(nameof(NoiseLevelTrackBrush));
        OnPropertyChanged(nameof(RainColorBrush));
        OnPropertyChanged(nameof(WeatherBrush));
        RefreshSemanticColors();
    }

    private void RefreshSemanticColors()
    {
        ApplySlotTheme();

        var light = Chrome.IsLight;
        foreach (var a in AlertItems)
            a.Foreground = AlertBrush(a.Level, light);

        NotifyEarthquakeChanged();

        _noiseSig = "";
        UpdateNoisyDisplay();
        RefreshRecordingColor();

        OnPropertyChanged(nameof(CountNormalForeground));
        OnPropertyChanged(nameof(CountNoisyForeground));
    }

    private void ApplySlotTheme()
    {
        var light = Chrome.IsLight;
        var brushes = light ? SlotTextBrushesLight : SlotTextBrushesDark;
        var reached = light ? SlotReachedBrushesLight : SlotReachedBrushesDark;
        var fade = light ? SlotFadeLight : SlotFadeDark;
        for (var i = 0; i < _noiseLevelSlots.Count; i++)
            _noiseLevelSlots[i].SetStyle(brushes[i], reached[i], fade);
        OnPropertyChanged(nameof(NoiseLevelTextBrush));
    }

    private void ApplyThemePalette()
    {
        var colorsChanged = ClockThemeApplier.Apply(_settings, CiIsDark);
        RefreshChrome();
        if (colorsChanged) RefreshAppearanceBindings();
    }

    private void EnsureCiThemeSubscribed()
    {
        if (!_ciThemeHooked)
        {
            try
            {
                _ciThemeService ??= _serviceProvider.GetService<IThemeService>();
                if (_ciThemeService is not null)
                {
                    _ciThemeService.ThemeUpdated += OnCiThemeUpdated;
                    _ciThemeHooked = true;
                }
            }
            catch { }
        }

        if (!_ciResourcesHooked)
        {
            try
            {
                if (Application.Current is { } app)
                {
                    app.ResourcesChanged += OnCiResourcesChanged;
                    _ciResourcesHooked = true;
                }
            }
            catch { }
        }
    }

    private void OnCiThemeUpdated(object? sender, ThemeUpdatedEventArgs e)
    {

        CiThemeReader.Invalidate();
        Dispatcher.UIThread.Post(() =>
        {
            try { ApplyThemePalette(); }
            catch { }
        });
    }

    private void OnCiResourcesChanged(object? sender, ResourcesChangedEventArgs e)
    {
        CiThemeReader.Invalidate();
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                RefreshChrome();
                RefreshAppearanceBindings();
                OnPropertyChanged(nameof(NoiseLevelTextBrush));
                OnPropertyChanged(nameof(CountNormalForeground));
                OnPropertyChanged(nameof(CountNoisyForeground));
            }
            catch { }
        });
    }

    private async Task RefreshClockFontAsync()
    {
        var previous = _clockFontCts;
        previous?.Cancel();
        var cts = new CancellationTokenSource();
        _clockFontCts = cts;

        try
        {
            var font = await _ciSettingsProvider.ReadMainWindowFontAsync(cts.Token) ?? DefaultClockFont;
            if (cts.IsCancellationRequested || !ReferenceEquals(_clockFontCts, cts)) return;

            try { ClockFontFamily = FontFamily.Parse(font); }
            catch { ClockFontFamily = FontFamily.Parse(DefaultClockFont); }
            OnPropertyChanged(nameof(ClockFontFamily));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ViewModel] 读取 CI 字体失败：{ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_clockFontCts, cts)) _clockFontCts = null;
            cts.Dispose();
        }
    }

    private void RequestClockFontRefresh() => _ = RefreshClockFontAsync();

    private void CancelOutstandingReads()
    {
        _scheduleReadCts?.Cancel();
        _scheduleReadCts = null;

        _weatherReadCts?.Cancel();
        _weatherReadCts = null;
    }

    public int ClockFontSize
    {
        get => _clockFontSize;
        set { _clockFontSize = value; OnPropertyChanged(); }
    }

    private bool _showDecibelMeter = true;
    private int _clockFontSize = 180;
    private int _countFontSize = 24;

    public bool ShowDecibelMeter
    {
        get => _showDecibelMeter;
        set
        {
            if (_showDecibelMeter == value) return;
            _showDecibelMeter = value;
            OnPropertyChanged();

            NotifyRecordingPlacement();
        }
    }

    public string WindowTitle => _settings.WindowTitle;

    public double ClockPositionMin => _clockPositionMin;
    public double ClockPositionMax => _clockPositionMax;
    public double VolumePositionMin => _volumePositionMin;
    public double VolumePositionMax => _volumePositionMax;

    private double _clockPositionMin;
    private double _clockPositionMax = 100;
    private double _volumePositionMin;
    private double _volumePositionMax = 100;

    public void SetPositionLimits(double clockMin, double clockMax, double volumeMin, double volumeMax)
    {
        SetLimit(ref _clockPositionMin, clockMin, nameof(ClockPositionMin));
        SetLimit(ref _clockPositionMax, clockMax, nameof(ClockPositionMax));
        SetLimit(ref _volumePositionMin, volumeMin, nameof(VolumePositionMin));
        SetLimit(ref _volumePositionMax, volumeMax, nameof(VolumePositionMax));
    }

    public void ResetPositionLimits() => SetPositionLimits(0, 100, 0, 100);

    private void SetLimit(ref double field, double value, string propertyName)
    {
        if (Math.Abs(field - value) < 0.05) return;
        field = value;
        OnPropertyChanged(propertyName);
    }

    public void RefreshForPreview()
    {
        ShowDecibelMeter = _settings.ShowDecibelMeter;
        ClockFontSize = _settings.ClockFontSize;
        CountFontSize = _settings.CountFontSize;

        RefreshChrome();
        RefreshAppearanceBindings();
        RequestClockFontRefresh();

        RefreshComponents();
        var now = _clockProvider.GetNow();
        RefreshCustomText(now);
        RefreshWeekCourses(now, force: true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(DisposeCore);
            return;
        }

        DisposeCore();
    }

    private void DisposeCore()
    {

        _settings.PropertyChanged -= OnSettingsPropertyChanged;
        _settings.PropertyChanged -= OnSettingsPropertyChangedForClockTicker;
        _decibelService.PropertyChanged -= OnDecibelPropertyChanged;
        _decibelService.NoiseEventRaised -= OnNoiseEventRaised;
        HitokotoService.Fetched -= OnHitokotoFetched;
        PropertyChanged -= OnSelfPropertyChangedForClockTicker;

        if (_ciThemeHooked && _ciThemeService is not null)
            _ciThemeService.ThemeUpdated -= OnCiThemeUpdated;
        if (_ciResourcesHooked && Application.Current is { } app)
            app.ResourcesChanged -= OnCiResourcesChanged;

        CancelMinimizePause();
        _clockFontCts?.Cancel();
        CancelOutstandingReads();
        StopRuntime();
        StopMillisecondTicker();
        HitokotoService.Stop();

        if (_window is null) return;
        _window.Close();
        _window = null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
