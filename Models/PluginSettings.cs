using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using ClassIsland.Core.Helpers;
using LargeScreenClockRevived.Helpers;

namespace LargeScreenClockRevived.Models;

public class PluginSettings : INotifyPropertyChanged
{
    public const string DefaultHitokotoApiUrl = "https://v1.hitokoto.cn/?encode=json&charset=utf-8";
    private ObservableCollection<string> _targetCourseNames = new() { "晚自习" };
    private double _quietThreshold = 0.005;
    private double _goodThreshold = 0.015;
    private double _normalThreshold = 0.04;
    private double _noisyThreshold = 0.08;
    private string _backgroundColor = "#000000";
    private string _fontColor = "#ffffff";
    private string _progressColor = "#4FC3F7";
    private string _courseInfoColor = "#88ccff";
    private string _noiseTitleColor = "#bbffffff";
    private string _rainColor = "#7FD4FF";
    private bool _showDecibelMeter = true;
    private bool _showCourseInfo = true;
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

    private int _courseInfoFontSize = 20;
    private int _countFontSize = 20;
    private int _themeMode;

    private int _paletteVariant = ClockTheme.VariantDark;
    private bool _backgroundEnabled = false;
    private bool _bgExpanded = true;
    private int _backgroundKind = (int)LargeScreenClockRevived.Models.BackgroundKind.CurrentScreen;
    private double _currentScreenZoom = 1.24;
    private double _currentScreenDim = -30;
    private int _backgroundThemeMode;
    private string _backgroundImageFile = "";
    private int _bgStretch;

    private double _backgroundDim = -30;
    private double _wallpaperZoom = 1.15;
    private double _wallpaperBlurRadius = 24;
    private double _animationSpeed = 1.0;
    private string _windowTitle = "大屏时钟";
    private bool _showReminderPanel = true;
    private bool _showWeatherReminder = true;
    private bool _showAlertsReminder = true;
    private bool _showTextReminder = true;
    private bool _showRainReminder = true;
    private bool _showEmojiSubtitles = true;
    private string _hitokotoApiUrl = DefaultHitokotoApiUrl;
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

    private ObservableCollection<string> _targetCourseIds = new();

