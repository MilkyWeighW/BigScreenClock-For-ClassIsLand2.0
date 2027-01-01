using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace LargeScreenClockRevived.Services;

public static class BackgroundBitmapFactory
{
    public static WriteableBitmap? CreateBitmap(BackgroundFrame frame)
    {
        if (frame.Width < 1 || frame.Height < 1) return null;
        var bitmap = new WriteableBitmap(
            new PixelSize(frame.Width, frame.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);
        try
        {
            using var buffer = bitmap.Lock();
            var source = frame.Pixels.Span;
            var rowBytes = frame.Width * 4;
            unsafe
            {
                var destination = (byte*)buffer.Address;
                for (var y = 0; y < frame.Height; y++)
                {
                    source.Slice(y * rowBytes, rowBytes)
                        .CopyTo(new Span<byte>(destination + (long)y * buffer.RowBytes, rowBytes));
                }
            }

            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            return null;
        }
    }
}
