using Avalonia;

namespace LargeScreenClockRevived.Models;

public enum BackgroundImageStretch
{

    FillCrop = 0,

    Fit = 1,

    Stretch = 2,
}

public static class BackgroundImageMap
{

    private const double PixelBudgetFactor = 1.25;

    public static Rect ComputeDestRect(PixelSize imageSize, Size viewportSize, int stretch)
    {
        if (imageSize.Width <= 0 || imageSize.Height <= 0 ||
            viewportSize.Width <= 0 || viewportSize.Height <= 0)
            return default;

        var iw = (double)imageSize.Width;
        var ih = (double)imageSize.Height;
        var vw = viewportSize.Width;
        var vh = viewportSize.Height;

        var scaleX = vw / iw;
        var scaleY = vh / ih;

        var (sx, sy) = (BackgroundImageStretch)stretch switch
        {
            BackgroundImageStretch.Fit => Both(scaleX, scaleY, Math.Min),
            BackgroundImageStretch.Stretch => (scaleX, scaleY),
            _ => Both(scaleX, scaleY, Math.Max),
        };

        var w = iw * sx;
        var h = ih * sy;
        return new Rect((vw - w) / 2, (vh - h) / 2, w, h);

        static (double, double) Both(double x, double y, Func<double, double, double> pick)
        {
            var s = pick(x, y);
            return (s, s);
        }
    }

    public static Rect MapToImage(Rect viewportRect, PixelSize imageSize, Size viewportSize, int stretch)
    {
        var dest = ComputeDestRect(imageSize, viewportSize, stretch);
        if (dest.Width <= 0 || dest.Height <= 0) return default;

        var kx = imageSize.Width / dest.Width;
        var ky = imageSize.Height / dest.Height;

        return new Rect(
            (viewportRect.X - dest.X) * kx,
            (viewportRect.Y - dest.Y) * ky,
            viewportRect.Width * kx,
            viewportRect.Height * ky);
    }

    public static double ImagePixelsPerViewportPixel(PixelSize imageSize, Size viewportSize, int stretch)
    {
        var dest = ComputeDestRect(imageSize, viewportSize, stretch);
        if (dest.Width <= 0.5) return 1;
        return imageSize.Width / dest.Width;
    }

    public static PixelSize DecodeSize(PixelSize nativeSize, PixelSize boxSize, int stretch)
    {
        if (nativeSize.Width <= 0 || nativeSize.Height <= 0) return boxSize;
        if (boxSize.Width <= 0 || boxSize.Height <= 0) return nativeSize;

        var sx = boxSize.Width / (double)nativeSize.Width;
        var sy = boxSize.Height / (double)nativeSize.Height;

        var needed = (BackgroundImageStretch)stretch switch
        {
            BackgroundImageStretch.Fit => Math.Min(sx, sy),
            BackgroundImageStretch.Stretch => sx,
            _ => Math.Max(sx, sy),
        };

        var t = Math.Min(1.0, needed);
        var w = Math.Max(1, (int)Math.Round(nativeSize.Width * t));
        var h = Math.Max(1, (int)Math.Round(nativeSize.Height * t));

        var budget = (long)(boxSize.Width * boxSize.Height * PixelBudgetFactor);
        if ((long)w * h > budget)
        {
            var k = Math.Sqrt((double)budget / ((long)w * h));
            w = Math.Max(1, (int)Math.Round(w * k));
            h = Math.Max(1, (int)Math.Round(h * k));
        }

        return new PixelSize(w, h);
    }

    public static Rect ScaleTo(Rect viewportRect, Size fromViewport, Size toViewport)
    {
        if (fromViewport.Width <= 0 || fromViewport.Height <= 0) return default;

        var kx = toViewport.Width / fromViewport.Width;
        var ky = toViewport.Height / fromViewport.Height;
        return new Rect(viewportRect.X * kx, viewportRect.Y * ky,
                        viewportRect.Width * kx, viewportRect.Height * ky);
    }
}
