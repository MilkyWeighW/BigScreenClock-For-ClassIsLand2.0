using Avalonia;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.Settings;
using LargeScreenClockRevived.ViewModels;
using Xunit;

namespace LargeScreenClockRevived.Tests.Settings;

public sealed class SettingsPageViewModelTests
{
    [Fact]
    public void ActivateAndDeactivateOwnPreviewSubscriptionsAndTimers()
    {
        using var fixture = new Fixture();
        var viewModel = fixture.CreateViewModel();

        viewModel.Activate(new Size(1280, 720));
        var firstPreview = viewModel.PreviewVm;
        Assert.True(viewModel.Preview.IsActive);
        Assert.NotNull(firstPreview);
        Assert.Equal(1280, viewModel.PreviewSourceWidth);
        Assert.Equal(720 * PluginSettings.PreviewRenderScale, viewModel.PreviewHeight, 3);

        viewModel.Preview.ScheduleRefresh();
        Assert.True(viewModel.Preview.HasPendingTimers);

        viewModel.Deactivate();
        Assert.False(viewModel.Preview.IsActive);
        Assert.Null(viewModel.PreviewVm);
        Assert.False(viewModel.Preview.HasPendingTimers);

        viewModel.Activate(new Size(1280, 720));
        Assert.NotNull(viewModel.PreviewVm);
        Assert.NotSame(firstPreview, viewModel.PreviewVm);
        viewModel.Dispose();
        Assert.False(viewModel.Preview.IsActive);
        Assert.False(viewModel.Preview.HasPendingTimers);
    }

    [Fact]
    public void PreviewViewModelRefreshesWhenSettingsTransactionCommits()
    {
        using var fixture = new Fixture();
        var viewModel = fixture.CreateViewModel();
        viewModel.Activate(new Size(1280, 720));
        var previewVm = Assert.IsType<FullScreenClockViewModel>(viewModel.PreviewVm);

        var success = fixture.Service.TryUpdate(s =>
        {
            s.BackgroundColor = "#445566";
            s.GetComponentLayout("clockHour").FontSize = 222;
            s.GetComponentLayout("rainMerge").RainColor = "#112233";
        }, out var error);

        Assert.True(success, error);
        Assert.Equal("#445566", previewVm.BackgroundColor);
        Assert.Equal(222, previewVm.Settings.GetComponentLayout("clockHour").FontSize);
        var rainBrush = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(previewVm.RainColorBrush);
        Assert.Equal(Avalonia.Media.Color.Parse("#112233"), rainBrush.Color);
    }

    [Fact]
    public async Task PresetAndResetCommandsCommitThroughSettingsServiceOnce()
    {
        using var fixture = new Fixture();
        var viewModel = fixture.CreateViewModel();

        viewModel.NewPresetName = "Lesson";
        await viewModel.SavePresetCommand.ExecuteAsync();

        var preset = Assert.Single(viewModel.PresetOptions);
        Assert.Equal("Lesson", preset.Name);
        Assert.Equal(1, fixture.SaveRequests());

        fixture.Settings.WindowTitle = "changed";
        var savesBeforeApply = fixture.SaveRequests();
        await viewModel.ApplyPresetCommand.ExecuteAsync();
        Assert.Equal("大屏时钟", fixture.Settings.WindowTitle);
        Assert.Equal(savesBeforeApply + 1, fixture.SaveRequests());

        fixture.Settings.WindowTitle = "changed again";
        var savesBeforeReset = fixture.SaveRequests();
        await viewModel.ResetAllSettingsCommand.ExecuteAsync();
        Assert.Equal("大屏时钟", fixture.Settings.WindowTitle);
        Assert.Equal(savesBeforeReset + 1, fixture.SaveRequests());
        Assert.Single(viewModel.PresetOptions);
    }

    [Fact]
    public async Task PresetExportAndImportUsePresetsFolderAndTransactions()
    {
        using var fixture = new Fixture();
        var viewModel = fixture.CreateViewModel();
        viewModel.NewPresetName = "Exported";
        await viewModel.SavePresetCommand.ExecuteAsync();

        var path = Path.Combine(fixture.Directory, "presets", "Exported.zip");
        await viewModel.ExportPresetCommand.ExecuteAsync();
        Assert.True(File.Exists(path));
        Assert.Equal(Path.Combine(fixture.Directory, "presets"), viewModel.PresetsFolderPath);

        await viewModel.DeletePresetCommand.ExecuteAsync();
        Assert.Empty(viewModel.PresetOptions);

        var saves = fixture.SaveRequests();
        fixture.Dialogs.OpenPaths = [path];
        await viewModel.ImportPresetCommand.ExecuteAsync();
        Assert.Single(viewModel.PresetOptions);
        Assert.Equal("Exported", viewModel.PresetOptions[0].Name);
        Assert.Equal(saves + 1, fixture.SaveRequests());
    }

