using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClassIsland.Core.Helpers;
using LargeScreenClockRevived.Helpers;

namespace LargeScreenClockRevived.Models;

public class PluginSettings : INotifyPropertyChanged
{
    public const string DefaultHitokotoApiUrl = "https://v1.hitokoto.cn/?encode=json&charset=utf-8";
    public const double DefaultAnimationSpeed = 1.15;
    private double _quietThreshold = 0.005;
    private double _goodThreshold = 0.015;
    private double _normalThreshold = 0.04;
    private double _noisyThreshold = 0.08;
    private string _backgroundColor = "#000000";
    private string _fontColor = "#ffffff";
    private string _progressColor = "#4FC3F7";
    private string _noiseTitleColor = "#bbffffff";
    private string _rainColor = "#7FD4FF";
    private bool _showDecibelMeter = true;
    private bool _showBellTime = true;
    private bool _showNoisyCounter = true;
    private bool _skipFirst3Min = true;
    private int _skipFirstMinutes = 3;
    private double _noisySustainSeconds = 1.0;
    private double _fallWindowSeconds = 5.0;
    private double _sampleInterval = 0.2;
    private bool _enableNoiseDebugLog;
    private int _logRetentionDays = 3;
    private bool _logKeepByDuration = true;
    private int _logKeepMinutes = 10;
    private int _logKeepMinKb = 100;
    private int _clockFontSize = 180;
    private double _clockPos = 50;
    private double _volumePos = 80;

    private int _countFontSize = 20;

    private int _paletteVariant = ClockTheme.VariantDark;
    private bool _bgExpanded = true;
    private int _backgroundKind = (int)LargeScreenClockRevived.Models.BackgroundKind.CurrentScreen;
    private double _currentScreenZoom = 1.24;
    private double _currentScreenDim;
    private string _backgroundImageFile = "";
    private int _bgStretch;

    private double _backgroundDim;
    private double _wallpaperZoom = 1.15;
    private double _wallpaperBlurRadius = 24;
    private double _animationSpeed = DefaultAnimationSpeed;
    private string _windowTitle = "大屏时钟";
    private bool _showWeatherReminder = true;
    private bool _showAlertsReminder = true;
    private bool _showTextReminder = true;
    private bool _showRainReminder = true;
    private string _hitokotoApiUrl = DefaultHitokotoApiUrl;
    private string _hitokotoSeparator = " · ";
    private int _hitokotoOverflowMode;
    private int _hitokotoMaxLength = 48;
    private int _hitokotoRefreshMinutes = 10;
    private int _microphoneDeviceId = -1;
    private string _microphoneDeviceName = "";
    private bool _showTrayMenuEntry = true;
    private bool _pauseWhenMinimized = true;
    private int _pauseMinutes = 5;
    private bool _showCameraReminder = true;
    private double _cameraAlertFontSize = 16;
    private bool _showQuake = true;
    private bool _cameraListFilled;
    private ObservableCollection<string> _monitoredCameras = new();

#if DEBUG
    private bool _debugShowComponentOutlines;
    private bool _debugWindowedMode;
#endif

    public PluginSettings()
    {
        _monitoredCameras.CollectionChanged += OnStringCollectionChanged;
        _imageInstances.CollectionChanged += OnImageInstancesChanged;
        _textInstances.CollectionChanged += OnTextInstancesChanged;
        _baseLayer.PropertyChanged += OnBackdropLayerPropertyChanged;
    }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }

    private int _notificationSuspend;
    private bool _notificationPending;

    public IDisposable SuspendNotifications()
    {
        _notificationSuspend++;
        return new NotificationScope(this);
    }

    internal void NotifyReset()
    {
        if (_notificationSuspend > 0)
        {
            _notificationPending = true;
            return;
        }

        OnPropertyChanged(string.Empty);
    }

    private void EndNotificationScope()
    {
        if (_notificationSuspend > 0) _notificationSuspend--;
        if (_notificationSuspend != 0 || !_notificationPending) return;
        _notificationPending = false;
        OnPropertyChanged(string.Empty);
    }

    private sealed class NotificationScope : IDisposable
    {
        private PluginSettings? _owner;

        public NotificationScope(PluginSettings owner) => _owner = owner;

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.EndNotificationScope();
        }
    }

