using System.Buffers;

namespace LargeScreenClockRevived.Helpers;

public static unsafe class StackBlur
{

    public const int MaxRadius = 88;

    public static void Apply(uint[] pixels, int width, int height, int radius)
    {
        if (radius > MaxRadius) radius = MaxRadius;
        if (radius < 1 || width < 2 || height < 2) return;
        if (pixels.Length < width * height) return;

        var wh = width * height;
        var div = radius + radius + 1;
        var divsum = (div + 1) >> 1;
        divsum *= divsum;

        var dv = ArrayPool<short>.Shared.Rent(256 * divsum);
        var r = ArrayPool<short>.Shared.Rent(wh);
        var g = ArrayPool<short>.Shared.Rent(wh);
        var b = ArrayPool<short>.Shared.Rent(wh);
        var stack = ArrayPool<int>.Shared.Rent(div * 3);
        var vmin = ArrayPool<int>.Shared.Rent(Math.Max(width, height));

        try
        {

            for (var i = 0; i < 256 * divsum; i++)
                dv[i] = (short)(i / divsum);

            fixed (uint* pix = pixels)
                Blur(pix, width, height, radius, div, divsum, dv, r, g, b, stack, vmin);
        }
        finally
        {
            ArrayPool<short>.Shared.Return(dv);
            ArrayPool<short>.Shared.Return(r);
            ArrayPool<short>.Shared.Return(g);
            ArrayPool<short>.Shared.Return(b);
            ArrayPool<int>.Shared.Return(stack);
            ArrayPool<int>.Shared.Return(vmin);
        }
    }

    private static void Blur(uint* pix, int width, int height, int radius,
        int div, int divsum, short[] dv, short[] r, short[] g, short[] b, int[] stack, int[] vmin)
    {
        var wm = width - 1;
        var hm = height - 1;

        var r1 = radius + 1;
        var yi = 0;
        var yw = 0;

        for (var y = 0; y < height; y++)
        {
            int rsum = 0, gsum = 0, bsum = 0;
            int routsum = 0, goutsum = 0, boutsum = 0;
            int rinsum = 0, ginsum = 0, binsum = 0;

            for (var i = -radius; i <= radius; i++)
            {

                var p = pix[yi + Math.Min(wm, Math.Max(i, 0))];
                var sir = (i + radius) * 3;
                stack[sir] = (int)((p & 0xff0000) >> 16);
                stack[sir + 1] = (int)((p & 0x00ff00) >> 8);
                stack[sir + 2] = (int)(p & 0x0000ff);

                var rbs = r1 - Math.Abs(i);
                rsum += stack[sir] * rbs;
                gsum += stack[sir + 1] * rbs;
                bsum += stack[sir + 2] * rbs;

                if (i > 0)
                {
                    rinsum += stack[sir];
                    ginsum += stack[sir + 1];
                    binsum += stack[sir + 2];
                }
                else
                {
                    routsum += stack[sir];
                    goutsum += stack[sir + 1];
                    boutsum += stack[sir + 2];
                }
            }

            var stackpointer = radius;

            for (var x = 0; x < width; x++)
            {
                r[yi] = dv[rsum];
                g[yi] = dv[gsum];
                b[yi] = dv[bsum];

                rsum -= routsum;
                gsum -= goutsum;
                bsum -= boutsum;

                var stackstart = stackpointer - radius + div;
                var sir = (stackstart % div) * 3;

                routsum -= stack[sir];
                goutsum -= stack[sir + 1];
                boutsum -= stack[sir + 2];

                if (y == 0)
                    vmin[x] = Math.Min(x + radius + 1, wm);

                var p = pix[yw + vmin[x]];
                stack[sir] = (int)((p & 0xff0000) >> 16);
                stack[sir + 1] = (int)((p & 0x00ff00) >> 8);
                stack[sir + 2] = (int)(p & 0x0000ff);

                rinsum += stack[sir];
                ginsum += stack[sir + 1];
                binsum += stack[sir + 2];

                rsum += rinsum;
                gsum += ginsum;
                bsum += binsum;

                stackpointer = (stackpointer + 1) % div;
                sir = stackpointer * 3;

                routsum += stack[sir];
                goutsum += stack[sir + 1];
                boutsum += stack[sir + 2];

                rinsum -= stack[sir];
                ginsum -= stack[sir + 1];
                binsum -= stack[sir + 2];

                yi++;
            }

            yw += width;
        }

        for (var x = 0; x < width; x++)
        {
            int rsum = 0, gsum = 0, bsum = 0;
            int routsum = 0, goutsum = 0, boutsum = 0;
            int rinsum = 0, ginsum = 0, binsum = 0;

            var yp = -radius * width;

            for (var i = -radius; i <= radius; i++)
            {
                var yi2 = Math.Max(0, yp) + x;
                var sir = (i + radius) * 3;

                stack[sir] = r[yi2];
                stack[sir + 1] = g[yi2];
                stack[sir + 2] = b[yi2];

                var rbs = r1 - Math.Abs(i);
                rsum += r[yi2] * rbs;
                gsum += g[yi2] * rbs;
                bsum += b[yi2] * rbs;

                if (i > 0)
                {
                    rinsum += stack[sir];
                    ginsum += stack[sir + 1];
                    binsum += stack[sir + 2];
                }
                else
                {
                    routsum += stack[sir];
                    goutsum += stack[sir + 1];
                    boutsum += stack[sir + 2];
                }

                if (i < hm) yp += width;
            }

            yi = x;
            var stackpointer = radius;

            for (var y = 0; y < height; y++)
            {

                var red = (uint)dv[rsum];
                var green = (uint)dv[gsum];
                var blue = (uint)dv[bsum];
                pix[yi] = (pix[yi] & 0xff000000u) | (red << 16) | (green << 8) | blue;

                rsum -= routsum;
                gsum -= goutsum;
                bsum -= boutsum;

                var stackstart = stackpointer - radius + div;
                var sir = (stackstart % div) * 3;

                routsum -= stack[sir];
                goutsum -= stack[sir + 1];
                boutsum -= stack[sir + 2];

                if (x == 0)
                    vmin[y] = Math.Min(y + r1, hm) * width;

                var p = x + vmin[y];
                stack[sir] = r[p];
                stack[sir + 1] = g[p];
                stack[sir + 2] = b[p];

                rinsum += stack[sir];
                ginsum += stack[sir + 1];
                binsum += stack[sir + 2];

                rsum += rinsum;
                gsum += ginsum;
                bsum += binsum;

                stackpointer = (stackpointer + 1) % div;
                sir = stackpointer * 3;

                routsum += stack[sir];
                goutsum += stack[sir + 1];
                boutsum += stack[sir + 2];

                rinsum -= stack[sir];
                ginsum -= stack[sir + 1];
                binsum -= stack[sir + 2];

                yi += width;
            }
        }
    }
}
