using Avalonia;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.Views;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class BackgroundPipelineTests
{
    [Fact]
    public void IntroScaleStartsFullyCoveringAndReachesConfiguredZoomWithoutShrinkingBelowCover()
    {
        Assert.Equal(1.0, BackgroundLayer.ResolveIntroScale(1.24, 0), 6);
        Assert.Equal(1.24, BackgroundLayer.ResolveIntroScale(1.24, 1), 6);
        Assert.True(BackgroundLayer.ResolveIntroScale(1.24, 0.5) > 1.0);
        Assert.True(BackgroundLayer.ResolveIntroScale(1.24, 0.5) < 1.24);
        Assert.Equal(1.0, BackgroundLayer.ResolveIntroScale(0.8, 0), 6);
        Assert.Equal(1.0, BackgroundLayer.ResolveIntroScale(0.8, 1), 6);
        Assert.Equal(1.0, BackgroundLayer.ResolveIntroScale(1.24, -1), 6);
        Assert.Equal(1.24, BackgroundLayer.ResolveIntroScale(1.24, 2), 6);
    }

    [Fact]
    public void IntroAnimationDefaultsToThreeQuarterSecondAndScalesWithAnimationSpeed()
    {
        Assert.Equal(750, FullScreenClockWindow.FadeDurationMs(PluginSettings.DefaultAnimationSpeed));
        Assert.True(FullScreenClockWindow.FadeDurationMs(2.0) < 750);
        Assert.True(FullScreenClockWindow.FadeDurationMs(0.5) > 750);
        Assert.Equal(375, FullScreenClockWindow.ExitFadeDurationMs(PluginSettings.DefaultAnimationSpeed));
        Assert.Equal(
            FullScreenClockWindow.FadeDurationMs(1.6) / 2,
            FullScreenClockWindow.ExitFadeDurationMs(1.6));
    }

    [Fact]
    public void CompositorRulesPreserveDownscaleAndPreviewBehavior()
    {
        Assert.Equal(1920, BackgroundCompositor.ComputeShortSideWidth(2560, 1440, 1080));
        Assert.Equal(1080, BackgroundCompositor.ComputeShortSideWidth(1080, 1920, 1080));
        Assert.True(BackgroundCompositor.ShouldDownscale(2560, 1440, 24));
        Assert.False(BackgroundCompositor.ShouldDownscale(2560, 1440, 14));
        Assert.False(BackgroundCompositor.ShouldDownscale(1920, 1080, 24));

        var compositor = new BackgroundCompositor();
        var source = SolidFrame(8, 4, 100, 150, 200, 255);
        var preview = compositor.DownscaleToPreview(source);
        Assert.Equal(8, preview.Width);
        Assert.Equal(4, preview.Height);

        var large = SolidFrame(100, 50, 10, 20, 30, 255);
        var largePreview = compositor.DownscaleToPreview(large);
        Assert.Equal(20, largePreview.Width);
        Assert.Equal(10, largePreview.Height);

        var blurred = compositor.Blur(source, 6);
        Assert.NotNull(blurred);
        Assert.Equal(source.Width, blurred!.Width);
        Assert.Equal(source.Height, blurred.Height);
        Assert.NotSame(source, blurred);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => compositor.Blur(source, 2, cts.Token));
    }

    [Fact]
    public void CacheKeyIncludesVersionKindZoomBlurThemeSizeAndPurpose()
    {
        var baseline = BackgroundFrameCache.BuildProcessedKey(
            1, BackgroundKind.Wallpaper, 1.2, 24, "dark", new PixelSize(1920, 1080), false);

        Assert.NotEqual(baseline, BackgroundFrameCache.BuildProcessedKey(
            2, BackgroundKind.Wallpaper, 1.2, 24, "dark", new PixelSize(1920, 1080), false));
        Assert.NotEqual(baseline, BackgroundFrameCache.BuildProcessedKey(
            1, BackgroundKind.CurrentScreen, 1.2, 24, "dark", new PixelSize(1920, 1080), false));
        Assert.NotEqual(baseline, BackgroundFrameCache.BuildProcessedKey(
            1, BackgroundKind.Wallpaper, 1.3, 24, "dark", new PixelSize(1920, 1080), false));
        Assert.NotEqual(baseline, BackgroundFrameCache.BuildProcessedKey(
            1, BackgroundKind.Wallpaper, 1.2, 25, "dark", new PixelSize(1920, 1080), false));
        Assert.NotEqual(baseline, BackgroundFrameCache.BuildProcessedKey(
            1, BackgroundKind.Wallpaper, 1.2, 24, "light", new PixelSize(1920, 1080), false));
        Assert.NotEqual(baseline, BackgroundFrameCache.BuildProcessedKey(
            1, BackgroundKind.Wallpaper, 1.2, 24, "dark", new PixelSize(1280, 720), false));
        Assert.NotEqual(baseline, BackgroundFrameCache.BuildProcessedKey(
            1, BackgroundKind.Wallpaper, 1.2, 24, "dark", new PixelSize(1920, 1080), true));
    }

    [Fact]
    public void CacheIsBoundedAndClearReleasesFrames()
    {
        var cache = new BackgroundFrameCache();
        cache.ReplaceAll(new Dictionary<BackgroundFrameSlot, BackgroundFrame>
        {
            [BackgroundFrameSlot.Wallpaper] = SolidFrame(16, 8, 1, 2, 3, 255),
        });
        Assert.Equal(1, cache.SnapshotCount);
        Assert.True(cache.HasSnapshot(BackgroundFrameSlot.Wallpaper));

        for (var i = 0; i < BackgroundFrameCache.ProcessedCapacity + 3; i++)
            cache.StoreProcessed("key-" + i, SolidFrame(4, 4, 1, (byte)i, 3, 255));

        Assert.Equal(BackgroundFrameCache.ProcessedCapacity, cache.ProcessedCount);
        Assert.NotNull(cache.TryGetProcessed("key-" + (BackgroundFrameCache.ProcessedCapacity + 2)));
        Assert.Null(cache.TryGetProcessed("key-0"));

        var generation = cache.Generation;
        cache.Clear();
        Assert.Equal(0, cache.SnapshotCount);
        Assert.Equal(0, cache.ProcessedCount);
        Assert.True(cache.Generation > generation);
    }

    [Fact]
    public async Task CoordinatorRefreshesAndCachesLatestFrameThenStopReleasesCache()
    {
        var settings = new PluginSettings { BackgroundKind = (int)BackgroundKind.Wallpaper, WallpaperBlurRadius = 24 };
        var source = new FakeWallpaperSource { Path = "wallpaper.png", Width = 2560, Height = 1440 };
        var capture = new NoopCapture();
        var compositor = new FakeCompositor { FrameWidth = 1920, FrameHeight = 1080 };
        using var coordinator = new BackgroundCoordinator(settings, source, capture, compositor);

        await coordinator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => coordinator.Cache.HasSnapshot(BackgroundFrameSlot.Wallpaper) &&
                                   !coordinator.IsRefreshing);

        Assert.Contains("壁纸", coordinator.LastRefreshSummary);
        Assert.True(coordinator.Cache.HasSnapshot(BackgroundFrameSlot.WallpaperPreview));
        Assert.Equal(1, compositor.PreviewCalls);

        var first = await coordinator.PrepareFrameAsync(settings, isPreview: false);
        var second = await coordinator.PrepareFrameAsync(settings, isPreview: false);
        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Equal(1, coordinator.Cache.ProcessedCount);

        settings.WallpaperBlurRadius = 40;
        var changed = await coordinator.PrepareFrameAsync(settings, isPreview: false);
        Assert.NotNull(changed);
        Assert.NotSame(first, changed);
        Assert.Equal(2, coordinator.Cache.ProcessedCount);

        await coordinator.StopAsync(CancellationToken.None);
        Assert.False(coordinator.IsRefreshing);
        Assert.Equal(0, coordinator.Cache.SnapshotCount);
        Assert.Equal(0, coordinator.Cache.ProcessedCount);
    }

    [Fact]
    public async Task CoordinatorStopCancelsInflightRefreshAndClearsCache()
    {
        var settings = new PluginSettings { BackgroundKind = (int)BackgroundKind.Wallpaper };
        var source = new FakeWallpaperSource { Path = "wallpaper.png", Width = 1920, Height = 1080 };
        var compositor = new FakeCompositor { BlockNextDecode = true };
        using var coordinator = new BackgroundCoordinator(settings, source, new NoopCapture(), compositor);

        await coordinator.StartAsync(CancellationToken.None);
        await compositor.DecodeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(coordinator.IsRefreshing);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await coordinator.StopAsync(CancellationToken.None);
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.False(coordinator.IsRefreshing);
        Assert.Equal(0, coordinator.Cache.SnapshotCount);
        Assert.Equal(0, coordinator.Cache.ProcessedCount);
        Assert.False(coordinator.Cache.HasSnapshot(BackgroundFrameSlot.Wallpaper));
    }

    [Fact]
    public async Task CurrentScreenIsCapturedOnShowNotDuringStartupRefresh()
    {
        var settings = new PluginSettings { BackgroundKind = (int)BackgroundKind.CurrentScreen };
        var capture = new CountingCapture();
        var compositor = new FakeCompositor();
        using var coordinator = new BackgroundCoordinator(
            settings,
            new FakeWallpaperSource(),
            capture,
            compositor);

        await coordinator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => coordinator.LastRefreshUtc is not null && !coordinator.IsRefreshing);

        Assert.Equal(0, capture.Calls);
        Assert.False(coordinator.Cache.HasSnapshot(BackgroundFrameSlot.CurrentScreen));
        Assert.Contains("下次打开", coordinator.LastRefreshSummary);

        await coordinator.CaptureCurrentScreenForShowAsync();

        Assert.Equal(1, capture.Calls);
        Assert.True(coordinator.Cache.HasSnapshot(BackgroundFrameSlot.CurrentScreen));
        Assert.Contains("current-screen", coordinator.SnapshotToken);
        await coordinator.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task CaptureCurrentScreenKeepsLatestRequestAndClearsOnStop()
    {
        var settings = new PluginSettings { BackgroundKind = (int)BackgroundKind.CurrentScreen };
        var capture = new ControlledCapture();
        var compositor = new FakeCompositor();
        using var coordinator = new BackgroundCoordinator(
            settings,
            new FakeWallpaperSource(),
            capture,
            compositor);

        var first = coordinator.CaptureCurrentScreenForShowAsync();
        await capture.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = coordinator.CaptureCurrentScreenForShowAsync();
        await second;
        await first;

        var frame = coordinator.Cache.GetSnapshot(BackgroundFrameSlot.CurrentScreen);
        Assert.NotNull(frame);
        Assert.Equal(2, capture.Calls);
        Assert.Equal(0x79, frame!.Pixels.Span[0]);
        Assert.True(coordinator.HasCurrentScreenImage);

        var preview = await coordinator.PrepareFrameAsync(settings, isPreview: true);
        Assert.NotNull(preview);

        await coordinator.StopAsync(CancellationToken.None);
        Assert.Equal(0, coordinator.Cache.SnapshotCount);
        Assert.Equal(0, coordinator.Cache.ProcessedCount);
        Assert.False(coordinator.HasCurrentScreenImage);
    }

    private static BackgroundFrame SolidFrame(int width, int height, byte b, byte g, byte r, byte a)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = a;
        }

        return new BackgroundFrame(width, height, pixels);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException();
            await Task.Delay(10);
        }
    }

    private sealed class FakeWallpaperSource : IWallpaperSource
    {
        public string? Path { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }

        public string? GetWallpaperPath() => Path;

        public bool TryGetPixelSize(string path, out int width, out int height)
        {
            width = Width;
            height = Height;
            return Width > 0 && Height > 0;
        }
    }

    private sealed class NoopCapture : IScreenCaptureAdapter
    {
        public (int Width, int Height) GetPrimaryScreenPixelSize() => (1920, 1080);
        public BackgroundFrame? CapturePrimaryScreen(int maxWidth, CancellationToken cancellationToken = default) => null;
        public bool CanCaptureScreen() => false;
    }

    private sealed class CountingCapture : IScreenCaptureAdapter
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public (int Width, int Height) GetPrimaryScreenPixelSize() => (1920, 1080);

        public BackgroundFrame? CapturePrimaryScreen(int maxWidth, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            cancellationToken.ThrowIfCancellationRequested();
            return SolidFrame(320, 180, 0x44, 0x55, 0x66, 255);
        }

        public bool CanCaptureScreen() => true;
    }

    private sealed class ControlledCapture : IScreenCaptureAdapter
    {
        private int _calls;

        public TaskCompletionSource FirstStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Calls => Volatile.Read(ref _calls);

        public (int Width, int Height) GetPrimaryScreenPixelSize() => (1920, 1080);

        public BackgroundFrame? CapturePrimaryScreen(int maxWidth, CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _calls);
            if (call == 1)
            {
                FirstStarted.TrySetResult();
                Task.Delay(Timeout.Infinite, cancellationToken).GetAwaiter().GetResult();
            }

            cancellationToken.ThrowIfCancellationRequested();
            return SolidFrame(320, 180, 0x79, 0x22, 0x11, 255);
        }

        public bool CanCaptureScreen() => true;
    }

    private sealed class FakeCompositor : IBackgroundCompositor
    {
        private int _previewCalls;

        public int FrameWidth { get; set; } = 640;
        public int FrameHeight { get; set; } = 360;
        public bool BlockNextDecode { get; set; }
        public TaskCompletionSource DecodeStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int PreviewCalls => Volatile.Read(ref _previewCalls);

        public BackgroundFrame? Decode(string path, int targetWidth, CancellationToken cancellationToken = default)
        {
            if (BlockNextDecode)
            {
                BlockNextDecode = false;
                DecodeStarted.TrySetResult();
                Task.Delay(Timeout.Infinite, cancellationToken).GetAwaiter().GetResult();
            }

            cancellationToken.ThrowIfCancellationRequested();
            return SolidFrame(FrameWidth, FrameHeight, 0x10, 0x20, 0x30, 255);
        }

        public BackgroundFrame Downscale(
            BackgroundFrame source,
            int targetWidth,
            int targetHeight,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return SolidFrame(targetWidth, targetHeight, 0x10, 0x20, 0x30, 255);
        }

        public BackgroundFrame DownscaleToPreview(BackgroundFrame source, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _previewCalls);
            cancellationToken.ThrowIfCancellationRequested();
            return SolidFrame(Math.Max(8, source.Width / 5), Math.Max(8, source.Height / 5), 0x10, 0x20, 0x30, 255);
        }

        public BackgroundFrame? Blur(BackgroundFrame source, int radius, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return source.Clone();
        }
    }
}
