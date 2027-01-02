using System.Runtime.InteropServices;
using Avalonia;
using Microsoft.Win32;

namespace LargeScreenClockRevived.Services;

public interface IWallpaperSource
{
    string? GetWallpaperPath();

    bool TryGetPixelSize(string path, out int width, out int height);
}

public sealed class WindowsWallpaperSource : IWallpaperSource
{
    private const int WallpaperPathCapacity = 1024;
    private const uint SpiGetDeskWallpaper = 0x0073;
    private const string DesktopKeyPath = @"Control Panel\Desktop";
    private const string WallpaperValueName = "Wallpaper";
    private const int HeaderProbeBytes = 256 * 1024;

    public string? GetWallpaperPath()
    {
        try
        {
            var fromSpi = ReadFromSystemParameters();
            if (!string.IsNullOrWhiteSpace(fromSpi)) return fromSpi;
        }
        catch
        {
            // 系统参数读取失败时走后续注册表兜底路径。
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

    public bool TryGetPixelSize(string path, out int width, out int height)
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

    private static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var text = path.Trim().Trim('"');
        if (text.Length == 0) return null;
        try { text = Environment.ExpandEnvironmentVariables(text); }
        catch
        {
            // 含非法环境变量引用时保留原文继续解析。
        }

        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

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

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool SystemParametersInfo(uint action, uint param, char* buffer, uint winIni);
}

public interface IScreenCaptureAdapter
{
    (int Width, int Height) GetPrimaryScreenPixelSize();

    BackgroundFrame? CapturePrimaryScreen(int maxWidth, CancellationToken cancellationToken = default);

    bool CanCaptureScreen();
}

public sealed class WindowsScreenCaptureAdapter : IScreenCaptureAdapter
{
    public (int Width, int Height) GetPrimaryScreenPixelSize()
        => ScreenCaptureService.GetPrimaryScreenPixelSize();

    public BackgroundFrame? CapturePrimaryScreen(int maxWidth, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var bitmap = ScreenCaptureService.CapturePrimaryScreen(0.0, maxWidth);
        cancellationToken.ThrowIfCancellationRequested();
        if (bitmap is null) return null;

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
                    bitmap.CopyPixels(new PixelRect(0, 0, size.Width, size.Height), (IntPtr)pointer,
                        pixels.Length, stride);
                }
            }

            return new BackgroundFrame(size.Width, size.Height, pixels);
        }
        catch
        {
            return null;
        }
    }

    public bool CanCaptureScreen()
    {
        try
        {
            if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                foreach (var window in desktop.Windows)
                {
                    if (window is Views.FullScreenClockWindow { IsVisible: true }) return false;
                }
            }

            return GetPrimaryScreenPixelSize().Width > 0;
        }
        catch
        {
            return false;
        }
    }
}
