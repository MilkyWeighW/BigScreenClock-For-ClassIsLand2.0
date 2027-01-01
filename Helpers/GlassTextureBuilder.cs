using Avalonia.Media;

namespace LargeScreenClockRevived.Helpers;

/// <summary>
/// 生成「毛玻璃」文字材质使用的低分辨率背景纹理：
/// 按当前背景的填充方式与缩放采样画面，叠加压暗/色调后做一次高斯近似模糊。
/// 不做额外饱和度/对比度增强，保留背景本身的柔和色彩，高光由覆盖层的白色渐变提供。
/// </summary>
public static class GlassTextureBuilder
{
    public const double ReferenceClockWidth = 1060;
    public const double BlurCssPixels = 22;

    public static int ComputeBlurRadius(int textureWidth)
    {
        if (textureWidth <= 0) return 0;
        return Math.Max(1, (int)Math.Round(textureWidth * BlurCssPixels / ReferenceClockWidth));
    }

    /// <summary>
    /// 构建纹理。像素格式为 0xAARRGGBB（内存中按 B、G、R、A 排列，与 Avalonia Bgra8888 一致）。
    /// </summary>
    public static uint[] Build(
        uint[]? sourcePixels,
        int sourceWidth,
        int sourceHeight,
        int textureWidth,
        int textureHeight,
        Stretch stretch,
        double zoom,
        uint solidArgb,
        double dimPercent,
        uint tintArgb,
        double tintStrengthPercent)
    {
        if (textureWidth < 1 || textureHeight < 1) return Array.Empty<uint>();

        var pixels = new uint[textureWidth * textureHeight];
        var solid = solidArgb | 0xFF000000u;
        Array.Fill(pixels, solid);

        if (sourcePixels is not null
            && sourceWidth > 0
            && sourceHeight > 0
            && sourcePixels.Length >= sourceWidth * sourceHeight)
        {
            DrawSource(
                pixels, textureWidth, textureHeight,
                sourcePixels, sourceWidth, sourceHeight,
                stretch, Math.Max(1.0, zoom), solid);
        }

        ApplyBrightness(pixels, dimPercent);
        ApplyTint(pixels, tintArgb, tintStrengthPercent);
        StackBlur.Apply(pixels, textureWidth, textureHeight, ComputeBlurRadius(textureWidth));
        return pixels;
    }

    private static void DrawSource(
        uint[] destination,
        int textureWidth,
        int textureHeight,
        uint[] source,
        int sourceWidth,
        int sourceHeight,
        Stretch stretch,
        double zoom,
        uint solid)
    {
        double scaleX;
        double scaleY;
        switch (stretch)
        {
            case Stretch.Uniform:
                var uniform = Math.Min((double)textureWidth / sourceWidth, (double)textureHeight / sourceHeight);
                scaleX = uniform;
                scaleY = uniform;
                break;
            case Stretch.Fill:
                scaleX = (double)textureWidth / sourceWidth;
                scaleY = (double)textureHeight / sourceHeight;
                break;
            default:
                var cover = Math.Max((double)textureWidth / sourceWidth, (double)textureHeight / sourceHeight);
                scaleX = cover;
                scaleY = cover;
                break;
        }

        if (scaleX <= 0 || scaleY <= 0) return;

        var drawnWidth = sourceWidth * scaleX;
        var drawnHeight = sourceHeight * scaleY;
        var offsetX = (textureWidth - drawnWidth) / 2.0;
        var offsetY = (textureHeight - drawnHeight) / 2.0;
        var centerX = textureWidth / 2.0;
        var centerY = textureHeight / 2.0;
        var invZoom = 1.0 / zoom;

        var stepX = invZoom / scaleX;
        var stepY = invZoom / scaleY;
        var originX = (centerX - offsetX) / scaleX;
        var originY = (centerY - offsetY) / scaleY;

        var solidB = (int)(solid & 0xFF);
        var solidG = (int)((solid >> 8) & 0xFF);
        var solidR = (int)((solid >> 16) & 0xFF);

        for (var y = 0; y < textureHeight; y++)
        {
            var srcY = (y + 0.5 - centerY) * stepY + originY;
            if (srcY < 0 || srcY >= sourceHeight) continue;

            var sampleY = srcY - 0.5;
            var y0 = Math.Clamp((int)Math.Floor(sampleY), 0, sourceHeight - 1);
            var y1 = Math.Min(y0 + 1, sourceHeight - 1);
            var fy = Math.Clamp(sampleY - y0, 0.0, 1.0);
            var row0 = y0 * sourceWidth;
            var row1 = y1 * sourceWidth;
            var destRow = y * textureWidth;

            for (var x = 0; x < textureWidth; x++)
            {
                var srcX = (x + 0.5 - centerX) * stepX + originX;
                if (srcX < 0 || srcX >= sourceWidth) continue;

                var sampleX = srcX - 0.5;
                var x0 = Math.Clamp((int)Math.Floor(sampleX), 0, sourceWidth - 1);
                var x1 = Math.Min(x0 + 1, sourceWidth - 1);
                var fx = Math.Clamp(sampleX - x0, 0.0, 1.0);

                var p00 = source[row0 + x0];
                var p10 = source[row0 + x1];
                var p01 = source[row1 + x0];
                var p11 = source[row1 + x1];

                var b = Bilinear(p00, p10, p01, p11, 0, fx, fy);
                var g = Bilinear(p00, p10, p01, p11, 8, fx, fy);
                var r = Bilinear(p00, p10, p01, p11, 16, fx, fy);
                var a = Bilinear(p00, p10, p01, p11, 24, fx, fy);

                var invA = 255 - a;
                b = Math.Min(255, b + (solidB * invA + 127) / 255);
                g = Math.Min(255, g + (solidG * invA + 127) / 255);
                r = Math.Min(255, r + (solidR * invA + 127) / 255);

                destination[destRow + x] = 0xFF000000u
                    | ((uint)Math.Clamp(r, 0, 255) << 16)
                    | ((uint)Math.Clamp(g, 0, 255) << 8)
                    | (uint)Math.Clamp(b, 0, 255);
            }
        }
    }

