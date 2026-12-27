using System.Text.Json;

namespace LargeScreenClockRevived.Models;

public static class CiMainFont
{

    public const string Fallback = "Microsoft YaHei UI, SimHei";

    public static string? ReadFontString(string dataDir)
    {
        try
        {
            var path = Path.Combine(dataDir, "Settings.json");
            if (!File.Exists(path)) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("MainWindowFont", out var el)) return null;
            return Build(el.GetString());
        }
        catch
        {
            return null;
        }
    }

    public static string? Build(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        foreach (var part in raw.Split(','))
        {
            var name = part.Trim();
            if (name.Length > 0) return $"{name}, {Fallback}";
        }
        return null;
    }
}
