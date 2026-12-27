using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Views;
using Microsoft.Win32;

namespace LargeScreenClockRevived.Services;

public enum WallpaperRefreshReason
{

    Startup,

    ThemeChanged,

    Manual,
}

public static class WallpaperService
{

    private const int TwoKShortSide = 1440;

    private const int OneAndHalfKShortSide = 1080;

    private const double LargeBlurRadius = 14.0;

    private const int WallpaperPathCapacity = 1024;
    private const uint SpiGetDeskWallpaper = 0x0073;

    private const string DesktopKeyPath = @"Control Panel\Desktop";
    private const string WallpaperValueName = "Wallpaper";

    private static readonly object StateGate = new();

    private static Task? _worker;

    private static bool _pendingRefresh;
    private static WallpaperRefreshReason _pendingReason;
    private static bool _startupRequested;
    private static bool _busy;
    private static string _lastSummary = "尚未获取壁纸";
    private static DateTime? _lastRefreshUtc;
    private static string _snapshotToken = "";
    private static int _screenSeq;

    private static readonly object WatchGate = new();
    private static bool _watching;
    private static bool _themeRefreshQueued;
    private static string? _lastAccent;
    private static ThemeVariant? _lastThemeVariant;
    private static DispatcherTimer? _themeDebounce;

    public static event EventHandler? SnapshotChanged;

    public static event EventHandler? RefreshStateChanged;

    public static string SnapshotToken
    {
        get { lock (StateGate) return _snapshotToken; }
    }

