using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.ViewModels;

public sealed class ClockViewModelFactory
{
    private readonly PluginSettings _settings;
    private readonly DecibelMeterService _decibelService;
    private readonly CameraActivityService _cameraService;
    private readonly IClockProvider _clockProvider;
    private readonly IScheduleProvider _scheduleProvider;
    private readonly IWeatherProvider _weatherProvider;
    private readonly ICiSettingsProvider _ciSettingsProvider;
    private readonly EarthquakeReader _earthquakeReader;
    private readonly ClockEnvironmentService _environmentService;
    private readonly CiComponentsService _ciComponentsService;
    private readonly BackgroundCoordinator _backgroundCoordinator;

    public ClockViewModelFactory(
        PluginSettings settings,
        DecibelMeterService decibelService,
        CameraActivityService cameraService,
        IClockProvider clockProvider,
        IScheduleProvider scheduleProvider,
        IWeatherProvider weatherProvider,
        ICiSettingsProvider ciSettingsProvider,
        EarthquakeReader earthquakeReader,
        ClockEnvironmentService environmentService,
        CiComponentsService ciComponentsService,
        BackgroundCoordinator backgroundCoordinator)
    {
        _settings = settings;
        _decibelService = decibelService;
        _cameraService = cameraService;
        _clockProvider = clockProvider;
        _scheduleProvider = scheduleProvider;
        _weatherProvider = weatherProvider;
        _ciSettingsProvider = ciSettingsProvider;
        _earthquakeReader = earthquakeReader;
        _environmentService = environmentService;
        _ciComponentsService = ciComponentsService;
        _backgroundCoordinator = backgroundCoordinator;
    }

    public FullScreenClockViewModel Create()
        => new(
            _settings,
            _decibelService,
            _cameraService,
            _clockProvider,
            _scheduleProvider,
            _weatherProvider,
            _ciSettingsProvider,
            _earthquakeReader,
            _environmentService,
            _ciComponentsService,
            _backgroundCoordinator);
}
