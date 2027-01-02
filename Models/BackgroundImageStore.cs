using System.IO;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace LargeScreenClockRevived.Models;

public static class BackgroundImageStore
{

    private const string BaseName = "background";

    public static string? ResolvePath(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;

        var folder = Plugin.ConfigFolder;
        if (string.IsNullOrWhiteSpace(folder)) return null;

        var path = Path.Combine(folder, fileName);
        return File.Exists(path) ? path : null;
    }

    public static void Replace(string sourcePath, PluginSettings settings)
    {
        var folder = Plugin.ConfigFolder;
        if (string.IsNullOrWhiteSpace(folder)) throw new InvalidOperationException("插件配置目录不可用");

        Directory.CreateDirectory(folder);

        if (ImageHeader.ReadSize(sourcePath) is null)
        {
            throw new InvalidOperationException(
                "仅支持 PNG / JPEG / BMP / GIF / WebP。");
        }

        var name = BaseName + "-" + DateTime.Now.ToString("yyyyMMddHHmmssfff")
                   + Path.GetExtension(sourcePath).ToLowerInvariant();
        var target = Path.Combine(folder, name);
        var temp = target + ".tmp";

        try
        {
            File.Copy(sourcePath, temp, overwrite: true);
            if (File.Exists(target)) File.Delete(target);
            File.Move(temp, target);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 清理临时副本失败无碍：原异常继续向上抛出，残留的 .tmp 文件不影响导入结果 */ }
            throw;
        }

        settings.BackgroundImageFile = name;

        RemoveExisting(exceptName: name);
    }

    public static string Import(string sourcePath, string prefix)
    {
        var folder = Plugin.ConfigFolder;
        if (string.IsNullOrWhiteSpace(folder)) throw new InvalidOperationException("插件配置目录不可用");

        Directory.CreateDirectory(folder);

        if (ImageHeader.ReadSize(sourcePath) is null)
        {
            throw new InvalidOperationException(
                "仅支持 PNG / JPEG / BMP / GIF / WebP。");
        }

        var name = prefix + "-" + DateTime.Now.ToString("yyyyMMddHHmmssfff")
                   + Path.GetExtension(sourcePath).ToLowerInvariant();
        var target = Path.Combine(folder, name);
        var temp = target + ".tmp";

        try
        {
            File.Copy(sourcePath, temp, overwrite: true);
            if (File.Exists(target)) File.Delete(target);
            File.Move(temp, target);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 清理临时副本失败无碍：原异常继续向上抛出，残留的 .tmp 文件不影响导入结果 */ }
            throw;
        }

        try
        {
            foreach (var old in Directory.EnumerateFiles(folder, prefix + "-*"))
            {
                if (string.Equals(Path.GetFileName(old), name, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(old); } catch { /* 单个旧文件可能正被渲染占用或已丢失，跳过它继续清理其余文件 */ }
            }
        }
        catch { /* 枚举旧文件失败（如目录被占用）时放弃清理，不影响本次导入返回的文件名 */ }

        return name;
    }

    public static void ClearFile() => RemoveExisting();

    private const int ToneSampleWidth = 48;

    private static readonly object ToneGate = new();
    private static string? _tonePath;
    private static DateTime _toneStamp;
    private static double? _toneValue;

    public static double? ReadLuminance(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        lock (ToneGate)
            if (path == _tonePath) return _toneValue;

        if (!File.Exists(path)) return null;

        var stamp = File.GetLastWriteTimeUtc(path);
        lock (ToneGate)
            if (path == _tonePath && stamp == _toneStamp) return _toneValue;

        double? value = null;
        try
        {
            using var stream = File.OpenRead(path);
            using var thumb = WriteableBitmap.DecodeToWidth(stream, ToneSampleWidth);
            value = BackgroundTone.AverageLuminance(ReadPixels(thumb));
        }
        catch
        {

            value = null;
        }

        lock (ToneGate)
        {
            _tonePath = path;
            _toneStamp = stamp;
            _toneValue = value;
        }
        return value;
    }

    private static unsafe uint[] ReadPixels(WriteableBitmap bitmap)
    {
        using var framebuffer = bitmap.Lock();
        var stride = framebuffer.RowBytes;
        var origin = (byte*)framebuffer.Address;
        var w = framebuffer.Size.Width;
        var h = framebuffer.Size.Height;

        var pixels = new uint[w * h];
        for (var y = 0; y < h; y++)
        {
            var row = origin + (long)y * stride;
            for (var x = 0; x < w; x++)
            {
                var b = row[x * 4];
                var g = row[x * 4 + 1];
                var r = row[x * 4 + 2];
                var a = row[x * 4 + 3];

                if (a is > 0 and < 255)
                {
                    r = (byte)Math.Min(255, r * 255 / a);
                    g = (byte)Math.Min(255, g * 255 / a);
                    b = (byte)Math.Min(255, b * 255 / a);
                }

                pixels[y * w + x] = (uint)a << 24 | (uint)r << 16 | (uint)g << 8 | b;
            }
        }
        return pixels;
    }

    private static void RemoveExisting(string? exceptName = null)
    {
        var folder = Plugin.ConfigFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;

        foreach (var file in Directory.GetFiles(folder, BaseName + "*"))
        {

            var name = Path.GetFileName(file);
            if (!name.StartsWith(BaseName + ".", StringComparison.OrdinalIgnoreCase) &&
                !name.StartsWith(BaseName + "-", StringComparison.OrdinalIgnoreCase)) continue;
            if (exceptName is not null && string.Equals(name, exceptName, StringComparison.OrdinalIgnoreCase))
                continue;

            try { File.Delete(file); }
            catch
            {
                /* 旧背景文件可能正被大屏渲染占用，删除失败则留待下次 Replace/ClearFile 再清理 */
            }
        }
    }
}