    public static bool HasCurrentScreenImage
            => WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.CurrentScreen2);

    public static bool IsRefreshing
    {
        get { lock (StateGate) return _busy; }
    }

    public static string LastRefreshSummary
    {
        get { lock (StateGate) return _lastSummary; }
    }

    public static DateTime? LastRefreshUtc
    {
        get { lock (StateGate) return _lastRefreshUtc; }
    }

    public static void EnsureStartupRefresh()
    {
        EnsureThemeWatch();

        lock (StateGate)
        {
            if (_startupRequested) return;
            _startupRequested = true;
        }

        QueueRefresh(WallpaperRefreshReason.Startup);

        _ = RetryThemeWatchAsync();
    }

    public static async Task CaptureCurrentScreenForShowAsync()
    {
        var settings = Plugin.Settings;
        if (settings is null || (BackgroundKind)settings.BackgroundKind != BackgroundKind.CurrentScreen) return;

        var seq = Interlocked.Increment(ref _screenSeq);

        var screen = ScreenCaptureService.GetPrimaryScreenPixelSize();

        var shouldDownscale = Math.Min(screen.Width, screen.Height) >= TwoKShortSide
                              && settings.WallpaperBlurRadius > LargeBlurRadius;
        var captureWidth = shouldDownscale
            ? ComputeShortSideWidth(screen.Width, screen.Height, OneAndHalfKShortSide)
            : screen.Width;

        var capture = await Task.Run(() => ScreenCaptureService.CapturePrimaryScreen(0.0, captureWidth))
            .ConfigureAwait(false);
        if (capture is null) return;

        Bitmap? preview = null;
        try
        {
            preview = await Task.Run(() => DownscaleToPreview(capture)).ConfigureAwait(false);
        }
        catch
        {
        }

        if (seq != Volatile.Read(ref _screenSeq)
            || (BackgroundKind)settings.BackgroundKind != BackgroundKind.CurrentScreen)
        {
            capture.Dispose();
            preview?.Dispose();
            return;
        }

        try
        {
            WallpaperCacheService.ReplaceCurrentScreenSnapshot(capture, preview);

            lock (StateGate)
            {
                _snapshotToken = WallpaperCacheService.Generation + "|current-screen";
            }

            RaiseSnapshotChanged();
        }
        catch
        {
            capture.Dispose();
            preview?.Dispose();
        }
    }

    private static async Task RetryThemeWatchAsync()
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            lock (WatchGate)
            {
                if (_watching) return;
            }

            await Task.Delay(1000).ConfigureAwait(false);

            try { Dispatcher.UIThread.Post(EnsureThemeWatch); } catch { }
        }
    }

    public static void EnsureThemeWatch()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            try { Dispatcher.UIThread.Post(EnsureThemeWatch); } catch { }
            return;
        }

        lock (WatchGate)
        {
            if (_watching) return;
            if (Application.Current is not { } app) return;

            try
            {
                app.ResourcesChanged += OnApplicationResourcesChanged;
                app.ActualThemeVariantChanged += OnApplicationThemeVariantChanged;
                _watching = true;
                _lastAccent = CiThemeReader.TryReadAccentColor();
                _lastThemeVariant = app.ActualThemeVariant;
            }
            catch
            {

            }
        }
    }

    public static void RequestRefresh(WallpaperRefreshReason reason = WallpaperRefreshReason.Manual)
    {
        EnsureThemeWatch();
        QueueRefresh(reason);
    }

    public static async Task<Bitmap?> PrepareForDisplayAsync(PluginSettings? settings)
    {
        EnsureThemeWatch();
        if (settings is null) return null;

        var slot = ResolveDisplaySlot(settings);
        if (slot is null) return null;

        var baseWidth = WallpaperCacheService.SnapshotPixelWidth(slot.Value);
        if (baseWidth <= 0) return null;

        var screenWidth = Math.Max(1, ScreenCaptureService.GetPrimaryScreenPixelSize().Width);
        var radiusInPixels = settings.WallpaperBlurRadius * baseWidth / screenWidth;
        return await BlurSlotAsync(slot.Value, baseWidth, radiusInPixels, "display").ConfigureAwait(false);
    }

    public static async Task<Bitmap?> PreparePreviewAsync(PluginSettings? settings)
    {
        EnsureThemeWatch();
        if (settings is null) return null;

        var slot = ResolvePreviewSlot(settings);
        if (slot is null) return null;

        var baseWidth = WallpaperCacheService.SnapshotPixelWidth(slot.Value);
        if (baseWidth <= 0) return null;

        var screenWidth = Math.Max(1, ScreenCaptureService.GetPrimaryScreenPixelSize().Width);
        var radiusInPixels = settings.WallpaperBlurRadius * baseWidth / screenWidth;
        return await BlurSlotAsync(slot.Value, baseWidth, radiusInPixels, "preview").ConfigureAwait(false);
    }

    private static WallpaperPixelSlot? ResolveDisplaySlot(PluginSettings settings)
    {
        var kind = (BackgroundKind)settings.BackgroundKind;

        if (kind == BackgroundKind.Wallpaper)
            return WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.Image2)
                ? WallpaperPixelSlot.Image2
                : WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.Image1)
                    ? WallpaperPixelSlot.Image1
                    : null;

        if (kind == BackgroundKind.CurrentScreen)
        {

            return WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.CurrentScreen2)
                            ? WallpaperPixelSlot.CurrentScreen2
                            : null;
        }

        return null;
    }

    private static WallpaperPixelSlot? ResolvePreviewSlot(PluginSettings settings)
    {
        var kind = (BackgroundKind)settings.BackgroundKind;

        if (kind == BackgroundKind.CurrentScreen)
            return WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.CurrentScreen3)
                ? WallpaperPixelSlot.CurrentScreen3
                : null;

        if (WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.Image3))
            return WallpaperPixelSlot.Image3;

        return null;
    }

    private static async Task<Bitmap?> BlurSlotAsync(WallpaperPixelSlot slot, int baseWidth, double radiusInPixels, string purpose)
    {
        var generation = WallpaperCacheService.Generation;
        var radius = Math.Clamp((int)Math.Round(radiusInPixels), 0, StackBlur.MaxRadius);
        var key = purpose + "|" + generation + "|" + slot + "|" + baseWidth + "|" + radius;

        return await Task.Run(() =>
                {
                    if (WallpaperCacheService.TryGetProcessed(key) is { } cached) return cached;

                    var source = WallpaperCacheService.CloneSnapshot(slot);
                    if (source is null) return null;

                    if (radius <= 0)
                        return WallpaperCacheService.StoreProcessed(key, source);

                    try
                    {
                        var blurred = ImageBlur.Blur(source, radius);
                        source.Dispose();
                        if (blurred is null) return null;
                        return WallpaperCacheService.StoreProcessed(key, blurred);
                    }
                    catch
                    {
                        try { source.Dispose(); } catch { }
                        return null;
                    }
                }).ConfigureAwait(false);
    }

    private static void QueueRefresh(WallpaperRefreshReason reason)
    {
        lock (StateGate)
        {
            _pendingRefresh = true;
            _pendingReason = reason;
            if (_worker is not null) return;
            _worker = Task.Run(RunWorkerAsync);
        }
    }

    private static async Task RunWorkerAsync()
    {
        while (true)
        {
            WallpaperRefreshReason reason;
            lock (StateGate)
            {
                if (!_pendingRefresh)
                {
                    _worker = null;
                    return;
                }
                _pendingRefresh = false;
                reason = _pendingReason;
                _busy = true;
            }

            RaiseRefreshStateChanged();

            var ok = false;
            var summary = "获取壁纸失败";
            try
            {
                (ok, summary) = await RefreshCoreAsync(reason).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                summary = "获取壁纸失败：" + ex.Message;
            }

            lock (StateGate)
            {
                _busy = false;
                _lastSummary = summary;
                _lastRefreshUtc = DateTime.Now;
            }

            RaiseRefreshStateChanged();
            if (ok) RaiseSnapshotChanged();
        }
    }

    private static async Task<(bool Ok, string Summary)> RefreshCoreAsync(WallpaperRefreshReason reason)
    {
        var settings = Plugin.Settings;
        var kind = settings is null ? BackgroundKind.Wallpaper : (BackgroundKind)settings.BackgroundKind;
        var blurRadius = settings?.WallpaperBlurRadius ?? 24;
        var screen = ScreenCaptureService.GetPrimaryScreenPixelSize();
        var screenWidth = Math.Max(1, screen.Width);
        var wantsCurrentScreen = kind == BackgroundKind.CurrentScreen;

        if (wantsCurrentScreen && reason != WallpaperRefreshReason.Manual)
            return (false, "当前画面会在下次打开大屏时自动截取");

        if (wantsCurrentScreen && !CanCaptureScreen())
            return (false, WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.CurrentScreen2)
                ? "大屏正在显示或系统不支持截屏，已保留上一次的当前画面（关掉大屏后再刷新）"
                : "大屏正在显示或系统不支持截屏，暂时还没取到当前画面（关掉大屏后再刷新）");

        var images = new Dictionary<WallpaperPixelSlot, Bitmap>();
        var parts = new List<string>();
        string? currentScreenDetail = null;

        try
        {

            var wallpaperPath = GetWallpaperPath();
            if (!string.IsNullOrWhiteSpace(wallpaperPath))
            {
                var wallpaper = await Task.Run(() => BuildWallpaperImage(wallpaperPath, blurRadius, screenWidth))
                    .ConfigureAwait(false);
                if (wallpaper.Bitmap is not null)
                {
                    images[wallpaper.Slot] = wallpaper.Bitmap;
                    if (wallpaper.Preview is not null) images[WallpaperPixelSlot.Image3] = wallpaper.Preview;
                    parts.Add(wallpaper.Detail);
                }
            }

            if (wantsCurrentScreen && CanCaptureScreen())
            {

                var shouldDownscale = Math.Min(screen.Width, screen.Height) >= TwoKShortSide
                                                      && blurRadius > LargeBlurRadius;
                var captureWidth = shouldDownscale
                    ? ComputeShortSideWidth(screen.Width, screen.Height, OneAndHalfKShortSide)
                    : screen.Width;

                var capture = await Task.Run(() => ScreenCaptureService.CapturePrimaryScreen(0.0, captureWidth))
                    .ConfigureAwait(false);
                if (capture is not null)
                {
                    images[WallpaperPixelSlot.CurrentScreen2] = capture;
                    var preview = await Task.Run(() => DownscaleToPreview(capture)).ConfigureAwait(false);
                    if (preview is not null) images[WallpaperPixelSlot.CurrentScreen3] = preview;
                    currentScreenDetail = shouldDownscale
                        ? $"当前画面 {screen.Width}×{screen.Height} → 1.5K {capture.PixelSize.Width}×{capture.PixelSize.Height}"
                        : $"当前画面 {capture.PixelSize.Width}×{capture.PixelSize.Height}";
                    parts.Add(currentScreenDetail);
                }
                else if (WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.CurrentScreen2))
                {

                    foreach (var bitmap in images.Values)
                    {
                        try { bitmap.Dispose(); } catch { }
                    }

                    return (false, "截屏失败，已保留上一次的当前画面");
                }
            }
        }
        catch
        {

            foreach (var bitmap in images.Values)
            {
                try { bitmap.Dispose(); } catch { }
            }

            return (false, "获取背景图失败，已保持纯色底");
        }

        if (images.Count == 0)
        {

            return (false, "没取到可用的背景图，继续使用上一次的背景图（如有）");
        }

        try
        {
            WallpaperCacheService.ReplaceSnapshot(images);
        }
        catch
        {
            foreach (var bitmap in images.Values)
            {
                try { bitmap.Dispose(); } catch { }
            }

            return (false, "壁纸缓存更新失败");
        }

        lock (StateGate)
        {
            _snapshotToken = WallpaperCacheService.Generation + "|" + reason;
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

    private readonly struct WallpaperBuildResult
    {
        public WallpaperBuildResult(WallpaperPixelSlot slot, Bitmap? bitmap, Bitmap? preview, string detail)
        {
            Slot = slot;
            Bitmap = bitmap;
            Preview = preview;
            Detail = detail;
        }

        public WallpaperPixelSlot Slot { get; }

        public Bitmap? Bitmap { get; }

        public Bitmap? Preview { get; }

        public string Detail { get; }
    }

    private static WallpaperBuildResult BuildWallpaperImage(string path, double blurRadius, int screenPixelWidth)
    {
        var knownSize = TryGetPixelSize(path, out var sourceWidth, out var sourceHeight)
                        && sourceWidth > 0 && sourceHeight > 0;

        if (!knownSize)
        {

            var fallback = LoadWallpaper(path, screenPixelWidth);
            if (fallback is null) return new WallpaperBuildResult(WallpaperPixelSlot.Image1, null, null, "");

            var fallbackPreview = DownscaleToPreview(fallback);
            return new WallpaperBuildResult(WallpaperPixelSlot.Image1, fallback, fallbackPreview,
                $"壁纸 {fallback.PixelSize.Width}×{fallback.PixelSize.Height}");
        }

        var shortSide = Math.Min(sourceWidth, sourceHeight);
        var shouldDownscale = shortSide >= TwoKShortSide && blurRadius > LargeBlurRadius;
        var slot = shouldDownscale ? WallpaperPixelSlot.Image2 : WallpaperPixelSlot.Image1;
        var decodeWidth = shouldDownscale
            ? ComputeShortSideWidth(sourceWidth, sourceHeight, OneAndHalfKShortSide)
            : Math.Min(sourceWidth, screenPixelWidth);

        var bitmap = LoadWallpaper(path, decodeWidth);
        if (bitmap is null)
        {

            bitmap = LoadWallpaper(path, Math.Min(sourceWidth, screenPixelWidth));
            if (bitmap is null) return new WallpaperBuildResult(slot, null, null, "");
            slot = WallpaperPixelSlot.Image1;
        }

        var preview = DownscaleToPreview(bitmap);
        var detail = shouldDownscale
            ? $"壁纸 {sourceWidth}×{sourceHeight} → 1.5K {bitmap.PixelSize.Width}×{bitmap.PixelSize.Height}"
            : $"壁纸 {bitmap.PixelSize.Width}×{bitmap.PixelSize.Height}";
        return new WallpaperBuildResult(slot, bitmap, preview, detail);
    }

    private static int ComputeShortSideWidth(int width, int height, int targetShortSide)
    {
        if (width <= 0 || height <= 0) return targetShortSide;

        if (width <= height) return Math.Min(width, targetShortSide);

        var targetWidth = (int)Math.Round(targetShortSide * (double)width / height);
        return Math.Max(1, Math.Min(width, targetWidth));
    }

    private static Bitmap? DownscaleToPreview(Bitmap baseImage)
    {
        try
        {
            var size = baseImage.PixelSize;
            var width = Math.Max(8, (int)Math.Round(size.Width * PluginSettings.PreviewRenderScale));
            var height = Math.Max(8, (int)Math.Round(size.Height * PluginSettings.PreviewRenderScale));
            return Downscale(baseImage, width, height);
        }
        catch
        {
            return null;
        }
    }

    private static unsafe Bitmap? Downscale(Bitmap source, int targetWidth, int targetHeight)
    {
        if (targetWidth < 1 || targetHeight < 1) return null;

        var sourceSize = source.PixelSize;
        var sourceWidth = sourceSize.Width;
        var sourceHeight = sourceSize.Height;
        if (sourceWidth < 1 || sourceHeight < 1) return null;
        if (targetWidth >= sourceWidth || targetHeight >= sourceHeight) return WallpaperCacheService.CloneBitmap(source);

        var sourceStride = sourceWidth * 4;
        var sourceBytes = new byte[(long)sourceStride * sourceHeight];

        try
        {
            fixed (byte* sourcePointer = sourceBytes)
            {

                source.CopyPixels(new PixelRect(0, 0, sourceWidth, sourceHeight),
                                    (IntPtr)sourcePointer, sourceBytes.Length, sourceStride);

                var result = new WriteableBitmap(new PixelSize(targetWidth, targetHeight), new Vector(96, 96),
                    PixelFormat.Bgra8888, AlphaFormat.Premul);

                try
                {
                    using var frame = result.Lock();
                    var destination = (byte*)frame.Address;
                    var destinationStride = frame.RowBytes;

                    for (var y = 0; y < targetHeight; y++)
                    {
                        var sourceY0 = (int)((long)y * sourceHeight / targetHeight);
                        var sourceY1 = Math.Max(sourceY0 + 1, (int)((long)(y + 1) * sourceHeight / targetHeight));
                        var destinationRow = destination + (long)y * destinationStride;

                        for (var x = 0; x < targetWidth; x++)
                        {
                            var sourceX0 = (int)((long)x * sourceWidth / targetWidth);
                            var sourceX1 = Math.Max(sourceX0 + 1, (int)((long)(x + 1) * sourceWidth / targetWidth));

                            long blue = 0, green = 0, red = 0, alpha = 0;
                            var count = 0;

                            var sourceRow = sourcePointer + (long)sourceY0 * sourceStride;
                            for (var sourceY = sourceY0; sourceY < sourceY1; sourceY++)
                            {
                                var pixel = sourceRow + (long)sourceX0 * 4;
                                for (var sourceX = sourceX0; sourceX < sourceX1; sourceX++)
                                {
                                    blue += pixel[0];
                                    green += pixel[1];
                                    red += pixel[2];
                                    alpha += pixel[3];
                                    pixel += 4;
                                    count++;
                                }

                                sourceRow += sourceStride;
                            }

                            if (count <= 0) count = 1;
                            var destinationPixel = destinationRow + (long)x * 4;
                            destinationPixel[0] = (byte)(blue / count);
                            destinationPixel[1] = (byte)(green / count);
                            destinationPixel[2] = (byte)(red / count);
                            destinationPixel[3] = (byte)(alpha / count);
                        }
                    }

                    return result;
                }
                catch
                {
                    result.Dispose();
                    return null;
                }
            }
        }
        catch
        {
            return null;
        }
    }

    private static bool CanCaptureScreen()
    {
        try
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                foreach (var window in desktop.Windows)
                {
                    if (window is FullScreenClockWindow { IsVisible: true }) return false;
                }
            }

            return ScreenCaptureService.GetPrimaryScreenPixelSize().Width > 0;
        }
        catch
        {
            return false;
        }
    }

    private static void RaiseSnapshotChanged()
    {
        try
        {
            if (Dispatcher.UIThread.CheckAccess())
                SnapshotChanged?.Invoke(null, EventArgs.Empty);
            else
                Dispatcher.UIThread.Post(() => SnapshotChanged?.Invoke(null, EventArgs.Empty),
                    DispatcherPriority.Background);
        }
        catch
        {

        }
    }

    private static void RaiseRefreshStateChanged()
    {
        try
        {
            if (Dispatcher.UIThread.CheckAccess())
                RefreshStateChanged?.Invoke(null, EventArgs.Empty);
            else
                Dispatcher.UIThread.Post(() => RefreshStateChanged?.Invoke(null, EventArgs.Empty),
                    DispatcherPriority.Background);
        }
        catch
        {
        }
    }

    private static void OnApplicationResourcesChanged(object? sender, ResourcesChangedEventArgs e)
            => ScheduleThemeRefresh();

    private static void OnApplicationThemeVariantChanged(object? sender, EventArgs e)
        => ScheduleThemeRefresh();

    private static void ScheduleThemeRefresh()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            try { Dispatcher.UIThread.Post(ScheduleThemeRefresh); } catch { }
            return;
        }

        try
        {

            CiThemeReader.Invalidate();
            var accent = CiThemeReader.TryReadAccentColor();
            var variant = Application.Current?.ActualThemeVariant;

            lock (WatchGate)
            {
                if (accent == _lastAccent && Equals(variant, _lastThemeVariant)) return;
                _lastAccent = accent;
                _lastThemeVariant = variant;

                if (_themeDebounce is null)
                {
                    _themeDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                    _themeDebounce.Tick += (_, _) =>
                    {
                        _themeDebounce?.Stop();
                        lock (WatchGate)
                        {
                            if (!_themeRefreshQueued) return;
                            _themeRefreshQueued = false;
                        }
                        QueueRefresh(WallpaperRefreshReason.ThemeChanged);
                    };
                }

                _themeRefreshQueued = true;
                _themeDebounce.Stop();
                _themeDebounce.Start();
            }
        }
        catch
        {

        }
    }

    public static string? GetWallpaperPath()
    {
        try
        {
            var fromSpi = ReadFromSystemParameters();
            if (!string.IsNullOrWhiteSpace(fromSpi)) return fromSpi;
        }
        catch
        {

        }

        try
        {
            return ReadFromRegistry();
        }
        catch
        {
            return null;
        }
    }

    private static unsafe string? ReadFromSystemParameters()
    {
        var buffer = new char[WallpaperPathCapacity];
        fixed (char* p = buffer)
        {

            if (!SystemParametersInfo(SpiGetDeskWallpaper, (uint)buffer.Length, p, 0))
                return null;
        }

        var end = Array.IndexOf(buffer, '\0');
        var text = end < 0 ? new string(buffer) : new string(buffer, 0, end);
        return NormalizePath(text);
    }

    private static string? ReadFromRegistry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(DesktopKeyPath);
        if (key?.GetValue(WallpaperValueName) is not string raw) return null;
        return NormalizePath(raw);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool SystemParametersInfo(uint action, uint param, char* buffer, uint winIni);

    private static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        var text = path.Trim().Trim('"');
        if (text.Length == 0) return null;

        try
        {
            text = Environment.ExpandEnvironmentVariables(text);
        }
        catch
        {

        }

        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    public static Bitmap? LoadWallpaper(string path, int targetWidth)
    {
        if (string.IsNullOrWhiteSpace(path) || targetWidth < 1) return null;

        try
        {
            using var stream = File.OpenRead(path);

            var decodeWidth = targetWidth;
            if (TryGetPixelSize(path, out var sourceWidth, out _) && sourceWidth > 0 && sourceWidth < decodeWidth)
                decodeWidth = sourceWidth;

            return Bitmap.DecodeToWidth(stream, decodeWidth, BitmapInterpolationMode.HighQuality);
        }
        catch
        {

            return null;
        }
    }

    public static bool TryGetPixelSize(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            using var stream = File.OpenRead(path);
            return TryReadPixelSize(stream, out width, out height);
        }
        catch
        {
            return false;
        }
    }

    private const int HeaderProbeBytes = 256 * 1024;

    private static bool TryReadPixelSize(Stream stream, out int width, out int height)
    {
        width = 0;
        height = 0;

        try
        {
            var buffer = new byte[HeaderProbeBytes];
            var read = 0;
            while (read < buffer.Length)
            {
                var chunk = stream.Read(buffer, read, buffer.Length - read);
                if (chunk <= 0) break;
                read += chunk;
            }

            if (read < 16) return false;

            if (buffer[0] == 0x89 && buffer[1] == 0x50 && buffer[2] == 0x4E && buffer[3] == 0x47)
            {
                if (read < 24) return false;
                width = ReadBigEndian32(buffer, 16);
                height = ReadBigEndian32(buffer, 20);
                return width > 0 && height > 0;
            }

            if (buffer[0] == (byte)'G' && buffer[1] == (byte)'I' && buffer[2] == (byte)'F')
            {
                width = buffer[6] | (buffer[7] << 8);
                height = buffer[8] | (buffer[9] << 8);
                return width > 0 && height > 0;
            }

            if (buffer[0] == (byte)'B' && buffer[1] == (byte)'M')
            {
                if (read < 26) return false;
                width = Math.Abs(BitConverter.ToInt32(buffer, 18));
                height = Math.Abs(BitConverter.ToInt32(buffer, 22));
                return width > 0 && height > 0;
            }

            if (buffer[0] == (byte)'R' && buffer[1] == (byte)'I' && buffer[2] == (byte)'F' && buffer[3] == (byte)'F'
                            && buffer[8] == (byte)'W' && buffer[9] == (byte)'E' && buffer[10] == (byte)'B' && buffer[11] == (byte)'P')
                return TryReadWebpSize(buffer, read, out width, out height);

            if (buffer[0] == 0xFF && buffer[1] == 0xD8)
                return TryReadJpegSize(buffer, read, out width, out height);

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static int ReadBigEndian32(byte[] buffer, int offset)
        => (buffer[offset] << 24) | (buffer[offset + 1] << 16) | (buffer[offset + 2] << 8) | buffer[offset + 3];

    private static bool TryReadJpegSize(byte[] buffer, int length, out int width, out int height)
    {
        width = 0;
        height = 0;

        var index = 2;
        while (index + 8 < length)
        {
            if (buffer[index] != 0xFF)
            {
                index++;
                continue;
            }

            var marker = buffer[index + 1];
            if (marker == 0xFF)
            {
                index++;
                continue;
            }

            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                index += 2;
                continue;
            }

            if (marker == 0xD9 || marker == 0xDA) return false;

            var segmentLength = (buffer[index + 2] << 8) | buffer[index + 3];
            if (segmentLength < 2) return false;

            var isStartOfFrame = marker >= 0xC0 && marker <= 0xCF
                                 && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (isStartOfFrame)
            {
                height = (buffer[index + 5] << 8) | buffer[index + 6];
                width = (buffer[index + 7] << 8) | buffer[index + 8];
                return width > 0 && height > 0;
            }

            index += 2 + segmentLength;
        }

        return false;
    }

    private static bool TryReadWebpSize(byte[] buffer, int length, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (length < 30) return false;

        if (buffer[12] == (byte)'V' && buffer[13] == (byte)'P' && buffer[14] == (byte)'8' && buffer[15] == (byte)'X')
        {
            width = 1 + (buffer[24] | (buffer[25] << 8) | (buffer[26] << 16));
            height = 1 + (buffer[27] | (buffer[28] << 8) | (buffer[29] << 16));
            return width > 0 && height > 0;
        }

        if (buffer[12] == (byte)'V' && buffer[13] == (byte)'P' && buffer[14] == (byte)'8' && buffer[15] == (byte)' ')
        {
            if (length < 30 || buffer[23] != 0x9D || buffer[24] != 0x01 || buffer[25] != 0x2A) return false;
            width = (buffer[26] | (buffer[27] << 8)) & 0x3FFF;
            height = (buffer[28] | (buffer[29] << 8)) & 0x3FFF;
            return width > 0 && height > 0;
        }

        if (buffer[12] == (byte)'V' && buffer[13] == (byte)'P' && buffer[14] == (byte)'8' && buffer[15] == (byte)'L')
        {
            if (buffer[20] != 0x2F) return false;
            var bits = (uint)(buffer[21] | (buffer[22] << 8) | (buffer[23] << 16) | (buffer[24] << 24));
            width = (int)(bits & 0x3FFF) + 1;
            height = (int)((bits >> 14) & 0x3FFF) + 1;
            return width > 0 && height > 0;
        }

        return false;
    }
}
