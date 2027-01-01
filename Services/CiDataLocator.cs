using System.Text.Json;

namespace LargeScreenClockRevived.Services;

public static class CiDataLocator
{
    public static string? ResolveRoot(string? pluginConfigFolder)
    {
        if (string.IsNullOrWhiteSpace(pluginConfigFolder)) return null;

        try
        {
            var dir = new DirectoryInfo(pluginConfigFolder).Parent;
            for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "Profiles")))
                    return dir.FullName;

                var settings = Path.Combine(dir.FullName, "Settings.json");
                if (File.Exists(settings) && LooksLikeCiSettings(settings))
                    return dir.FullName;
            }

            return Path.GetFullPath(Path.Combine(pluginConfigFolder, "..", "..", ".."));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CiDataLocator] 定位 CI 数据目录失败：{ex.Message}");
            return null;
        }
    }

    public static string? FindSettingsFile(string root)
    {
        var direct = Path.Combine(root, "Settings.json");
        if (File.Exists(direct)) return direct;

        var underConfig = Path.Combine(root, "Config", "Settings.json");
        return File.Exists(underConfig) ? underConfig : null;
    }

    public static string? FindProfileFile(string root, string? selectedProfile)
    {
        var profilesDir = Path.Combine(root, "Profiles");
        if (!Directory.Exists(profilesDir)) return null;

        if (!string.IsNullOrWhiteSpace(selectedProfile))
        {
            var direct = Path.Combine(profilesDir, selectedProfile);
            if (File.Exists(direct)) return direct;
            if (!Path.HasExtension(selectedProfile) && File.Exists(direct + ".json"))
                return direct + ".json";
        }

        var files = Directory.GetFiles(profilesDir, "*.json");
        if (files.Length == 0) return null;
        if (files.Length == 1) return files[0];

        var defaultFile = files.FirstOrDefault(file =>
            string.Equals(Path.GetFileName(file), "Default.json", StringComparison.OrdinalIgnoreCase));
        return defaultFile ?? files.OrderByDescending(File.GetLastWriteTimeUtc).First();
    }

    public static bool LooksLikeCiSettings(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return TryGetProperty(document.RootElement, "SelectedProfile", out _)
                   || TryGetProperty(document.RootElement, "TimeOffsetSeconds", out _);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.Object) return false;
        if (element.TryGetProperty(name, out value)) return true;

        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }

        return false;
    }
}