    [Fact]
    public void ComponentStyleNumericInputsAcceptValidValuesAndIgnoreInvalidInputs()
    {
        using var fixture = new Fixture();
        var viewModel = new ComponentStyleViewModel();
        viewModel.SelectComponent("weekCourses", fixture.Settings, fixture.Service);

        var originalDays = viewModel.CourseDays;
        viewModel.CourseDaysText = "not-a-number";
        Assert.Equal(originalDays, viewModel.CourseDays);
        viewModel.CourseDaysText = "5 天";
        Assert.Equal(5, viewModel.CourseDays);
        viewModel.CourseDaysText = "99 天";
        Assert.Equal(ComponentLayout.MaxCourseDays, viewModel.CourseDays);

        viewModel.StretchXText = "1.25";
        Assert.Equal(1.25, viewModel.StretchX, 3);
        viewModel.StretchXText = "abc";
        Assert.Equal(1.25, viewModel.StretchX, 3);
        viewModel.StretchYText = "NaN";
        Assert.Equal(1.25, viewModel.StretchX, 3);

        viewModel.ComponentFontSizeText = "42";
        Assert.Equal(42, viewModel.ComponentFontSize, 3);
        viewModel.ComponentFontSizeText = "无效";
        Assert.Equal(42, viewModel.ComponentFontSize, 3);
        viewModel.ComponentFontSizeText = "默认";
        Assert.Equal(0, viewModel.ComponentFontSize, 3);

        viewModel.TextCarouselSecondsText = "2.5 秒";
        Assert.Equal(2.5, viewModel.TextCarouselSeconds, 3);
        viewModel.TextCarouselSecondsText = "x";
        Assert.Equal(2.5, viewModel.TextCarouselSeconds, 3);
    }

    [Fact]
    public void CustomStickerAndTextNamesAppearInComponentList()
    {
        using var fixture = new Fixture();
        var sticker = fixture.Settings.AddImageInstance("a.png");
        var text = fixture.Settings.AddTextInstance();
        var viewModel = fixture.CreateViewModel();
        viewModel.Activate(new Size(1280, 720));

        Assert.Equal("贴纸 1", viewModel.ComponentItems
            .First(item => item.Descriptor.Id == sticker.ComponentId).Name);
        Assert.Equal("自定义文本 1", viewModel.ComponentItems
            .First(item => item.Descriptor.Id == text.ComponentId).Name);

        sticker.Name = "班徽";
        text.Name = "欢迎语";

        Assert.Equal("班徽", viewModel.ComponentItems
            .First(item => item.Descriptor.Id == sticker.ComponentId).Name);
        Assert.Equal("欢迎语", viewModel.ComponentItems
            .First(item => item.Descriptor.Id == text.ComponentId).Name);
        viewModel.Dispose();
    }

    [Fact]
    public async Task ComponentDraftEditsCommitOnceThroughTransaction()
    {
        using var fixture = new Fixture();
        var viewModel = fixture.CreateViewModel();
        var item = viewModel.EnabledItems[0];
        var saves = fixture.SaveRequests();
        var notifications = fixture.Notifications();

        item.OffsetXPercent = 25;

        Assert.Equal(25, fixture.Settings.GetComponentLayout(item.Descriptor.Id).OffsetX);
        Assert.Equal(saves + 1, fixture.SaveRequests());
        Assert.Equal(notifications + 1, fixture.Notifications());

        var disabled = viewModel.DisabledItems[0];
        var savesBeforeAdd = fixture.SaveRequests();
        viewModel.AddComponent(disabled);
        Assert.True(fixture.Settings.GetComponentLayout(disabled.Descriptor.Id).Enabled);
        Assert.Equal(savesBeforeAdd + 1, fixture.SaveRequests());
    }

    [Fact]
    public async Task AsyncCommandPreventsReentryAndReportsErrors()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var command = new AsyncCommand(async (_, _) =>
        {
            Interlocked.Increment(ref calls);
            await gate.Task;
        });

