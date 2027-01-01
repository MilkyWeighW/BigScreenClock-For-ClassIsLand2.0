using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.ViewModels;
using Xunit;

namespace LargeScreenClockRevived.Tests.ViewModels;

public sealed class ClockViewModelIsolationTests
{
    [Fact]
    public void FactoryCreatesIndependentRealAndPreviewViewModels()
    {
        var settings = new PluginSettings();
        using var decibel = new DecibelMeterService(settings);
        using var camera = new CameraActivityService();
        var provider = new EmptyServiceProvider();
        var factory = new ClockViewModelFactory(
            settings,
            decibel,
            camera,
            new FixedClockProvider(new DateTime(2026, 3, 2, 8, 15, 0)),
            new EmptyScheduleProvider(),
            new EmptyWeatherProvider(),
            new EmptyCiSettingsProvider(),
            new EarthquakeReader(provider),
            new ClockEnvironmentService(provider),
            new CiComponentsService(provider));

        using var real = factory.Create();
        using var preview = factory.Create();

        Assert.NotSame(real, preview);
        Assert.Same(settings, real.Settings);
        Assert.Same(settings, preview.Settings);

        real.SetDisplayVisible(true);

        Assert.True(real.IsWindowVisible);
        Assert.False(preview.IsWindowVisible);
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class FixedClockProvider : IClockProvider
    {
        private readonly DateTime _now;

        public FixedClockProvider(DateTime now) => _now = now;

        public DateTime GetNow(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _now;
        }

        public void Invalidate()
        {
        }
    }

    private sealed class EmptyScheduleProvider : IScheduleProvider
    {
        public event EventHandler? TimeStateChanged
        {
            add { }
            remove { }
        }

        public Task<ScheduleSnapshot?> ReadTodayAsync(DateTime date, CancellationToken cancellationToken = default)
            => Task.FromResult<ScheduleSnapshot?>(null);

        public Task<IReadOnlyList<WeekCourseDay>> ReadWeekAsync(DateTime today, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<WeekCourseDay>>(Array.Empty<WeekCourseDay>());

        public ClassroomState GetCurrentState(DateTime now, LessonTimeline timeline, CancellationToken cancellationToken = default)
            => ClassroomState.Idle;
    }

    private sealed class EmptyWeatherProvider : IWeatherProvider
    {
        public Task<WeatherSnapshot?> ReadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<WeatherSnapshot?>(null);
    }

    private sealed class EmptyCiSettingsProvider : ICiSettingsProvider
    {
        public Task<string?> ReadRawSettingsJsonAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);

        public Task<string?> ReadProfileJsonAsync(string? selectedProfile, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);

        public Task<string?> ReadMainWindowFontAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);
    }
}
