using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.ViewModels;

namespace LargeScreenClockRevived.Settings;

public sealed partial class SettingsPageViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly PluginSettings _settings;
    private readonly SettingsService _settingsService;
    private readonly PresetService _presetService;
    private readonly IFileDialogService _fileDialogs;
    private readonly ClockViewModelFactory _viewModelFactory;
    private readonly ClockSessionController _clockSessionController;
    private readonly CameraActivityService _cameraService;
    private readonly EarthquakeReader _earthquakeReader;
    private readonly DecibelMeterService _decibelService;
    private readonly BackgroundCoordinator _backgroundCoordinator;
    private readonly string _configFolder;
    private bool _active;
    private bool _disposed;
    private bool _dataLoaded;
    private bool _darkTheme = true;

    public SettingsPageViewModel(
        PluginSettings settings,
        SettingsService settingsService,
        PresetService presetService,
        IFileDialogService fileDialogs,
        ClockViewModelFactory viewModelFactory,
        ClockSessionController clockSessionController,
        CameraActivityService cameraService,
        EarthquakeReader earthquakeReader,
        DecibelMeterService decibelService,
        string configFolder,
        BackgroundCoordinator backgroundCoordinator)
    {
        _settings = settings;
        _settingsService = settingsService;
        _presetService = presetService;
        _fileDialogs = fileDialogs;
        _viewModelFactory = viewModelFactory;
        _clockSessionController = clockSessionController;
        _cameraService = cameraService;
        _earthquakeReader = earthquakeReader;
        _decibelService = decibelService;
        _backgroundCoordinator = backgroundCoordinator;
        _configFolder = configFolder;

        Preview = new ClockPreviewViewModel(settings, viewModelFactory);
        Preview.PropertyChanged += OnPreviewPropertyChanged;
        InitializeComponentItems();
        InitializeCommands();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public PluginSettings Settings => _settings;

    public SettingsService SettingsService => _settingsService;

    public PresetService PresetService => _presetService;

    public BackgroundCoordinator BackgroundCoordinator => _backgroundCoordinator;

    public ClockPreviewViewModel Preview { get; }

    public FullScreenClockViewModel? PreviewVm => Preview.PreviewVm;

    public double PreviewSourceWidth => Preview.SourceWidth;

    public double PreviewSourceHeight => Preview.SourceHeight;

    public double PreviewWidth => Preview.PreviewWidth;

    public double PreviewHeight => Preview.PreviewHeight;

    public ScaleTransform PreviewScaleTransform => Preview.ScaleTransform;

    public double PreviewRefreshProgress => Preview.RefreshProgress;

    public bool IsDarkTheme => _darkTheme;

    public Func<bool>? IsLayoutPointerBusy
    {
        get => Preview.IsLayoutPointerBusy;
        set => Preview.IsLayoutPointerBusy = value;
    }

    public void Activate(Size? screenSize = null)
    {
        if (_disposed || _active) return;
        _active = true;
        _settings.PropertyChanged += OnSettingsPropertyChanged;
        SubscribeMicrophoneEvents();
        RefreshMicrophoneOptions();
        Preview.Activate(screenSize);

        if (!_dataLoaded)
        {
            _dataLoaded = true;
            _ = LoadPageDataAsync();
        }
    }

    public void Deactivate()
    {
        if (!_active) return;
        _active = false;
        _settings.PropertyChanged -= OnSettingsPropertyChanged;
        UnsubscribeMicrophoneEvents();
        Preview.Deactivate();
    }

    public void UpdatePreviewSize(Size size) => Preview.UpdateSize(size);

    public void SetDarkTheme(bool dark)
    {
        if (_darkTheme == dark) return;
        _darkTheme = dark;
        ApplyThemeFromSettings();
    }

    public void InitializeTheme(bool dark)
    {
        _darkTheme = dark;
        ApplyThemeFromSettings();
    }

    public void RefreshPreviewNow() => Preview.RefreshNow();

    private bool Commit(Action<PluginSettings> mutate)
        => _settingsService.TryUpdate(mutate, out _);

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var name = e.PropertyName;
        Preview.OnSettingsChanged(name);

        if (string.IsNullOrEmpty(name))
        {
            RaiseAllBindings();
            return;
        }

        if (name is nameof(PluginSettings.ImageInstances))
        {
            RefreshStickerComponentItems();
        }
        else if (name is nameof(PluginSettings.MicrophoneDeviceId)
                 or nameof(PluginSettings.MicrophoneDeviceName))
        {
            OnPropertyChanged(nameof(SelectedMicrophoneOption));
            OnPropertyChanged(nameof(MicrophoneLabel));
        }

        OnPropertyChanged(name);
    }

    private void OnPreviewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ClockPreviewViewModel.PreviewVm):
                OnPropertyChanged(nameof(PreviewVm));
                break;
            case nameof(ClockPreviewViewModel.RefreshProgress):
                OnPropertyChanged(nameof(PreviewRefreshProgress));
                break;
            case nameof(ClockPreviewViewModel.SourceWidth):
            case nameof(ClockPreviewViewModel.SourceHeight):
            case nameof(ClockPreviewViewModel.PreviewWidth):
            case nameof(ClockPreviewViewModel.PreviewHeight):
                OnPropertyChanged(nameof(PreviewSourceWidth));
                OnPropertyChanged(nameof(PreviewSourceHeight));
                OnPropertyChanged(nameof(PreviewWidth));
                OnPropertyChanged(nameof(PreviewHeight));
                break;
        }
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
            System.Diagnostics.Debug.WriteLine($"[SettingsPageViewModel] 延迟加载失败: {ex}");
        }
    }

    private void RaiseAllBindings() => OnPropertyChanged(string.Empty);

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Deactivate();
        Preview.PropertyChanged -= OnPreviewPropertyChanged;
        Preview.Dispose();
    }

    private void InitializeCommands()
    {
        SavePresetCommand = new AsyncCommand((_, _) => SavePresetAsync());
        ApplyPresetCommand = new AsyncCommand((_, _) => ApplyPresetAsync());
        DeletePresetCommand = new AsyncCommand((_, _) => DeletePresetAsync());
        ExportPresetCommand = new AsyncCommand((_, _) => ExportPresetAsync());
        ImportPresetCommand = new AsyncCommand((_, _) => ImportPresetAsync());
        ResetAllSettingsCommand = new AsyncCommand((_, _) => ResetAllSettingsAsync());
        PickBackgroundImageCommand = new AsyncCommand((_, _) => PickBackgroundImageAsync());
        ClearBackgroundImageCommand = new AsyncCommand((_, _) => ClearBackgroundImageAsync());
        RefreshCamerasCommand = new AsyncCommand((_, _) => LoadCameraDevicesAsync());
        RefreshMicrophonesCommand = new AsyncCommand((_, _) =>
        {
            RefreshMicrophoneOptions();
            return Task.CompletedTask;
        });
        TestClockCommand = new AsyncCommand((_, _) =>
        {
            _clockSessionController.Show();
            return Task.CompletedTask;
        });
        OpenLogFolderCommand = new AsyncCommand((_, _) =>
        {
            OpenLogFolder();
            return Task.CompletedTask;
        });
    }
}
