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
            new CiComponentsService(provider),
            CreateCoordinator(settings));

        using var real = factory.Create();
        using var preview = factory.Create();

        Assert.NotSame(real, preview);
        Assert.Same(settings, real.Settings);
        Assert.Same(settings, preview.Settings);

        real.SetDisplayVisible(true);

        Assert.True(real.IsWindowVisible);
        Assert.False(preview.IsWindowVisible);
    }

    private static BackgroundCoordinator CreateCoordinator(PluginSettings settings)
        => new(
            settings,
            new StubWallpaperSource(),
            new StubScreenCapture(),
            new BackgroundCompositor());

    private sealed class StubWallpaperSource : IWallpaperSource
    {
        public string? GetWallpaperPath() => null;
        public bool TryGetPixelSize(string path, out int width, out int height)
        {
            width = 0;
            height = 0;
            return false;
        }
    }

    private sealed class StubScreenCapture : IScreenCaptureAdapter
    {
        public (int Width, int Height) GetPrimaryScreenPixelSize() => (1920, 1080);
        public BackgroundFrame? CapturePrimaryScreen(int maxWidth, CancellationToken cancellationToken = default) => null;
        public bool CanCaptureScreen() => false;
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

        public Task<IReadOnlyList<WeekCourseDay>> ReadWeekAsync(DateTime today, int days = 7, CancellationToken cancellationToken = default)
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
