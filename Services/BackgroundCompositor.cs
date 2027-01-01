using Avalonia;
using Avalonia.Media.Imaging;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public interface IBackgroundCompositor
{
    BackgroundFrame? Decode(string path, int targetWidth, CancellationToken cancellationToken = default);

    BackgroundFrame Downscale(BackgroundFrame source, int targetWidth, int targetHeight, CancellationToken cancellationToken = default);

    BackgroundFrame DownscaleToPreview(BackgroundFrame source, CancellationToken cancellationToken = default);

    BackgroundFrame? Blur(BackgroundFrame source, int radius, CancellationToken cancellationToken = default);
}

public sealed class BackgroundCompositor : IBackgroundCompositor
{
    public const int TwoKShortSide = 1440;
    public const int OneAndHalfKShortSide = 1080;
    public const double PreviewRenderScale = 0.2;

    public BackgroundFrame? Decode(string path, int targetWidth, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path) || targetWidth < 1) return null;
        try
        {
            using var stream = File.OpenRead(path);
            using var bitmap = Bitmap.DecodeToWidth(
                stream,
                targetWidth,
                BitmapInterpolationMode.HighQuality);
            cancellationToken.ThrowIfCancellationRequested();
            return ToFrame(bitmap);
        }
        catch
        {
            return null;
        }
    }

    public BackgroundFrame Downscale(
        BackgroundFrame source,
        int targetWidth,
        int targetHeight,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return BackgroundFrameOperations.Downscale(source, targetWidth, targetHeight);
    }

    public BackgroundFrame DownscaleToPreview(BackgroundFrame source, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var width = Math.Max(8, (int)Math.Round(source.Width * PreviewRenderScale));
        var height = Math.Max(8, (int)Math.Round(source.Height * PreviewRenderScale));
        return BackgroundFrameOperations.Downscale(source, width, height);
    }

    public BackgroundFrame? Blur(BackgroundFrame source, int radius, CancellationToken cancellationToken = default)
        => BackgroundFrameOperations.Blur(source, radius, cancellationToken);

    public static int ComputeShortSideWidth(int width, int height, int targetShortSide)
    {
        if (width <= 0 || height <= 0) return targetShortSide;
        if (width <= height) return Math.Min(width, targetShortSide);
        var targetWidth = (int)Math.Round(targetShortSide * (double)width / height);
        return Math.Max(1, Math.Min(width, targetWidth));
    }

    public static bool ShouldDownscale(int width, int height, double blurRadius)
        => Math.Min(width, height) >= TwoKShortSide && blurRadius > 14.0;

    private static BackgroundFrame? ToFrame(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        if (size.Width < 1 || size.Height < 1) return null;
        var stride = size.Width * 4;
        var pixels = new byte[checked(stride * size.Height)];
        try
        {
            unsafe
            {
                fixed (byte* pointer = pixels)
                {
                    bitmap.CopyPixels(
                        new PixelRect(0, 0, size.Width, size.Height),
                        (IntPtr)pointer,
                        pixels.Length,
                        stride);
                }
            }

            return new BackgroundFrame(size.Width, size.Height, pixels);
        }
        catch
        {
            return null;
        }
    }
}
