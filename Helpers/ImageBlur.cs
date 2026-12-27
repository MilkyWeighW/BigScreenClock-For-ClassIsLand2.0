using System;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace LargeScreenClockRevived.Helpers;

public static class ImageBlur
{

    public static WriteableBitmap? Blur(Bitmap source, double radius)
    {
        if (source is null) return null;

        var size = source.PixelSize;
        var width = size.Width;
        var height = size.Height;

        if (width < 2 || height < 2) return null;

        var result = new WriteableBitmap(size, new Vector(96, 96),
                    PixelFormat.Bgra8888, AlphaFormat.Premul);

        try
        {
            using (var frame = result.Lock())
            {

                source.CopyPixels(frame, AlphaFormat.Premul);

                var pixels = ReadRows(frame, width, height);

                var blurRadius = Math.Clamp((int)Math.Round(radius), 0, StackBlur.MaxRadius);
                StackBlur.Apply(pixels, width, height, blurRadius);

                WriteRows(frame, pixels, width, height);
            }

            return result;
        }
        catch
        {

            result.Dispose();
            return null;
        }
    }

    private static unsafe uint[] ReadRows(ILockedFramebuffer frame, int width, int height)
    {
        var pixels = new uint[checked(width * height)];
        var stride = frame.RowBytes;
        var rowBytes = (long)width * 4;
        var origin = (byte*)frame.Address;

        fixed (uint* destination = pixels)
        {
            for (var y = 0; y < height; y++)
                Buffer.MemoryCopy(origin + (long)y * stride, destination + (long)y * width,
                    rowBytes, rowBytes);
        }

        return pixels;
    }

    private static unsafe void WriteRows(ILockedFramebuffer frame, uint[] pixels, int width, int height)
    {
        var stride = frame.RowBytes;
        var rowBytes = Math.Min((long)stride, (long)width * 4);
        var destination = (byte*)frame.Address;

        fixed (uint* source = pixels)
        {
            for (var y = 0; y < height; y++)
                Buffer.MemoryCopy(source + (long)y * width, destination + (long)y * stride,
                    stride, rowBytes);
        }
    }
}
