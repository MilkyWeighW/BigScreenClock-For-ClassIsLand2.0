using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class ClassIslandWeatherProviderTests
{
    private const string SampleJson = """
        {
          "LastWeatherInfo": {
            "current": {
              "weather": "7",
              "temperature": { "value": "18" }
            },
            "alerts": [
              { "title": "暴雨蓝色预警", "level": "blue", "type": "rain", "detail": "注意积水" }
            ],
            "minutely": {
              "precipitation": { "value": [0, 0, 0, 0, 1, 0] }
            },
            "forecastHourly": {
              "weather": { "value": [7, 8] }
            }
          }
        }
        """;

    [Fact]
    public async Task ReadAsyncParsesWeatherAlertsAndRain()
    {
        var provider = new ClassIslandWeatherProvider(new StubSettingsProvider(SampleJson));

        var snapshot = await provider.ReadAsync();

        Assert.NotNull(snapshot);
        Assert.Equal("07", snapshot!.WeatherCode);
        Assert.Equal("18", snapshot.Temperature);
        Assert.Equal("暴雨蓝色预警", Assert.Single(snapshot.Alerts).Title);
        Assert.Equal(1, snapshot.RainHours);
        Assert.Equal("当前地区未来1小时内有降雨", snapshot.RainReminder);
    }

    [Fact]
    public async Task ReadAsyncReturnsNullWhenSettingsUnavailable()
    {
        var provider = new ClassIslandWeatherProvider(new StubSettingsProvider(null));

        Assert.Null(await provider.ReadAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    public async Task ReadAsyncReturnsEmptySnapshotForMalformedJson(string json)
    {
        var provider = new ClassIslandWeatherProvider(new StubSettingsProvider(json));

        var snapshot = await provider.ReadAsync();

        Assert.NotNull(snapshot);
        Assert.Null(snapshot!.WeatherCode);
        Assert.Null(snapshot.Temperature);
        Assert.Empty(snapshot.Alerts);
        Assert.Null(snapshot.RainHours);
        Assert.Null(snapshot.RainReminder);
    }

    [Theory]
    [InlineData(new[] { 0, 0, 0 }, null, null)]
    [InlineData(new[] { 1, 0, 0 }, 0, "当前正在降雨")]
    [InlineData(new[] { 0, 0, 1 }, 1, "当前地区未来1小时内有降雨")]
    public void RainReminderMatchesMinuteThresholds(int[] minutely, int? expectedHours, string? expectedReminder)
    {
        Assert.Equal(expectedHours, CiWeatherReader.ComputeRainHours(minutely, null));
        Assert.Equal(expectedReminder, CiWeatherReader.ComputeRainReminder(minutely, null));
    }

    [Fact]
    public void RainHoursRoundsUpToNextHour()
    {
        var minutely = new int[121];
        minutely[120] = 1;

        Assert.Equal(2, CiWeatherReader.ComputeRainHours(minutely, null));
        Assert.Equal("当前地区未来3小时内有降雨", CiWeatherReader.ComputeRainReminder(minutely, null));
    }

    [Fact]
    public void RainReminderFallsBackToHourlyForecast()
    {
        int[] hourly = { 0, 7 };

        Assert.Equal(1, CiWeatherReader.ComputeRainHours(null, hourly));
        Assert.Equal("当前地区未来1小时内有降雨", CiWeatherReader.ComputeRainReminder(null, hourly));
    }

    private sealed class StubSettingsProvider : ICiSettingsProvider
    {
        private readonly string? _json;

        public StubSettingsProvider(string? json) => _json = json;

        public Task<string?> ReadRawSettingsJsonAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_json);

        public Task<string?> ReadProfileJsonAsync(string? selectedProfile, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);

        public Task<string?> ReadMainWindowFontAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);
    }
}