    public PluginSettings()
    {
        _targetCourseNames.CollectionChanged += OnStringCollectionChanged;
        _targetCourseIds.CollectionChanged += OnStringCollectionChanged;
        _monitoredCameras.CollectionChanged += OnStringCollectionChanged;
        _imageInstances.CollectionChanged += OnImageInstancesChanged;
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

    public ObservableCollection<string> TargetCourseNames
    {
        get => _targetCourseNames;
        set => SetStringCollection(ref _targetCourseNames, value, nameof(TargetCourseNames));
    }

    public ObservableCollection<string> TargetCourseIds
    {
        get => _targetCourseIds;
        set => SetStringCollection(ref _targetCourseIds, value, nameof(TargetCourseIds));
    }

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

    public int ThemeMode
    {
        get => _themeMode;
        set { _themeMode = value; OnPropertyChanged(); }
    }

    public int AppliedPaletteVariant
    {
        get => _paletteVariant;
        set { _paletteVariant = value; OnPropertyChanged(); }
    }

    public bool BackgroundEnabled
    {
        get => _backgroundEnabled;
        set { _backgroundEnabled = value; OnPropertyChanged(); }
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

    public int BackgroundThemeMode
    {
        get => _backgroundThemeMode;
        set { _backgroundThemeMode = Math.Clamp(value, 0, 2); OnPropertyChanged(); }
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

    public string CustomImageFile
    {
        get => _customImageFile;
        set { _customImageFile = value ?? ""; OnPropertyChanged(); }
    }

    public int CustomImageStretch
    {
        get => _customImageStretch;
        set { _customImageStretch = Math.Clamp(value, 0, 2); OnPropertyChanged(); }
    }

    private string _customImageFile = "";
    private int _customImageStretch;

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

    public int StickerMigrationVersion
    {
        get => _stickerVer;
        set { _stickerVer = value; OnPropertyChanged(); }
    }

    private int _stickerVer = 1;

    public void EnsureImageInstances()
    {
        if (ImageInstances is null) ImageInstances = new ObservableCollection<ImageInstance>();

        if (StickerMigrationVersion < 1)
        {
            if (ImageInstances.Count == 0 && !string.IsNullOrWhiteSpace(CustomImageFile))
            {
                var migrated = new ImageInstance
                {
                    File = CustomImageFile,
                    Stretch = CustomImageStretch,
                };
                ImageInstances.Add(migrated);

                CustomImageFile = "";
                CustomImageStretch = 0;
            }

            StickerMigrationVersion = 1;
        }

        foreach (var instance in ImageInstances)
            GetComponentLayout(instance.ComponentId);
    }

    public ImageInstance AddImageInstance(string? file = null, int stretch = 0)
    {
        var instance = new ImageInstance { File = file ?? "", Stretch = stretch };

        var used = new HashSet<string>(ImageInstances.Select(i => i.Id), StringComparer.Ordinal);
        while (used.Contains(instance.Id)) instance.Id = Guid.NewGuid().ToString("N")[..8];

        ImageInstances.Add(instance);
        GetComponentLayout(instance.ComponentId);
        return instance;
    }

    public void RemoveImageInstance(ImageInstance? instance)
    {
        if (instance is null) return;
        ImageInstances.Remove(instance);
        ComponentLayouts.Remove(instance.ComponentId);
    }

    private bool _followAccent = true;

    public bool FollowClassIslandAccent
    {
        get => _followAccent;
        set { _followAccent = value; OnPropertyChanged(); }
    }

    private string _themeAccentColor = "#005A9E";

    private string _globalFontFamily = "";

    public string ThemeAccentColor
    {
        get => _themeAccentColor;
        set { _themeAccentColor = value ?? ""; OnPropertyChanged(); }
    }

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

    private BackdropLayerSettings _baseLayer = new() { Brightness = -46.83544303797469, DepthZoom = 132.40506329113924 };
    private BackdropLayerSettings _filterLayer = new() { Enabled = false };
    private BackdropLayerSettings _animeLayer = new() { Enabled = false };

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

    public BackdropLayerSettings FilterLayer
    {
        get => _filterLayer;
        set
        {
            if (ReferenceEquals(_filterLayer, value)) return;
            _filterLayer.PropertyChanged -= OnBackdropLayerPropertyChanged;
            _filterLayer = value ?? new BackdropLayerSettings();
            _filterLayer.PropertyChanged += OnBackdropLayerPropertyChanged;
            OnPropertyChanged();
        }
    }

    public BackdropLayerSettings AnimeLayer
    {
        get => _animeLayer;
        set
        {
            if (ReferenceEquals(_animeLayer, value)) return;
            _animeLayer.PropertyChanged -= OnBackdropLayerPropertyChanged;
            _animeLayer = value ?? new BackdropLayerSettings();
            _animeLayer.PropertyChanged += OnBackdropLayerPropertyChanged;
            OnPropertyChanged();
        }
    }

    private int _layerMigrateVer = 1;

    public int BackdropLayerMigrationVersion
    {
        get => _layerMigrateVer;
        set { _layerMigrateVer = value; OnPropertyChanged(); }
    }

    private void OnBackdropLayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {

        if (ReferenceEquals(sender, _baseLayer)) OnPropertyChanged(nameof(BaseLayer));
        else if (ReferenceEquals(sender, _filterLayer)) OnPropertyChanged(nameof(FilterLayer));
        else if (ReferenceEquals(sender, _animeLayer)) OnPropertyChanged(nameof(AnimeLayer));
    }

    public void EnsureBackdropLayers()
    {
        if (_baseLayer is null) _baseLayer = new BackdropLayerSettings();
        if (_filterLayer is null) _filterLayer = new BackdropLayerSettings { Enabled = false };
        if (_animeLayer is null) _animeLayer = new BackdropLayerSettings { Enabled = false };

        if (BackdropLayerMigrationVersion < 1)
        {
            _baseLayer.SourceKind = Math.Clamp(BackgroundKind, 0, 4);
            _baseLayer.Color = BackgroundColor;
            _baseLayer.ImageFile = BackgroundImageFile;
            _baseLayer.Brightness = BackgroundDim;
            _baseLayer.BlurRadius = WallpaperBlurRadius;
            _baseLayer.DepthZoom = CurrentScreenZoom * 100;
            _baseLayer.Opacity = 100;
            _baseLayer.Scale = 100;
            BackdropLayerMigrationVersion = 1;
        }

        _baseLayer.PropertyChanged -= OnBackdropLayerPropertyChanged;
        _baseLayer.PropertyChanged += OnBackdropLayerPropertyChanged;
        _filterLayer.PropertyChanged -= OnBackdropLayerPropertyChanged;
        _filterLayer.PropertyChanged += OnBackdropLayerPropertyChanged;
        _animeLayer.PropertyChanged -= OnBackdropLayerPropertyChanged;
        _animeLayer.PropertyChanged += OnBackdropLayerPropertyChanged;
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
        set { _wallpaperZoom = Math.Clamp(value, 1.0, 1.6); OnPropertyChanged(); }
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

    public string CourseInfoColor
    {
        get => _courseInfoColor;
        set { _courseInfoColor = value; OnPropertyChanged(); }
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

    public bool ShowCourseInfo
    {
        get => _showCourseInfo;
        set { _showCourseInfo = value; OnPropertyChanged(); }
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

    public int CourseInfoFontSize
    {
        get => _courseInfoFontSize;
        set { _courseInfoFontSize = value; OnPropertyChanged(); }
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

    public bool ShowReminderPanel
    {
        get => _showReminderPanel;
        set { _showReminderPanel = value; OnPropertyChanged(); }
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

    public bool ShowEmojiSubtitles
    {
        get => _showEmojiSubtitles;
        set { _showEmojiSubtitles = value; OnPropertyChanged(); }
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

        var descriptor = ComponentCatalog.Find(id);
        layout = new ComponentLayout { Enabled = descriptor?.DefaultEnabled ?? true };
        ApplyFactoryLayoutDefaults(layout, id);
        _componentLayouts[id] = layout;
        SubscribeComponentLayout(layout);
        return layout;
    }

    private static void ApplyFactoryLayoutDefaults(ComponentLayout layout, string id)
    {
        switch (id)
        {
            case "date":
                layout.OffsetX = 0;
                layout.OffsetY = 65;
                break;
            case "volume":
                layout.Scale = 0.71;
                break;
            case "quote":
                layout.OffsetX = 1;
                layout.OffsetY = -10;
                break;
            case "customText":
                layout.TextContent = "自定义文本\n{date} {time}";
                layout.FontSize = 32;
                layout.FontWeight = 600;
                layout.FontColor = "#ffffff";
                layout.TextAlignment = 1;
                break;
        }
    }

    public void EnsureComponentLayouts()
    {
        foreach (var descriptor in ComponentCatalog.All)
            GetComponentLayout(descriptor.Id);

        EnsureImageInstances();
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

    public void ApplyPreset(SettingsPreset? preset)
    {
        var snapshot = Services.PresetStore.Restore(preset?.Json);
        if (snapshot is null) return;

        foreach (var property in typeof(PluginSettings).GetProperties(
                     System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!property.CanRead || !property.CanWrite) continue;
            if (property.GetIndexParameters().Length > 0) continue;

            switch (property.Name)
            {
                case nameof(Presets):
                case nameof(AdjustingLayout):
                case nameof(AppliedPaletteVariant):
                case nameof(ComponentVisibilityMigrationVersion):
                case nameof(BackgroundDimMigrationVersion):
                case nameof(StickerMigrationVersion):
                case nameof(ComponentDefaultsMigrationVersion):
                case nameof(ClockSplitMigrationVersion):
                case nameof(StickerFontMigrationVersion):
                case nameof(BackdropLayerMigrationVersion):
                    continue;
            }

            try { property.SetValue(this, property.GetValue(snapshot)); }
            catch { }
        }

        EnsureComponentLayouts();
        EnsureBackdropLayers();
    }

    public void ResetAllToDefaults()
    {
        var defaults = new PluginSettings();

        foreach (var property in typeof(PluginSettings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!property.CanRead || !property.CanWrite) continue;
            if (property.GetIndexParameters().Length > 0) continue;

            switch (property.Name)
            {
                case nameof(ComponentLayouts):
                case nameof(AdjustingLayout):
                case nameof(AppliedPaletteVariant):

                case nameof(ComponentVisibilityMigrationVersion):

                case nameof(BackgroundDimMigrationVersion):

                case nameof(StickerMigrationVersion):

                case nameof(ComponentDefaultsMigrationVersion):

                case nameof(ClockSplitMigrationVersion):
                case nameof(StickerFontMigrationVersion):

                case nameof(BackdropLayerMigrationVersion):

                case nameof(Presets):
                    continue;
            }

            try
            {
                property.SetValue(this, property.GetValue(defaults));
            }
            catch
            {

            }
        }

        defaults.EnsureComponentLayouts();
        ComponentLayouts = defaults.ComponentLayouts;
    }

    public int ComponentVisibilityMigrationVersion
    {
        get => _compVisibleVer;
        set { _compVisibleVer = value; OnPropertyChanged(); }
    }

    private int _compVisibleVer = 1;

    public int BackgroundDimMigrationVersion
    {
        get => _dimMigrateVer;
        set { _dimMigrateVer = value; OnPropertyChanged(); }
    }

    private int _dimMigrateVer = 1;

    public int ComponentDefaultsMigrationVersion
    {
        get => _compDefaultVer;
        set { _compDefaultVer = value; OnPropertyChanged(); }
    }

    private int _compDefaultVer = 1;

    private static readonly string[] OverlappingComponentIds =
        {
        "weather", "date", "rainMerge", "textMerge", "reminderPanel",
    };

    public void MigrateOverlappingComponentDefaults()
    {
        if (ComponentDefaultsMigrationVersion < 1)
        {
            foreach (var id in OverlappingComponentIds)
                GetComponentLayout(id).Enabled = false;

            ComponentLayouts.Remove(ComponentIds.LegacyImage);
            ComponentDefaultsMigrationVersion = 1;
        }

        static bool Near(double value, double expected) => Math.Abs(value - expected) < 0.0001;

        if (ComponentDefaultsMigrationVersion < 2)
        {
            var hour = GetComponentLayout("clockHour");
            if (Near(hour.Scale, 1) && Near(hour.OffsetX, 13) && Near(hour.OffsetY, -5))
            {
                hour.OffsetX = 0;
                hour.OffsetY = 0;
            }

            var minute = GetComponentLayout("clockMinute");
            if (Near(minute.Scale, 1) && Near(minute.OffsetX, 0) && Near(minute.OffsetY, 15))
                minute.OffsetY = 0;

            var second = GetComponentLayout("clockSecond");
            if (Near(second.Scale, 0.2) && Near(second.OffsetX, -13) && Near(second.OffsetY, 30))
            {
                second.Scale = 1;
                second.OffsetX = 0;
                second.OffsetY = 0;
            }

            ComponentDefaultsMigrationVersion = 2;
        }

        if (ComponentDefaultsMigrationVersion >= 3) return;

        if (Near(ClockPositionPercent, 30)) ClockPositionPercent = 50;
        var date = GetComponentLayout("date");
        if (Near(date.OffsetX, -41)) date.OffsetX = 0;
        ComponentDefaultsMigrationVersion = 3;
    }

    public void MigrateBackgroundDimDefault()
    {
        if (BackgroundDimMigrationVersion >= 1) return;
        if (Math.Abs(BackgroundDim) < 0.01) BackgroundDim = -30;
        BackgroundDimMigrationVersion = 1;
    }

    public void MigrateLegacyComponentVisibility()
    {
        if (ComponentVisibilityMigrationVersion >= 1) return;

        void Move(string componentId, bool visible) => GetComponentLayout(componentId).Enabled = visible;

        Move("volume", ShowDecibelMeter);
        Move("course", ShowCourseInfo);
        Move("counter", ShowNoisyCounter);
        Move("reminderPanel", ShowReminderPanel);
        Move("weather", ShowWeatherReminder);
        Move("alertDetail", ShowAlertsReminder);
        Move("textMerge", ShowTextReminder);
        Move("rainMerge", ShowRainReminder);
        Move("earthquake", ShowEarthquakeReminder);

        ShowDecibelMeter = true;
        ShowCourseInfo = true;
        ShowNoisyCounter = true;
        ShowReminderPanel = true;
        ShowWeatherReminder = true;
        ShowAlertsReminder = true;
        ShowTextReminder = true;
        ShowRainReminder = true;
        ShowEarthquakeReminder = true;

        ComponentVisibilityMigrationVersion = 1;
    }

    public int ClockSplitMigrationVersion
    {
        get => _clockMigrateVer;
        set { _clockMigrateVer = value; OnPropertyChanged(); }
    }

    private int _clockMigrateVer = 1;

    public static readonly string[] ClockComponentIds =
        {
        "clockHour", "clockMinute", "clockSecond", "clockMs",
    };

    public const string LegacyClockComponentId = "clock";

    public void MigrateClockSplit()
    {
        if (ClockSplitMigrationVersion >= 1) return;
        ClockSplitMigrationVersion = 1;

        if (!ComponentLayouts.TryGetValue(LegacyClockComponentId, out var legacy) || legacy is null)
            return;

        foreach (var id in ClockComponentIds)
        {

            if (ComponentLayouts.ContainsKey(id)) continue;

            var layout = new ComponentLayout();
            CopyLayout(legacy, layout);

            if (id == "clockMs") layout.Enabled = false;
            ComponentLayouts[id] = layout;
            SubscribeComponentLayout(layout);
        }

        ComponentLayouts.Remove(LegacyClockComponentId);
        OnPropertyChanged(nameof(ComponentLayouts));
    }

    public int StickerFontMigrationVersion
    {
        get => _stickerFontVer;
        set { _stickerFontVer = value; OnPropertyChanged(); }
    }

    private int _stickerFontVer = 1;

    public void MigrateStickerFontDefaults()
    {
        if (StickerFontMigrationVersion >= 1) return;
        StickerFontMigrationVersion = 1;

        foreach (var (id, layout) in ComponentLayouts)
        {
            if (layout is null) continue;
            if (!id.StartsWith("image:", StringComparison.Ordinal)) continue;

            layout.FontFamily = "";
            layout.FontSize = 0;
            layout.FontWeight = 0;
            layout.TextMaterial = 0;
        }
    }

    private static void CopyLayout(ComponentLayout from, ComponentLayout to)
    {
        foreach (var property in typeof(ComponentLayout).GetProperties(
                     System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!property.CanRead || !property.CanWrite) continue;
            if (property.GetIndexParameters().Length > 0) continue;
            try { property.SetValue(to, property.GetValue(from)); } catch { }
        }
    }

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
        if (ReferenceEquals(sender, _targetCourseNames)) OnPropertyChanged(nameof(TargetCourseNames));
        else if (ReferenceEquals(sender, _targetCourseIds)) OnPropertyChanged(nameof(TargetCourseIds));
        else if (ReferenceEquals(sender, _monitoredCameras)) OnPropertyChanged(nameof(MonitoredCameras));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public bool IsTargetCourse(string? courseName, string? subjectId = null)
    {
        if (!string.IsNullOrWhiteSpace(subjectId) && TargetCourseIds.Count > 0)
            return TargetCourseIds.Contains(subjectId);
        return CourseMatch.IsMatch(courseName, TargetCourseNames);
    }
}
