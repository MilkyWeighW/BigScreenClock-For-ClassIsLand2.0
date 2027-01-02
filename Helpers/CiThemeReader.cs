using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace LargeScreenClockRevived.Helpers;

public static class CiThemeReader
{

    private static readonly string[] CandidateKeys =
        {
        "AccentFillColorDefaultBrush",
        "AccentFillColorSecondaryBrush",
        "AccentFillColorTertiaryBrush",
        "AccentTextFillColorPrimaryBrush",
        "SystemAccentColor",
    };

    private static readonly object Gate = new();

    private static string? _cached;

    public static string? TryReadAccentColor()
    {
        try
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                lock (Gate) return _cached;
            }

            lock (Gate)
            {
                if (_cached is not null) return _cached;
            }

            if (Application.Current is not { } app) return null;

            foreach (var key in CandidateKeys)
            {
                if (TryFindResource(app, key) is not { } hex) continue;
                lock (Gate) _cached = hex;
                return hex;
            }

            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CiThemeReader] 读取 CI 强调色失败：{ex.Message}");
            return null;
        }
    }

    public static void Invalidate()
    {
        lock (Gate) _cached = null;
    }

    private static string? TryFindResource(Application app, string key)
    {
        try
        {
            if (app.TryFindResource(key, out var viaTree) && ToHex(viaTree) is { } hexTree) return hexTree;
        }
        catch { /* 资源树查找可能遇到异常条目，失败后继续尝试应用级资源字典 */ }

        try
        {
            if (app.Resources.TryGetResource(key, app.ActualThemeVariant, out var viaResources)
                && ToHex(viaResources) is { } hexRes)
                return hexRes;
        }
        catch { /* 应用级资源查找失败（主题变体可能尚未就绪），返回 null 由调用方回退默认强调色 */ }

        return null;
    }

    private static string? ToHex(object? value)
    {
        switch (value)
        {
            case ISolidColorBrush brush:
                return ToHex(brush.Color);
            case Color color:
                return ToHex(color);
            case string text:
                try
                {
                    var parsed = Color.Parse(text);
                    return ToHex(parsed);
                }
                catch { return null; }
            default:
                return null;
        }
    }

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
