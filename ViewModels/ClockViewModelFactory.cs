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
        CiComponentsService ciComponentsService)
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
            _ciComponentsService);
}
