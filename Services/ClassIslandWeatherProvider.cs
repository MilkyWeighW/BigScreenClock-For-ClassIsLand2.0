using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public sealed class ClassIslandWeatherProvider : IWeatherProvider
{
    private readonly ICiSettingsProvider _settingsProvider;

    public ClassIslandWeatherProvider(ICiSettingsProvider settingsProvider)
    {
        _settingsProvider = settingsProvider;
    }

    public async Task<WeatherSnapshot?> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var json = await _settingsProvider.ReadRawSettingsJsonAsync(cancellationToken).ConfigureAwait(false);
        if (json is null) return null;

        cancellationToken.ThrowIfCancellationRequested();
        var (weather, rainHours, rainReminder) = CiWeatherReader.ParseAll(json);
        return new WeatherSnapshot(
            weather.WeatherCode,
            weather.Temperature,
            weather.Alerts,
            rainHours,
            rainReminder);
    }
}