        var first = command.ExecuteAsync();
        var second = command.ExecuteAsync();

        Assert.True(command.IsRunning);
        Assert.Equal(1, calls);
        gate.TrySetResult();
        await first;
        await second;
        Assert.False(command.IsRunning);

        var errors = new List<string>();
        var failing = new AsyncCommand((_, _) => throw new InvalidOperationException("boom"));
        failing.ErrorReported += (_, message) => errors.Add(message);
        await failing.ExecuteAsync();
        Assert.Equal("boom", failing.LastError);
        Assert.Equal(["boom"], errors);
    }

    private sealed class Fixture : IDisposable
    {
        private int _saves;
        private int _notifications;
        private readonly DecibelMeterService _decibel;
        private readonly CameraActivityService _camera = new();

        public Fixture()
        {
            Directory = Path.Combine(Path.GetTempPath(), "lscr-settings-vm-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
            Settings = new PluginSettings();
            SettingsLayoutNormalizer.Normalize(Settings);
            Settings.PropertyChanged += (_, _) => Interlocked.Increment(ref _notifications);
            Service = new SettingsService(
                Path.Combine(Directory, "Settings.toml"),
                Settings,
                persistence: null,
                requestSave: () => Interlocked.Increment(ref _saves));
            Presets = new PresetService(Service);
            _decibel = new DecibelMeterService(Settings);

            var provider = new EmptyServiceProvider();
            Factory = new ClockViewModelFactory(
                Settings,
                _decibel,
                _camera,
                new FixedClockProvider(new DateTime(2026, 3, 2, 8, 15, 0)),
                new EmptyScheduleProvider(),
                new EmptyWeatherProvider(),
                new EmptyCiSettingsProvider(),
                new EarthquakeReader(provider),
                new ClockEnvironmentService(provider),
                new CiComponentsService(provider),
                new BackgroundCoordinator(Settings, new NoopWallpaperSource(), new NoopScreenCapture(), new BackgroundCompositor()));
        }

        public string Directory { get; }
        public PluginSettings Settings { get; }
        public SettingsService Service { get; }
        public PresetService Presets { get; }
        public ClockViewModelFactory Factory { get; }
        public FakeFileDialogs Dialogs { get; } = new();

        public SettingsPageViewModel CreateViewModel()
            => new(
                Settings,
                Service,
                Presets,
                Dialogs,
                Factory,
                null!,
                _camera,
                new EarthquakeReader(new EmptyServiceProvider()),
                _decibel,
                Directory,
                null!);

        public int SaveRequests() => Volatile.Read(ref _saves);
        public int Notifications() => Volatile.Read(ref _notifications);

        public void Dispose()
        {
            Service.Dispose();
            _decibel.Dispose();
            _camera.Dispose();
            try { System.IO.Directory.Delete(Directory, recursive: true); } catch { /* 目录可能仍被占用，清理失败不影响测试结论 */ }
        }
    }

    private sealed class FakeFileDialogs : IFileDialogService
    {
        public string? SavePath { get; set; }
        public IReadOnlyList<string> OpenPaths { get; set; } = Array.Empty<string>();

        public Task<string?> OpenFileAsync(string title, IReadOnlyList<string> patterns, CancellationToken cancellationToken = default)
            => Task.FromResult(OpenPaths.Count > 0 ? OpenPaths[0] : null);

        public Task<IReadOnlyList<string>> OpenFilesAsync(string title, IReadOnlyList<string> patterns, CancellationToken cancellationToken = default)
            => Task.FromResult(OpenPaths);

        public Task<string?> SaveFileAsync(string title, string suggestedFileName, IReadOnlyList<string> patterns, CancellationToken cancellationToken = default)
            => Task.FromResult(SavePath);
    }

    private sealed class NoopWallpaperSource : IWallpaperSource
    {
        public string? GetWallpaperPath() => null;
        public bool TryGetPixelSize(string path, out int width, out int height)
        {
            width = 0;
            height = 0;
            return false;
        }
    }

    private sealed class NoopScreenCapture : IScreenCaptureAdapter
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
        public DateTime GetNow(CancellationToken cancellationToken = default) => _now;
        public void Invalidate() { }
    }

    private sealed class EmptyScheduleProvider : IScheduleProvider
    {
        public event EventHandler? TimeStateChanged { add { } remove { } }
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