#if DEBUG
    public bool DebugShowComponentOutlines
    {
        get => _debugShowComponentOutlines;
        set { _debugShowComponentOutlines = value; OnPropertyChanged(); }
    }

    public bool DebugWindowedMode
    {
        get => _debugWindowedMode;
        set { _debugWindowedMode = value; OnPropertyChanged(); }
    }
#endif

    public double DecibelQuietThreshold
    {
        get => _quietThreshold;
        set { _quietThreshold = value; OnPropertyChanged(); }
    }

    public double DecibelGoodThreshold
    {
        get => _goodThreshold;
        set { _goodThreshold = value; OnPropertyChanged(); }
    }

    public double DecibelNormalThreshold
    {
        get => _normalThreshold;
        set { _normalThreshold = value; OnPropertyChanged(); }
    }

    public double DecibelNoisyThreshold
    {
        get => _noisyThreshold;
        set { _noisyThreshold = value; OnPropertyChanged(); }
    }

    public string BackgroundColor
    {
        get => _backgroundColor;
        set { _backgroundColor = value; OnPropertyChanged(); }
    }

    public string FontColor
    {
        get => _fontColor;
        set { _fontColor = value; OnPropertyChanged(); }
    }

    public int AppliedPaletteVariant
    {
        get => _paletteVariant;
        set { _paletteVariant = value; OnPropertyChanged(); }
    }

    public bool BackgroundSectionExpanded
    {
        get => _bgExpanded;
        set { _bgExpanded = value; OnPropertyChanged(); }
    }

    private bool _adjustingLayout;

    [JsonIgnore]
    public bool AdjustingLayout
    {
        get => _adjustingLayout;
        set
        {
            if (_adjustingLayout == value) return;
            _adjustingLayout = value;
            OnPropertyChanged();
        }
    }

    public string BackgroundImageFile
    {
        get => _backgroundImageFile;
        set { _backgroundImageFile = value ?? ""; OnPropertyChanged(); }
    }

    public int BackgroundImageStretch
    {
        get => _bgStretch;
        set { _bgStretch = Math.Clamp(value, 0, 2); OnPropertyChanged(); }
    }

    private ObservableCollection<ImageInstance> _imageInstances = new();

    public ObservableCollection<ImageInstance> ImageInstances
    {
        get => _imageInstances;
        set
        {
            if (_imageInstances is not null)
            {
                _imageInstances.CollectionChanged -= OnImageInstancesChanged;

                foreach (var instance in _imageInstances)
                    instance.PropertyChanged -= OnImageInstancePropertyChanged;
            }

            _imageInstances = value ?? new ObservableCollection<ImageInstance>();

            foreach (var instance in _imageInstances)
                instance.PropertyChanged += OnImageInstancePropertyChanged;

            _imageInstances.CollectionChanged += OnImageInstancesChanged;
            OnPropertyChanged();
        }
    }

    private void OnImageInstancesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
            foreach (ImageInstance instance in e.NewItems)
                instance.PropertyChanged += OnImageInstancePropertyChanged;
        if (e.OldItems is not null)
            foreach (ImageInstance instance in e.OldItems)
                instance.PropertyChanged -= OnImageInstancePropertyChanged;

        OnPropertyChanged(nameof(ImageInstances));
    }

    private void OnImageInstancePropertyChanged(object? sender, PropertyChangedEventArgs e)
        => OnPropertyChanged(nameof(ImageInstances));

    public ImageInstance AddImageInstance(string? file = null, int stretch = 0)
    {
        var instance = new ImageInstance { File = file ?? "", Stretch = stretch };

        var used = new HashSet<string>(ImageInstances.Select(i => i.Id), StringComparer.Ordinal);
        while (used.Contains(instance.Id)) instance.Id = Guid.NewGuid().ToString("N")[..8];

        if (ImageInstances.Any(i => string.Equals(i.Id, instance.Id, StringComparison.Ordinal)))
            instance.Id = Guid.NewGuid().ToString("N")[..8];
        ImageInstances.Add(instance);
        GetOrAddComponentLayout(instance.ComponentId);
        return instance;
    }

    public void RemoveImageInstance(ImageInstance? instance)
    {
        if (instance is null) return;
        ImageInstances.Remove(instance);
        ComponentLayouts.Remove(instance.ComponentId);
    }

    private ObservableCollection<TextInstance> _textInstances = new();

    public ObservableCollection<TextInstance> TextInstances
    {
        get => _textInstances;
        set
        {
            if (_textInstances is not null)
            {
                _textInstances.CollectionChanged -= OnTextInstancesChanged;

                foreach (var instance in _textInstances)
                    instance.PropertyChanged -= OnTextInstancePropertyChanged;
            }

            _textInstances = value ?? new ObservableCollection<TextInstance>();

            foreach (var instance in _textInstances)
                instance.PropertyChanged += OnTextInstancePropertyChanged;

            _textInstances.CollectionChanged += OnTextInstancesChanged;
            OnPropertyChanged();
        }
    }

    private void OnTextInstancesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
            foreach (TextInstance instance in e.NewItems)
                instance.PropertyChanged += OnTextInstancePropertyChanged;
        if (e.OldItems is not null)
            foreach (TextInstance instance in e.OldItems)
                instance.PropertyChanged -= OnTextInstancePropertyChanged;

        OnPropertyChanged(nameof(TextInstances));
    }

    private void OnTextInstancePropertyChanged(object? sender, PropertyChangedEventArgs e)
        => OnPropertyChanged(nameof(TextInstances));

    public TextInstance AddTextInstance()
    {
        var instance = new TextInstance();

        var used = new HashSet<string>(TextInstances.Select(i => i.Id), StringComparer.Ordinal);
        while (used.Contains(instance.Id)) instance.Id = Guid.NewGuid().ToString("N")[..8];

        GetOrAddComponentLayout(instance.ComponentId);
        TextInstances.Add(instance);
        return instance;
    }

    public void RemoveTextInstance(TextInstance? instance)
    {
        if (instance is null) return;
        TextInstances.Remove(instance);
        ComponentLayouts.Remove(instance.ComponentId);
    }

    private string _globalFontFamily = "";

    public string GlobalFontFamily
    {
        get => _globalFontFamily;
        set { _globalFontFamily = value ?? ""; OnPropertyChanged(); }
    }

    [JsonIgnore]
    public const double PreviewRenderScale = 0.2;

    public double BackgroundDim
    {
        get => _backgroundDim;
        set { _backgroundDim = Math.Clamp(value, -100, 100); OnPropertyChanged(); }
    }

    private BackdropLayerSettings _baseLayer = new();

    public BackdropLayerSettings BaseLayer
    {
        get => _baseLayer;
        set
        {
            if (ReferenceEquals(_baseLayer, value)) return;
            _baseLayer.PropertyChanged -= OnBackdropLayerPropertyChanged;
            _baseLayer = value ?? new BackdropLayerSettings();
            _baseLayer.PropertyChanged += OnBackdropLayerPropertyChanged;
            OnPropertyChanged();
        }
    }

    private void OnBackdropLayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ReferenceEquals(sender, _baseLayer)) OnPropertyChanged(nameof(BaseLayer));
    }

    public int BackgroundKind
    {
        get => _backgroundKind;
        set
        {

            _backgroundKind = value >= 4
                ? (int)LargeScreenClockRevived.Models.BackgroundKind.Wallpaper
                : Math.Clamp(value, 0, 3);
            OnPropertyChanged();
        }
    }

    public double CurrentScreenZoom
    {
        get => _currentScreenZoom;
        set { _currentScreenZoom = Math.Clamp(value, 1.0, 1.8); OnPropertyChanged(); }
    }

    public double CurrentScreenDim
    {
        get => _currentScreenDim;
        set { _currentScreenDim = Math.Clamp(value, -100, 100); OnPropertyChanged(); }
    }

    public double WallpaperZoom
    {
        get => _wallpaperZoom;
        set { _wallpaperZoom = Math.Clamp(value, 1.0, 1.8); OnPropertyChanged(); }
    }

    public double WallpaperBlurRadius
    {
        get => _wallpaperBlurRadius;
        set { _wallpaperBlurRadius = Math.Clamp(value, 0, 64); OnPropertyChanged(); }
    }

    public double AnimationSpeed
    {
        get => _animationSpeed;
        set { _animationSpeed = Math.Clamp(value, 0.5, 2.0); OnPropertyChanged(); }
    }

    public string ProgressColor
    {
        get => _progressColor;
        set { _progressColor = value; OnPropertyChanged(); }
    }

    public string NoiseTitleColor
    {
        get => _noiseTitleColor;
        set { _noiseTitleColor = value; OnPropertyChanged(); }
    }

    public string RainColor
    {
        get => _rainColor;
        set { _rainColor = value; OnPropertyChanged(); }
    }

    private ThemeColorSet _lightColors = ThemeColorSet.FromPalette(ClockTheme.Light);
    private ThemeColorSet _darkColors = ThemeColorSet.FromPalette(ClockTheme.Dark);

    public ThemeColorSet LightColors
    {
        get => _lightColors;
        set { _lightColors = value ?? ThemeColorSet.FromPalette(ClockTheme.Light); OnPropertyChanged(); }
    }

    public ThemeColorSet DarkColors
    {
        get => _darkColors;
        set { _darkColors = value ?? ThemeColorSet.FromPalette(ClockTheme.Dark); OnPropertyChanged(); }
    }

    public bool ShowDecibelMeter
    {
        get => _showDecibelMeter;
        set { _showDecibelMeter = value; OnPropertyChanged(); }
    }

    public string HitokotoSeparator
    {
        get => _hitokotoSeparator;
        set { _hitokotoSeparator = value ?? ""; OnPropertyChanged(); }
    }

    public int HitokotoOverflowMode
    {
        get => _hitokotoOverflowMode;
        set { _hitokotoOverflowMode = Math.Clamp(value, 0, 1); OnPropertyChanged(); }
    }

    public int HitokotoMaxLength
    {
        get => _hitokotoMaxLength;
        set { _hitokotoMaxLength = Math.Clamp(value, 10, 120); OnPropertyChanged(); }
    }

    /// <summary>一言自动刷新间隔（分钟），范围 1~1440；重新进入大屏时优先使用缓存，不立即刷新。</summary>
    public int HitokotoRefreshMinutes
    {
        get => _hitokotoRefreshMinutes;
        set { _hitokotoRefreshMinutes = Math.Clamp(value, 1, 1440); OnPropertyChanged(); }
    }

    public int MicrophoneDeviceId
    {
        get => _microphoneDeviceId;
        set { _microphoneDeviceId = value; OnPropertyChanged(); }
    }

    public string MicrophoneDeviceName
    {
        get => _microphoneDeviceName;
        set { _microphoneDeviceName = value ?? ""; OnPropertyChanged(); }
    }

    public bool ShowBellTime
    {
        get => _showBellTime;
        set { _showBellTime = value; OnPropertyChanged(); }
    }

    public bool ShowNoisyCounter
    {
        get => _showNoisyCounter;
        set { _showNoisyCounter = value; OnPropertyChanged(); }
    }

    public bool SkipFirst3Min
    {
        get => _skipFirst3Min;
        set { _skipFirst3Min = value; OnPropertyChanged(); }
    }

    public int SkipFirstMinutes
    {
        get => _skipFirstMinutes;
        set { _skipFirstMinutes = Math.Clamp(value, 0, 10); OnPropertyChanged(); }
    }

    public double NoisySustainSeconds
    {
        get => _noisySustainSeconds;
        set { _noisySustainSeconds = Math.Clamp(value, 0.5, 5.0); OnPropertyChanged(); }
    }

    public double FallWindowSeconds
    {
        get => _fallWindowSeconds;
        set { _fallWindowSeconds = Math.Clamp(value, 0, 15); OnPropertyChanged(); }
    }

    public double SamplingIntervalSeconds
    {
        get => _sampleInterval;
        set { _sampleInterval = Math.Clamp(value, 0.1, 1.0); OnPropertyChanged(); }
    }

    public bool EnableNoiseDebugLog
    {
        get => _enableNoiseDebugLog;
        set { _enableNoiseDebugLog = value; OnPropertyChanged(); }
    }

    public int LogRetentionDays
    {
        get => _logRetentionDays;
        set { _logRetentionDays = Math.Clamp(value, 1, 5); OnPropertyChanged(); }
    }

    public bool LogKeepByDuration
    {
        get => _logKeepByDuration;
        set { _logKeepByDuration = value; OnPropertyChanged(); }
    }

    public int LogKeepMinutes
    {
        get => _logKeepMinutes;
        set { _logKeepMinutes = Math.Clamp(value, 1, 120); OnPropertyChanged(); }
    }

    public int LogKeepMinKb
    {
        get => _logKeepMinKb;
        set { _logKeepMinKb = Math.Clamp(value, 10, 3072); OnPropertyChanged(); }
    }

    public int ClockFontSize
    {
        get => _clockFontSize;
        set { _clockFontSize = value; OnPropertyChanged(); }
    }

    public int CountFontSize
    {
        get => _countFontSize;
        set { _countFontSize = value; OnPropertyChanged(); }
    }

    private bool _showClockColon = false;

    public bool ShowClockColon
    {
        get => _showClockColon;
        set { _showClockColon = value; OnPropertyChanged(); }
    }

    private int _dateStyle;

    public int DateStyle
    {
        get => _dateStyle;
        set { _dateStyle = Math.Clamp(value, 0, 2); OnPropertyChanged(); }
    }

    private string _classicTpl = LunarDateText.DefaultTemplate;

    public string ClassicalDateTemplate
    {
        get => _classicTpl;
        set { _classicTpl = value ?? ""; OnPropertyChanged(); }
    }

    public double ClockPositionPercent
    {
        get => _clockPos;
        set { _clockPos = Math.Clamp(value, 0, 100); OnPropertyChanged(); }
    }

    public double VolumePositionPercent
    {
        get => _volumePos;
        set { _volumePos = Math.Clamp(value, 0, 100); OnPropertyChanged(); }
    }

    private double _volumeWidth = 28;

    public double VolumeBarWidthPercent
    {
        get => _volumeWidth;
        set { _volumeWidth = Math.Clamp(value, 10, 100); OnPropertyChanged(); }
    }

    public string WindowTitle
    {
        get => _windowTitle;
        set { _windowTitle = value; OnPropertyChanged(); }
    }

    public bool ShowWeatherReminder
    {
        get => _showWeatherReminder;
        set { _showWeatherReminder = value; OnPropertyChanged(); }
    }

    public bool ShowAlertsReminder
    {
        get => _showAlertsReminder;
        set { _showAlertsReminder = value; OnPropertyChanged(); }
    }

    public bool ShowTextReminder
    {
        get => _showTextReminder;
        set { _showTextReminder = value; OnPropertyChanged(); }
    }

    public bool ShowRainReminder
    {
        get => _showRainReminder;
        set { _showRainReminder = value; OnPropertyChanged(); }
    }

    public string HitokotoApiUrl
    {
        get => _hitokotoApiUrl;
        set { _hitokotoApiUrl = value ?? ""; OnPropertyChanged(); }
    }

    public bool ShowTrayMenuEntry
    {
        get => _showTrayMenuEntry;
        set { _showTrayMenuEntry = value; OnPropertyChanged(); }
    }

    public bool PauseWhenMinimized
    {
        get => _pauseWhenMinimized;
        set { _pauseWhenMinimized = value; OnPropertyChanged(); }
    }

    public int MinimizePauseMinutes
    {
        get => _pauseMinutes;
        set { _pauseMinutes = Math.Clamp(value, 1, 30); OnPropertyChanged(); }
    }

    public bool ShowCameraReminder
    {
        get => _showCameraReminder;
        set { _showCameraReminder = value; OnPropertyChanged(); }
    }

    public double CameraAlertFontSize
    {
        get => _cameraAlertFontSize;
        set
        {
            _cameraAlertFontSize = Math.Clamp(value, MinCameraAlertFontSize, MaxCameraAlertFontSize);
            OnPropertyChanged();
        }
    }

    public const double MinCameraAlertFontSize = AlertInfo.DefaultFontSize;

    public const double MaxCameraAlertFontSize = 19;

    public bool ShowEarthquakeReminder
    {
        get => _showQuake;
        set { _showQuake = value; OnPropertyChanged(); }
    }

    public ObservableCollection<string> MonitoredCameras
    {
        get => _monitoredCameras;
        set => SetStringCollection(ref _monitoredCameras, value, nameof(MonitoredCameras));
    }

    public bool CameraListFilled
    {
        get => _cameraListFilled;
        set { _cameraListFilled = value; OnPropertyChanged(); }
    }

    private Dictionary<string, ComponentLayout> _componentLayouts = new();

    public Dictionary<string, ComponentLayout> ComponentLayouts
    {
        get => _componentLayouts;
        set
        {

            foreach (var layout in _componentLayouts.Values) UnsubscribeComponentLayout(layout);

            _componentLayouts = value ?? new Dictionary<string, ComponentLayout>();
            foreach (var layout in _componentLayouts.Values) SubscribeComponentLayout(layout);
            OnPropertyChanged();
        }
    }

    public ComponentLayout GetComponentLayout(string id)
    {
        if (_componentLayouts.TryGetValue(id, out var layout) && layout is not null)
            return layout;

        return Services.SettingsLayoutNormalizer.CreateDefaultLayout(id);
    }

    public ComponentLayout GetOrAddComponentLayout(string id)
    {
        if (_componentLayouts.TryGetValue(id, out var layout) && layout is not null)
            return layout;

        layout = Services.SettingsLayoutNormalizer.CreateDefaultLayout(id);
        _componentLayouts[id] = layout;
        SubscribeComponentLayout(layout);
        OnPropertyChanged(nameof(ComponentLayouts));
        return layout;
    }

    private ObservableCollection<SettingsPreset> _presets = new();

    public ObservableCollection<SettingsPreset> Presets
    {
        get => _presets;
        set
        {
            _presets = value ?? new ObservableCollection<SettingsPreset>();
            OnPropertyChanged();
        }
    }

    public static readonly string[] ClockComponentIds =
        {
        "clockHour", "clockMinute", "clockSecond", "clockMs",
    };

    private void SubscribeComponentLayout(ComponentLayout? layout)
    {
        if (layout is null) return;
        layout.PropertyChanged -= OnComponentLayoutPropertyChanged;
        layout.PropertyChanged += OnComponentLayoutPropertyChanged;
    }

    private void UnsubscribeComponentLayout(ComponentLayout? layout)
    {
        if (layout is null) return;
        layout.PropertyChanged -= OnComponentLayoutPropertyChanged;
    }

    private void OnComponentLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
            => OnPropertyChanged(nameof(ComponentLayouts));

    private void SetStringCollection(ref ObservableCollection<string> field,
            ObservableCollection<string>? value, string propertyName)
    {
        var next = value ?? new ObservableCollection<string>();
        if (ReferenceEquals(field, next)) return;

        field.CollectionChanged -= OnStringCollectionChanged;
        field = next;
        field.CollectionChanged += OnStringCollectionChanged;
        OnPropertyChanged(propertyName);
    }

    private void OnStringCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (ReferenceEquals(sender, _monitoredCameras)) OnPropertyChanged(nameof(MonitoredCameras));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        if (_notificationSuspend > 0)
        {
            _notificationPending = true;
            return;
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

}
