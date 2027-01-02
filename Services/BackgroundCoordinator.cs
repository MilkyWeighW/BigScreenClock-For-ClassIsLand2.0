using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using Microsoft.Extensions.Hosting;

namespace LargeScreenClockRevived.Services;

public enum WallpaperRefreshReason
{
    Startup,
    ThemeChanged,
    Manual,
}

public sealed class BackgroundCoordinator : IHostedService, IDisposable
{
    private readonly PluginSettings _settings;
    private readonly IWallpaperSource _wallpaperSource;
    private readonly IScreenCaptureAdapter _screenCapture;
    private readonly IBackgroundCompositor _compositor;
    private readonly BackgroundFrameCache _cache = new();
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetimeCts = new();

    private Task? _worker;
    private CancellationTokenSource? _operationCts;
    private CancellationTokenSource? _showCts;
    private bool _pending;
    private WallpaperRefreshReason _pendingReason;
    private bool _busy;
    private bool _started;
    private bool _stopped;
    private bool _disposed;
    private int _showSequence;
    private string _lastSummary = "尚未获取壁纸";
    private DateTime? _lastRefreshUtc;
    private string _snapshotToken = "";

    private bool _themeWatching;
    private bool _themeRefreshQueued;
    private string? _lastAccent;
    private ThemeVariant? _lastThemeVariant;
    private DispatcherTimer? _themeDebounce;

    public BackgroundCoordinator(
        PluginSettings settings,
        IWallpaperSource wallpaperSource,
        IScreenCaptureAdapter screenCapture,
        IBackgroundCompositor compositor)
    {
        _settings = settings;
        _wallpaperSource = wallpaperSource;
        _screenCapture = screenCapture;
        _compositor = compositor;
    }

    public event EventHandler? SnapshotChanged;

    public event EventHandler? RefreshStateChanged;

    public BackgroundFrameCache Cache => _cache;

    public string SnapshotToken
    {
        get { lock (_gate) return _snapshotToken; }
    }

    public bool HasCurrentScreenImage => _cache.HasSnapshot(BackgroundFrameSlot.CurrentScreen);

    public bool IsRefreshing
    {
        get { lock (_gate) return _busy; }
    }

    public string LastRefreshSummary
    {
        get { lock (_gate) return _lastSummary; }
    }

    public DateTime? LastRefreshUtc
    {
        get { lock (_gate) return _lastRefreshUtc; }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (_stopped) return Task.CompletedTask;
            if (_started) return Task.CompletedTask;
            _started = true;
        }

        EnsureThemeWatch();
        QueueRefresh(WallpaperRefreshReason.Startup);
        _ = RetryThemeWatchAsync(_lifetimeCts.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task? worker;
        CancellationTokenSource? operation;
        CancellationTokenSource? show;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            worker = _worker;
            operation = _operationCts;
            show = _showCts;
            _busy = false;
        }

        try { _lifetimeCts.Cancel(); } catch { /* 停止阶段不再有刷新依赖此取消结果,取消失败无后续影响 */ }
        try { operation?.Cancel(); } catch { /* 运行中的刷新会随停止流程终止,取消失败无后续影响 */ }
        try { show?.Cancel(); } catch { /* 进行中的截屏任务已随服务停止终止,取消失败无后续影响 */ }

        StopThemeWatch();

        if (worker is not null)
        {
            try { await worker.ConfigureAwait(false); }
            catch (OperationCanceledException) { /* 停止阶段取消刷新任务,此处抛出取消属预期结果 */ }
            catch (Exception ex) { Debug.WriteLine($"[BackgroundCoordinator] 停止刷新任务失败：{ex.Message}"); }
        }

