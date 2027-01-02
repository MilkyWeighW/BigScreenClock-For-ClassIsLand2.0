using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Views;

/// <summary>
/// 为所有毛玻璃文字组件共享一份低分辨率背景纹理：
/// 只有背景画面、背景设置或画布比例变化时才重新生成，避免每个组件各自重复采样与模糊。
/// </summary>
internal sealed class GlassBackdropProvider
{
    private const int MaxTextureSide = 384;

    private readonly BackgroundLayer _backgroundLayer;

    private Bitmap? _sourceBitmap;
    private uint[]? _sourcePixels;
    private int _sourceWidth;
    private int _sourceHeight;

    private WriteableBitmap? _texture;
    private bool _disposed;
    private bool _building;
    private bool _hasPending;
    private long _generation;
    private Request? _pendingRequest;
    private RequestKey? _lastKey;
    private TaskCompletionSource _idleSignal = CompletedSignal();

    private static TaskCompletionSource CompletedSignal()
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        signal.SetResult();
        return signal;
    }

    public GlassBackdropProvider(BackgroundLayer backgroundLayer)
    {
        _backgroundLayer = backgroundLayer;
    }

    public WriteableBitmap? Texture => _texture;

    public event EventHandler? TextureChanged;

    public void Update(PluginSettings? settings, Size surfaceSize)
    {
        if (_disposed) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Update(settings, surfaceSize), DispatcherPriority.Background);
            return;
        }

        if (settings is null || surfaceSize.Width <= 0 || surfaceSize.Height <= 0)
        {
            Clear();
            return;
        }

        var sourceBitmap = _backgroundLayer.CurrentTargetBitmap;
        CacheSourcePixels(sourceBitmap);

        var aspect = surfaceSize.Width / surfaceSize.Height;
        int textureWidth;
        int textureHeight;
        if (aspect >= 1)
        {
            textureWidth = MaxTextureSide;
            textureHeight = Math.Max(1, (int)Math.Round(MaxTextureSide / aspect));
        }
        else
        {
            textureHeight = MaxTextureSide;
            textureWidth = Math.Max(1, (int)Math.Round(MaxTextureSide * aspect));
        }

        var solid = ParseArgb(settings.BackgroundColor, 0xFF000000u);
        var tint = ParseArgb(settings.BaseLayer?.TintColor, 0x00000000u);
        var stretch = _backgroundLayer.CurrentImageStretch;
        var dim = settings.BackgroundDim;
        var tintStrength = settings.BaseLayer?.TintStrength ?? 0;
        var zoom = Math.Max(1.0, _backgroundLayer.ConfiguredZoom);
        var key = new RequestKey(sourceBitmap, textureWidth, textureHeight, stretch, zoom,
            solid, dim, tint, tintStrength);
        if (Equals(key, _lastKey) && (_building || _texture is not null)) return;
        _lastKey = key;
        if (!_building && !_hasPending)
            _idleSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingRequest = new Request(
            _generation,
            _sourcePixels,
            _sourceWidth,
            _sourceHeight,
            textureWidth,
            textureHeight,
            stretch,
            zoom,
            solid,
            dim,
            tint,
            tintStrength);
        _hasPending = true;
        if (_building) return;

        StartNextBuild();
    }

    public void Clear()
    {
        if (_disposed) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Clear, DispatcherPriority.Background);
            return;
        }

        _pendingRequest = null;
        _hasPending = false;
        _generation++;
        _sourceBitmap = null;
        _sourcePixels = null;
        _sourceWidth = 0;
        _sourceHeight = 0;
        _lastKey = null;
        if (!_building) _idleSignal.TrySetResult();

        if (_texture is null) return;
        var old = _texture;
        _texture = null;
        TextureChanged?.Invoke(this, EventArgs.Empty);
        DisposeLater(old);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pendingRequest = null;
        _hasPending = false;
        _sourceBitmap = null;
        _sourcePixels = null;
        _lastKey = null;
        _idleSignal.TrySetResult();
        var texture = _texture;
        _texture = null;
        if (texture is not null) DisposeLater(texture);
    }

    private void StartNextBuild()
    {
        if (_disposed || !_hasPending)
        {
            _building = false;
            return;
        }

        var request = _pendingRequest;
        _pendingRequest = null;
        _hasPending = false;
        if (request is null)
        {
            _building = false;
            return;
        }

        _building = true;
        _ = Task.Run(() => GlassTextureBuilder.Build(
                request.SourcePixels,
                request.SourceWidth,
                request.SourceHeight,
                request.TextureWidth,
                request.TextureHeight,
                request.Stretch,
                request.Zoom,
                request.SolidArgb,
                request.DimPercent,
                request.TintArgb,
                request.TintStrengthPercent))
            .ContinueWith(task =>
            {
                Dispatcher.UIThread.Post(() => OnBuildCompleted(request, task), DispatcherPriority.Background);
            }, TaskScheduler.Default);
    }

    private void OnBuildCompleted(Request request, Task<uint[]> task)
    {
        if (_disposed)
        {
            _building = false;
            return;
        }

        if (task.IsCompletedSuccessfully && !_hasPending && request.Generation == _generation)
            ApplyTexture(request, task.Result);
        else if (!task.IsCompletedSuccessfully)
            _lastKey = null;

        if (_hasPending)
        {
            StartNextBuild();
        }
        else
        {
            _building = false;
            _idleSignal.TrySetResult();
        }
    }

    private void ApplyTexture(Request request, uint[] pixels)
    {
        var next = CreateBitmap(pixels, request.TextureWidth, request.TextureHeight);
        if (next is null)
        {
            _lastKey = null;
            return;
        }

        var old = _texture;
        _texture = next;
        TextureChanged?.Invoke(this, EventArgs.Empty);
        if (old is not null) DisposeLater(old);
    }

    private void CacheSourcePixels(Bitmap? bitmap)
    {
        if (ReferenceEquals(bitmap, _sourceBitmap)) return;

        _sourceBitmap = bitmap;
        _sourcePixels = null;
        _sourceWidth = 0;
        _sourceHeight = 0;

        if (bitmap is null) return;

        try
        {
            var size = bitmap.PixelSize;
            if (size.Width < 1 || size.Height < 1) return;

            var count = checked(size.Width * size.Height);
            var pixels = new uint[count];
            unsafe
            {
                fixed (uint* buffer = pixels)
                {
                    bitmap.CopyPixels(new PixelRect(0, 0, size.Width, size.Height),
                        (IntPtr)buffer, count * 4, size.Width * 4);
                }
            }

            _sourcePixels = pixels;
            _sourceWidth = size.Width;
            _sourceHeight = size.Height;
        }
        catch
        {
            _sourcePixels = null;
            _sourceWidth = 0;
            _sourceHeight = 0;
        }
    }

    private static WriteableBitmap? CreateBitmap(uint[] pixels, int width, int height)
    {
        if (width < 1 || height < 1 || pixels.Length < width * height) return null;
        WriteableBitmap? bitmap = null;
        try
        {
            bitmap = new WriteableBitmap(
                new PixelSize(width, height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Premul);
            using var buffer = bitmap.Lock();
            var rowBytes = width * 4;
            unsafe
            {
                fixed (uint* source = pixels)
                {
                    var src = (byte*)source;
                    var destination = (byte*)buffer.Address;
                    for (var y = 0; y < height; y++)
                    {
                        Buffer.MemoryCopy(
                            src + (long)y * rowBytes,
                            destination + (long)y * buffer.RowBytes,
                            rowBytes, rowBytes);
                    }
                }
            }

            return bitmap;
        }
        catch
        {
            bitmap?.Dispose();
            return null;
        }
    }

    /// <summary>等待当前纹理构建完成（用于入场前确保毛玻璃纹理就绪），超时后放弃等待。</summary>
    public async Task WaitForReadyAsync(TimeSpan timeout)
    {
        if (_disposed || (!_building && !_hasPending)) return;
        var signal = _idleSignal.Task;
        var timeoutTask = Task.Delay(timeout);
        await Task.WhenAny(signal, timeoutTask).ConfigureAwait(true);
    }

    private static void DisposeLater(Bitmap bitmap)
    {
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                try { bitmap.Dispose(); } catch { /* 派发执行时源位图可能已被提前释放,释放失败仅延迟回收 */ }
            }, DispatcherPriority.ContextIdle);
        }
        catch
        {
            try { bitmap.Dispose(); } catch { /* 无法投递到 UI 线程时同步释放;失败同样仅延迟回收 */ }
        }
    }

    private static uint ParseArgb(string? hex, uint fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        return Color.TryParse(hex, out var color)
            ? ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B
            : fallback;
    }

    private sealed record RequestKey(
        Bitmap? SourceBitmap,
        int TextureWidth,
        int TextureHeight,
        Stretch Stretch,
        double Zoom,
        uint SolidArgb,
        double DimPercent,
        uint TintArgb,
        double TintStrengthPercent);

    private sealed record Request(
        long Generation,
        uint[]? SourcePixels,
        int SourceWidth,
        int SourceHeight,
        int TextureWidth,
        int TextureHeight,
        Stretch Stretch,
        double Zoom,
        uint SolidArgb,
        double DimPercent,
        uint TintArgb,
        double TintStrengthPercent);
}
