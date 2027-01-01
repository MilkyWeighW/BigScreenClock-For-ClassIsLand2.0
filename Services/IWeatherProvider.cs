using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public interface IWeatherProvider
{
    Task<WeatherSnapshot?> ReadAsync(CancellationToken cancellationToken = default);
}