        _cache.Clear();
    }

    public void RequestRefresh(WallpaperRefreshReason reason = WallpaperRefreshReason.Manual)
    {
        if (_disposed) return;
        EnsureThemeWatch();
        QueueRefresh(reason);
    }

    public async Task CaptureCurrentScreenForShowAsync(CancellationToken cancellationToken = default)
    {
        if ((BackgroundKind)_settings.BackgroundKind != BackgroundKind.CurrentScreen) return;
        if (_stopped || _disposed) return;

        CancellationTokenSource? previous;
        CancellationTokenSource linked;
        int sequence;
        lock (_gate)
        {
            if (_stopped) return;
            previous = _showCts;
            linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, cancellationToken);
            _showCts = linked;
            sequence = ++_showSequence;
        }

        try { previous?.Cancel(); } catch { /* 旧捕获的结果会被下方 sequence 校验丢弃,取消失败无影响 */ }
        var token = linked.Token;
        try
        {
            var screen = _screenCapture.GetPrimaryScreenPixelSize();
            if (screen.Width <= 0 || screen.Height <= 0) return;

            var captureWidth = BackgroundCompositor.ShouldDownscale(screen.Width, screen.Height, _settings.WallpaperBlurRadius)
                ? BackgroundCompositor.ComputeShortSideWidth(
                    screen.Width, screen.Height, BackgroundCompositor.OneAndHalfKShortSide)
                : screen.Width;

            var frame = await Task.Run(() => _screenCapture.CapturePrimaryScreen(captureWidth, token), token)
                .ConfigureAwait(false);
            if (frame is null) return;

            var preview = await Task.Run(() => _compositor.DownscaleToPreview(frame, token), token)
                .ConfigureAwait(false);

            lock (_gate)
            {
                if (_stopped || sequence != _showSequence) return;
            }

            _cache.ReplaceCurrentScreen(frame, preview);
            lock (_gate)
            {
                _snapshotToken = _cache.Generation + "|current-screen";
            }

            RaiseSnapshotChanged();
        }
        catch (OperationCanceledException)
        {
            /* 捕获被新的当前画面请求或服务停止取消,属正常中断 */
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[BackgroundCoordinator] 截取当前画面失败：{ex.Message}");
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_showCts, linked)) _showCts = null;
            }

            linked.Dispose();
        }
    }

    public async Task<BackgroundFrame?> PrepareFrameAsync(
        PluginSettings settings,
        bool isPreview,
        CancellationToken cancellationToken = default)
    {
        var kind = (BackgroundKind)settings.BackgroundKind;
        if (kind is not (BackgroundKind.Wallpaper or BackgroundKind.CurrentScreen)) return null;

        var source = kind == BackgroundKind.CurrentScreen
            ? isPreview
                ? _cache.GetSnapshot(BackgroundFrameSlot.CurrentScreenPreview)
                : _cache.GetSnapshot(BackgroundFrameSlot.CurrentScreen)
            : isPreview
                ? _cache.GetSnapshot(BackgroundFrameSlot.WallpaperPreview)
                : _cache.GetSnapshot(BackgroundFrameSlot.Wallpaper);
        if (source is null) return null;

        var screenWidth = Math.Max(1, _screenCapture.GetPrimaryScreenPixelSize().Width);
        var radiusInPixels = settings.WallpaperBlurRadius * source.Width / screenWidth;
        var radius = Math.Clamp((int)Math.Round(radiusInPixels), 0, StackBlur.MaxRadius);
        var zoom = kind == BackgroundKind.CurrentScreen ? settings.CurrentScreenZoom : settings.WallpaperZoom;
        var key = BackgroundFrameCache.BuildProcessedKey(
            _cache.Generation,
            kind,
            zoom,
            settings.WallpaperBlurRadius,
            BuildThemeKey(settings),
            source.PixelSize,
            isPreview);

        if (_cache.TryGetProcessed(key) is { } cached) return cached;

        var result = await Task.Run(() => _compositor.Blur(source, radius, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return result is null ? null : _cache.StoreProcessed(key, result);
    }

    public void TrimProcessedCache() => _cache.TrimProcessed();

    private async Task RetryThemeWatchAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            if (cancellationToken.IsCancellationRequested) return;
            lock (_gate)
            {
                if (_themeWatching) return;
            }

            try { await Task.Delay(1000, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            try { Dispatcher.UIThread.Post(EnsureThemeWatch); } catch { /* 尽力而为的重试调度:Post 失败时下一轮循环还会再试 */ }
        }
    }

    private void EnsureThemeWatch()
    {
        if (_stopped || _disposed) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            try { Dispatcher.UIThread.Post(EnsureThemeWatch); } catch { /* 应用退出导致 Dispatcher 关闭时,主题监听已无需建立 */ }
            return;
        }

        if (_themeWatching) return;
        if (Application.Current is not { } app) return;

        try
        {
            app.ResourcesChanged += OnApplicationResourcesChanged;
            app.ActualThemeVariantChanged += OnApplicationThemeVariantChanged;
            _themeWatching = true;
            _lastAccent = CiThemeReader.TryReadAccentColor();
            _lastThemeVariant = app.ActualThemeVariant;
        }
        catch
        {
            /* 应用可能正在退出,挂接失败留待下次 RequestRefresh 时重试订阅 */
        }
    }

    private void StopThemeWatch()
    {
        if (_themeWatching)
        {
            _themeWatching = false;
            if (Application.Current is { } app)
            {
                try
                {
                    app.ResourcesChanged -= OnApplicationResourcesChanged;
                    app.ActualThemeVariantChanged -= OnApplicationThemeVariantChanged;
                }
                catch
                {
                    /* 停止阶段应用对象可能已销毁,事件订阅会随其释放自动失效 */
                }
            }
        }

        try { _themeDebounce?.Stop(); } catch { /* 服务已停止,即使计时器未停下,_themeRefreshQueued 复位也会拦截回调 */ }
        _themeDebounce = null;
        _themeRefreshQueued = false;
    }

    private void OnApplicationResourcesChanged(object? sender, ResourcesChangedEventArgs e)
        => ScheduleThemeRefresh();

    private void OnApplicationThemeVariantChanged(object? sender, EventArgs e)
        => ScheduleThemeRefresh();

    private void ScheduleThemeRefresh()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            try { Dispatcher.UIThread.Post(ScheduleThemeRefresh); } catch { /* UI 线程随应用退出关闭时,主题刷新已无从进行 */ }
            return;
        }

        if (_stopped || _disposed) return;
        try
        {
            CiThemeReader.Invalidate();
            var accent = CiThemeReader.TryReadAccentColor();
            var variant = Application.Current?.ActualThemeVariant;
            if (accent == _lastAccent && Equals(variant, _lastThemeVariant)) return;
            _lastAccent = accent;
            _lastThemeVariant = variant;

            if (_themeDebounce is null)
            {
                _themeDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                _themeDebounce.Tick += (_, _) =>
                {
                    _themeDebounce?.Stop();
                    if (!_themeRefreshQueued || _stopped) return;
                    _themeRefreshQueued = false;
                    QueueRefresh(WallpaperRefreshReason.ThemeChanged);
                };
            }

            _themeRefreshQueued = true;
            _themeDebounce.Stop();
            _themeDebounce.Start();
        }
        catch
        {
            /* 读取主题强调色失败时沿用上一次主题,后续主题变化事件会再次触发 */
        }
    }

    private void QueueRefresh(WallpaperRefreshReason reason)
    {
        CancellationTokenSource? cancelOperation = null;
        lock (_gate)
        {
            if (_stopped || _disposed) return;
            _pending = true;
            _pendingReason = reason;
            if (_worker is { IsCompleted: false })
            {
                cancelOperation = _operationCts;
            }
            else
            {
                _worker = Task.Run(WorkerLoopAsync);
                return;
            }
        }

        try { cancelOperation?.Cancel(); } catch { /* 取消失败时,运行中的循环完成当前轮后仍会按 _pending 处理新请求 */ }
    }

    private async Task WorkerLoopAsync()
    {
        while (true)
        {
            WallpaperRefreshReason reason;
            CancellationTokenSource operationCts;
            lock (_gate)
            {
                if (_stopped || _disposed || !_pending)
                {
                    _worker = null;
                    return;
                }

                _pending = false;
                reason = _pendingReason;
                _busy = true;
                operationCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
                _operationCts = operationCts;
            }

            RaiseRefreshStateChanged();
            var ok = false;
            var summary = "获取壁纸失败";
            var canceled = false;
            try
            {
                (ok, summary) = await RefreshCoreAsync(reason, operationCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                canceled = true;
                summary = "已取消";
            }
            catch (Exception ex)
            {
                summary = "获取壁纸失败：" + ex.Message;
            }

            var current = false;
            lock (_gate)
            {
                if (ReferenceEquals(_operationCts, operationCts))
                {
                    _operationCts = null;
                    current = true;
                    if (!canceled)
                    {
                        _busy = false;
                        _lastSummary = summary;
                        _lastRefreshUtc = DateTime.Now;
                    }
                }
            }

            operationCts.Dispose();
            if (!current) continue;

            RaiseRefreshStateChanged();
            if (ok) RaiseSnapshotChanged();
        }
    }

    private async Task<(bool Ok, string Summary)> RefreshCoreAsync(
        WallpaperRefreshReason reason,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var kind = (BackgroundKind)_settings.BackgroundKind;
        var blurRadius = _settings.WallpaperBlurRadius;
        var screen = _screenCapture.GetPrimaryScreenPixelSize();
        var screenWidth = Math.Max(1, screen.Width);
        var wantsCurrentScreen = kind == BackgroundKind.CurrentScreen;

        if (wantsCurrentScreen && reason != WallpaperRefreshReason.Manual)
            return (false, "当前画面会在下次打开大屏时自动截取");

        if (wantsCurrentScreen && !_screenCapture.CanCaptureScreen())
            return (false, _cache.HasSnapshot(BackgroundFrameSlot.CurrentScreen)
                ? "大屏正在显示或系统不支持截屏，已保留上一次的当前画面（关掉大屏后再刷新）"
                : "大屏正在显示或系统不支持截屏，暂时还没取到当前画面（关掉大屏后再刷新）");

        var frames = new Dictionary<BackgroundFrameSlot, BackgroundFrame>();
        var parts = new List<string>();
        string? currentScreenDetail = null;

        try
        {
            var wallpaperPath = _wallpaperSource.GetWallpaperPath();
            if (!string.IsNullOrWhiteSpace(wallpaperPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var knownSize = _wallpaperSource.TryGetPixelSize(wallpaperPath, out var sourceWidth, out var sourceHeight)
                                && sourceWidth > 0 && sourceHeight > 0;
                int decodeWidth;
                bool shouldDownscale;
                if (!knownSize)
                {
                    decodeWidth = screenWidth;
                    shouldDownscale = false;
                }
                else
                {
                    shouldDownscale = BackgroundCompositor.ShouldDownscale(sourceWidth, sourceHeight, blurRadius);
                    decodeWidth = shouldDownscale
                        ? BackgroundCompositor.ComputeShortSideWidth(
                            sourceWidth, sourceHeight, BackgroundCompositor.OneAndHalfKShortSide)
                        : Math.Min(sourceWidth, screenWidth);
                }

                var frame = await Task.Run(
                        () => _compositor.Decode(wallpaperPath, decodeWidth, cancellationToken), cancellationToken)
                    .ConfigureAwait(false);
                if (frame is null && knownSize)
                {
                    shouldDownscale = false;
                    frame = await Task.Run(
                            () => _compositor.Decode(
                                wallpaperPath, Math.Min(sourceWidth, screenWidth), cancellationToken),
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                if (frame is not null)
                {
                    var preview = await Task.Run(
                            () => _compositor.DownscaleToPreview(frame, cancellationToken),
                            cancellationToken)
                        .ConfigureAwait(false);
                    frames[BackgroundFrameSlot.Wallpaper] = frame;
                    frames[BackgroundFrameSlot.WallpaperPreview] = preview;
                    parts.Add(shouldDownscale
                        ? $"壁纸 {sourceWidth}×{sourceHeight} → 1.5K {frame.Width}×{frame.Height}"
                        : $"壁纸 {frame.Width}×{frame.Height}");
                }
            }

            if (wantsCurrentScreen && _screenCapture.CanCaptureScreen())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var shouldDownscale = BackgroundCompositor.ShouldDownscale(screen.Width, screen.Height, blurRadius);
                var captureWidth = shouldDownscale
                    ? BackgroundCompositor.ComputeShortSideWidth(
                        screen.Width, screen.Height, BackgroundCompositor.OneAndHalfKShortSide)
                    : screen.Width;

                var capture = await Task.Run(
                        () => _screenCapture.CapturePrimaryScreen(captureWidth, cancellationToken),
                        cancellationToken)
                    .ConfigureAwait(false);
                if (capture is not null)
                {
                    var preview = await Task.Run(
                            () => _compositor.DownscaleToPreview(capture, cancellationToken),
                            cancellationToken)
                        .ConfigureAwait(false);
                    frames[BackgroundFrameSlot.CurrentScreen] = capture;
                    frames[BackgroundFrameSlot.CurrentScreenPreview] = preview;
                    currentScreenDetail = shouldDownscale
                        ? $"当前画面 {screen.Width}×{screen.Height} → 1.5K {capture.Width}×{capture.Height}"
                        : $"当前画面 {capture.Width}×{capture.Height}";
                    parts.Add(currentScreenDetail);
                }
                else if (_cache.HasSnapshot(BackgroundFrameSlot.CurrentScreen))
                {
                    return (false, "截屏失败，已保留上一次的当前画面");
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return (false, "获取背景图失败，已保持纯色底");
        }

        if (frames.Count == 0)
            return (false, "没取到可用的背景图，继续使用上一次的背景图（如有）");

        _cache.ReplaceSnapshot(frames);
        lock (_gate)
        {
            _snapshotToken = _cache.Generation + "|" + reason;
        }

        if (wantsCurrentScreen)
        {
            return (true, currentScreenDetail is { } detail
                ? "已重新获取当前画面：" + detail
                : "已重新获取素材，但当前画面截屏失败（大屏会沿用上一张或显示背景色）");
        }

        var summary = parts.Count > 0 ? "已重新获取壁纸：" + string.Join("；", parts) : "已重新获取壁纸";
        return (true, summary);
    }

    private static string BuildThemeKey(PluginSettings settings)
    {
        string? actual = null;
        try { actual = Application.Current?.ActualThemeVariant?.ToString(); }
        catch
        {
            /* 应用可能已退出,读不到主题变体时按空主题生成缓存键即可 */
        }

        return settings.AppliedPaletteVariant + ":" + (actual ?? "");
    }

    private void RaiseSnapshotChanged()
    {
        try
        {
            if (Dispatcher.UIThread.CheckAccess())
                SnapshotChanged?.Invoke(this, EventArgs.Empty);
            else
                Dispatcher.UIThread.Post(() => SnapshotChanged?.Invoke(this, EventArgs.Empty),
                    DispatcherPriority.Background);
        }
        catch
        {
            /* Dispatcher 随应用退出关闭时,订阅方也已失效,事件无从投递 */
        }
    }

    private void RaiseRefreshStateChanged()
    {
        try
        {
            if (Dispatcher.UIThread.CheckAccess())
                RefreshStateChanged?.Invoke(this, EventArgs.Empty);
            else
                Dispatcher.UIThread.Post(() => RefreshStateChanged?.Invoke(this, EventArgs.Empty),
                    DispatcherPriority.Background);
        }
        catch
        {
            /* Dispatcher 随应用退出关闭时,订阅方也已失效,事件无从投递 */
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _lifetimeCts.Cancel(); } catch { /* 令牌可能已被并发释放,取消失败后仍继续释放其余资源 */ }
        try { StopThemeWatch(); } catch { /* 释放阶段 UI 对象可能已销毁,清理失败不阻塞其余资源释放 */ }
        _cache.Clear();
        _lifetimeCts.Dispose();
    }
}