    private static int Bilinear(uint p00, uint p10, uint p01, uint p11, int shift, double fx, double fy)
    {
        var c00 = (int)((p00 >> shift) & 0xFF);
        var c10 = (int)((p10 >> shift) & 0xFF);
        var c01 = (int)((p01 >> shift) & 0xFF);
        var c11 = (int)((p11 >> shift) & 0xFF);
        var top = c00 + (c10 - c00) * fx;
        var bottom = c01 + (c11 - c01) * fx;
        return (int)Math.Round(top + (bottom - top) * fy);
    }

    private static void ApplyBrightness(uint[] pixels, double dimPercent)
    {
        if (dimPercent is > -0.5 and < 0.5) return;

        var dark = dimPercent < 0;
        var strength = dark
            ? Math.Min(0.85, -dimPercent / 100.0 * 0.85)
            : Math.Min(0.55, dimPercent / 100.0 * 0.55);
        var alpha = Math.Clamp(strength, 0, 1);
        var overlay = dark ? 0u : 255u;

        for (var i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            var b = (int)(p & 0xFF);
            var g = (int)((p >> 8) & 0xFF);
            var r = (int)((p >> 16) & 0xFF);
            b = (int)Math.Round(b + (overlay - b) * alpha);
            g = (int)Math.Round(g + (overlay - g) * alpha);
            r = (int)Math.Round(r + (overlay - r) * alpha);
            pixels[i] = 0xFF000000u
                | ((uint)Math.Clamp(r, 0, 255) << 16)
                | ((uint)Math.Clamp(g, 0, 255) << 8)
                | (uint)Math.Clamp(b, 0, 255);
        }
    }

    private static void ApplyTint(uint[] pixels, uint tintArgb, double tintStrengthPercent)
    {
        if (tintStrengthPercent <= 0) return;
        var tintAlpha = (tintArgb >> 24) & 0xFF;
        if (tintAlpha == 0) return;

        var alpha = Math.Clamp(tintStrengthPercent / 100.0, 0, 1) * (tintAlpha / 255.0);
        if (alpha <= 0) return;

        var tb = (int)(tintArgb & 0xFF);
        var tg = (int)((tintArgb >> 8) & 0xFF);
        var tr = (int)((tintArgb >> 16) & 0xFF);

        for (var i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            var b = (int)Math.Round((p & 0xFF) + (tb - (p & 0xFF)) * alpha);
            var g = (int)Math.Round(((p >> 8) & 0xFF) + (tg - ((p >> 8) & 0xFF)) * alpha);
            var r = (int)Math.Round(((p >> 16) & 0xFF) + (tr - ((p >> 16) & 0xFF)) * alpha);
            pixels[i] = 0xFF000000u
                | ((uint)Math.Clamp(r, 0, 255) << 16)
                | ((uint)Math.Clamp(g, 0, 255) << 8)
                | (uint)Math.Clamp(b, 0, 255);
        }
    }
}
