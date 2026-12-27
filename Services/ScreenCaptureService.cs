using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace LargeScreenClockRevived.Services;

public static class ScreenCaptureService
{

    private const int HalftoneStretchMode = 4;

    private const uint SourceCopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool StretchBlt(IntPtr destDc, int xDest, int yDest, int widthDest, int heightDest,
        IntPtr sourceDc, int xSource, int ySource, int widthSource, int heightSource, uint rop);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int SetStretchBltMode(IntPtr deviceContext, int mode);

    public static (int Width, int Height) GetPrimaryScreenPixelSize()
    {
        try
        {
            var width = GetSystemMetrics(SmCxScreen);
            var height = GetSystemMetrics(SmCyScreen);
            return width > 0 && height > 0 ? (width, height) : (0, 0);
        }
        catch
        {
            return (0, 0);
        }
    }

    public static WriteableBitmap? CapturePrimaryScreen(double darken = 0.45, int maxWidth = 0)
    {
        var width = GetSystemMetrics(SmCxScreen);
        var height = GetSystemMetrics(SmCyScreen);
        if (width <= 0 || height <= 0) return null;

        var captureWidth = width;
        var captureHeight = height;
        if (maxWidth > 0 && width > maxWidth)
        {
            captureWidth = maxWidth;
            captureHeight = Math.Max(1, (int)Math.Round(height * (double)maxWidth / width));
        }

        var factor = 1.0 - Math.Clamp(darken, 0.0, 1.0);

        var screenDc = IntPtr.Zero;
        var memoryDc = IntPtr.Zero;
        var bitmap = IntPtr.Zero;
        var previousObject = IntPtr.Zero;
        var bitmapSelected = false;

        try
        {
            screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;

            memoryDc = CreateCompatibleDC(screenDc);
            if (memoryDc == IntPtr.Zero) return null;

            bitmap = CreateCompatibleBitmap(screenDc, captureWidth, captureHeight);
            if (bitmap == IntPtr.Zero) return null;

            previousObject = SelectObject(memoryDc, bitmap);

            bitmapSelected = previousObject != IntPtr.Zero && previousObject != new IntPtr(-1);
            if (!bitmapSelected) return null;

            if (captureWidth == width && captureHeight == height)
            {
                if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, 0, 0, SourceCopy | CaptureBlt))
                    return null;
            }
            else
            {

                SetStretchBltMode(memoryDc, HalftoneStretchMode);
                if (!StretchBlt(memoryDc, 0, 0, captureWidth, captureHeight, screenDc, 0, 0, width, height,
                        SourceCopy | CaptureBlt))
                    return null;
            }

            var pixels = ReadPixels(memoryDc, bitmap, captureWidth, captureHeight);
            if (pixels is null) return null;

            if (factor < 0.999) Darken(pixels, factor);
            else FillOpaque(pixels);
            return Encode(pixels, captureWidth, captureHeight);
        }
        catch
        {

            return null;
        }
        finally
        {

            if (memoryDc != IntPtr.Zero && bitmapSelected)
                SelectObject(memoryDc, previousObject);
            if (bitmap != IntPtr.Zero)
                DeleteObject(bitmap);
            if (memoryDc != IntPtr.Zero)
                DeleteDC(memoryDc);
            if (screenDc != IntPtr.Zero)
                ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static unsafe uint[]? ReadPixels(IntPtr deviceContext, IntPtr bitmap, int width, int height)
    {
        var pixels = new uint[checked(width * height)];

        var info = new BitmapInfoHeader
        {
            Size = (uint)sizeof(BitmapInfoHeader),
            Width = width,
            Height = -height,
            Planes = 1,
            BitCount = 32,
            SizeImage = (uint)(width * height * 4),
        };

        fixed (uint* buffer = pixels)
        {
            var lines = GetDIBits(deviceContext, bitmap, 0, (uint)height, buffer, &info, 0);
            if (lines < height) return null;
        }

        return pixels;
    }

    private static void Darken(uint[] pixels, double factor)
    {
        for (var i = 0; i < pixels.Length; i++)
        {
            var pixel = pixels[i];
            var blue = (byte)((pixel & 0xFF) * factor);
            var green = (byte)(((pixel >> 8) & 0xFF) * factor);
            var red = (byte)(((pixel >> 16) & 0xFF) * factor);
            pixels[i] = 0xFF000000u | ((uint)red << 16) | ((uint)green << 8) | blue;
        }
    }

    private static void FillOpaque(uint[] pixels)
    {
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] |= 0xFF000000u;
    }

    private static unsafe WriteableBitmap? Encode(uint[] pixels, int width, int height)
    {
        var result = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);

        try
        {
            using var frame = result.Lock();
            var stride = frame.RowBytes;
            var rowBytes = Math.Min((long)stride, (long)width * 4);
            var destination = (byte*)frame.Address;

            fixed (uint* source = pixels)
            {
                for (var y = 0; y < height; y++)
                    Buffer.MemoryCopy(source + (long)y * width, destination + (long)y * stride,
                        stride, rowBytes);
            }

            return result;
        }
        catch
        {

            result.Dispose();
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr destDc, int x, int y, int width, int height,
        IntPtr sourceDc, int sourceX, int sourceY, uint rop);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern unsafe int GetDIBits(IntPtr hdc, IntPtr bitmap, uint start, uint lines,
        uint* bits, BitmapInfoHeader* info, uint usage);
}
