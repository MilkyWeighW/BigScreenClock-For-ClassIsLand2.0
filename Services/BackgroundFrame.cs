using System.Runtime.InteropServices;
using Avalonia;
using LargeScreenClockRevived.Helpers;

namespace LargeScreenClockRevived.Services;

public enum BackgroundFrameSlot
{
    Wallpaper,
    WallpaperPreview,
    CurrentScreen,
    CurrentScreenPreview,
}

public sealed class BackgroundFrame
{
    private readonly byte[] _pixels;

    public BackgroundFrame(int width, int height, byte[] pixels)
    {
        if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width));
        var required = checked(width * height * 4);
        if (pixels.Length < required) throw new ArgumentException("像素缓冲区长度不足", nameof(pixels));
        if (pixels.Length != required) Array.Resize(ref pixels, required);
        Width = width;
        Height = height;
        _pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    public int Stride => Width * 4;

    public ReadOnlyMemory<byte> Pixels => _pixels;

    public PixelSize PixelSize => new(Width, Height);

    internal byte[] WritablePixels => _pixels;

    public BackgroundFrame Clone() => new(Width, Height, (byte[])_pixels.Clone());
}

public static class BackgroundFrameOperations
{
    public static BackgroundFrame Downscale(BackgroundFrame source, int targetWidth, int targetHeight)
    {
        if (targetWidth < 1 || targetHeight < 1) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        if (targetWidth >= source.Width || targetHeight >= source.Height) return source.Clone();

        var destination = new byte[checked(targetWidth * targetHeight * 4)];
        var sourcePixels = source.Pixels.Span;
        var sourceStride = source.Stride;

        for (var y = 0; y < targetHeight; y++)
        {
            var sourceY0 = (int)((long)y * source.Height / targetHeight);
            var sourceY1 = Math.Max(sourceY0 + 1, (int)((long)(y + 1) * source.Height / targetHeight));
            var destinationRow = y * targetWidth * 4;

            for (var x = 0; x < targetWidth; x++)
            {
                var sourceX0 = (int)((long)x * source.Width / targetWidth);
                var sourceX1 = Math.Max(sourceX0 + 1, (int)((long)(x + 1) * source.Width / targetWidth));

                long blue = 0, green = 0, red = 0, alpha = 0;
                var count = 0;

                for (var sy = sourceY0; sy < sourceY1; sy++)
                {
                    var rowStart = sy * sourceStride;
                    for (var sx = sourceX0; sx < sourceX1; sx++)
                    {
                        var index = rowStart + sx * 4;
                        blue += sourcePixels[index];
                        green += sourcePixels[index + 1];
                        red += sourcePixels[index + 2];
                        alpha += sourcePixels[index + 3];
                        count++;
                    }
                }

                if (count <= 0) count = 1;
                var destinationIndex = destinationRow + x * 4;
                destination[destinationIndex] = (byte)(blue / count);
                destination[destinationIndex + 1] = (byte)(green / count);
                destination[destinationIndex + 2] = (byte)(red / count);
                destination[destinationIndex + 3] = (byte)(alpha / count);
            }
        }

        return new BackgroundFrame(targetWidth, targetHeight, destination);
    }

    public static BackgroundFrame? Blur(BackgroundFrame source, int radius, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Width < 2 || source.Height < 2) return null;

        var count = checked(source.Width * source.Height);
        var pixels = new uint[count];
        MemoryMarshal.Cast<byte, uint>(source.Pixels.Span).CopyTo(pixels);

        var clampedRadius = Math.Clamp(radius, 0, StackBlur.MaxRadius);
        if (clampedRadius > 0)
            StackBlur.Apply(pixels, source.Width, source.Height, clampedRadius);

        cancellationToken.ThrowIfCancellationRequested();
        var bytes = new byte[checked(count * 4)];
        MemoryMarshal.AsBytes(pixels.AsSpan()).CopyTo(bytes);
        return new BackgroundFrame(source.Width, source.Height, bytes);
    }
}
