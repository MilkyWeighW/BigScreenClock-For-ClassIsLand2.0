using System.Globalization;
using LargeScreenClockRevived.Models;
using Tomlyn;
using Tomlyn.Model;

namespace LargeScreenClockRevived.Services;

public static class PresetStore
{
    public const string FileFormat = "LargeScreenClockRevived.Preset";
    public const int FileVersion = 1;

    public static string Capture(PluginSettings settings)
        => SettingsToml.Serialize(settings, includePresets: false);

    public static int TrimInflatedPresets(PluginSettings settings, long maxBytes = 2L * 1024 * 1024)
    {
        var touched = 0;
        for (var i = settings.Presets.Count - 1; i >= 0; i--)
        {
            var preset = settings.Presets[i];
            var content = preset.Content;
            if (string.IsNullOrWhiteSpace(content))
            {
                settings.Presets.RemoveAt(i);
                touched++;
                continue;
            }

            if (content.Length <= maxBytes && !ContainsPresetsKey(content))
                continue;

            try
            {
                if (!SettingsToml.TryParse(content, out var root))
                {
                    settings.Presets.RemoveAt(i);
                    touched++;
                    continue;
                }

                root.Remove("presets");
                preset.Content = TomlFormatter.Format(Toml.FromModel(root));
                if (preset.Content.Length > maxBytes)
                {
                    settings.Presets.RemoveAt(i);
                }

                touched++;
            }
            catch
            {
                settings.Presets.RemoveAt(i);
                touched++;
            }
        }

        return touched;
    }

    public static PluginSettings? Restore(string? toml)
    {
        if (string.IsNullOrWhiteSpace(toml)) return null;
        if (!SettingsToml.TryParse(toml, out var root)) return null;
        try
        {
            root.Remove("presets");
            return SettingsToml.FromTable(root, includePresets: false);
        }
        catch
        {
            return null;
        }
    }

    public static string ExportDocument(SettingsPreset preset)
    {
        var settings = new TomlTable();
        if (SettingsToml.TryParse(preset.Content, out var parsed))
        {
            parsed.Remove("presets");
            settings = parsed;
        }

        var root = new TomlTable
        {
            ["format"] = FileFormat,
            ["version"] = (long)FileVersion,
            ["name"] = CleanName(preset.Name) ?? "预设",
            ["createdAt"] = NormalizeCreatedAt(preset.CreatedAt),
            ["settings"] = settings,
        };
        return TomlFormatter.Format(Toml.FromModel(root));
    }

    public static IReadOnlyList<SettingsPreset> Import(string? toml, string? fallbackName = null)
    {
        var result = new List<SettingsPreset>();
        if (string.IsNullOrWhiteSpace(toml)) return result;
        if (!SettingsToml.TryParse(toml.TrimStart('\uFEFF'), out var root)) return result;

        var fallback = CleanName(fallbackName) ?? "导入预设";
        if (root.TryGetValue("presets", out var presetsValue) && presetsValue is TomlTableArray presetsArray)
        {
            var index = 1;
            foreach (var item in presetsArray)
            {
                var name = presetsArray.Count > 1 ? $"{fallback} {index++}" : fallback;
                if (item is TomlTable table && ReadPreset(table, name) is { } preset)
                    result.Add(preset);
            }
            return result;
        }

        if (root.TryGetValue("preset", out var nestedValue) && nestedValue is TomlTable nested)
        {
            var preset = ReadPreset(nested, fallback);
            if (preset is not null) result.Add(preset);
            return result;
        }

        var direct = ReadPreset(root, fallback);
        if (direct is not null) result.Add(direct);
        return result;
    }

    private static SettingsPreset? ReadPreset(TomlTable table, string fallback)
    {
        string name;
        string created;
        try
        {
            name = CleanName(GetString(table, "name")) ?? fallback;
            created = GetString(table, "createdAt") ?? DateTime.Now.ToString("s", CultureInfo.InvariantCulture);
        }
        catch
        {
            return null;
        }

        TomlTable? settingsTable = null;
        if (table.TryGetValue("settings", out var settingsValue) && settingsValue is not null)
        {
            if (settingsValue is TomlTable direct)
            {
                settingsTable = direct;
            }
            else if (settingsValue is string text && SettingsToml.TryParse(text, out var parsed))
            {
                settingsTable = parsed;
            }
        }
        else
        {
            settingsTable = table;
        }

        if (settingsTable is null) return null;

        PluginSettings? restored;
        try
        {
            settingsTable.Remove("presets");
            restored = SettingsToml.FromTable(settingsTable, includePresets: false);
        }
        catch
        {
            return null;
        }

        return new SettingsPreset
        {
            Name = name,
            CreatedAt = created,
            Content = SettingsToml.Serialize(restored, includePresets: false),
        };
    }

    private static bool ContainsPresetsKey(string toml)
    {
        try
        {
            return Toml.ToModel(toml).ContainsKey("presets");
        }
        catch
        {
            return true;
        }
    }

    private static string? GetString(TomlTable table, string key)
    {
        if (!table.TryGetValue(key, out var value) || value is null) return null;
        if (value is string text) return text;
        throw new FormatException($"字段 {key} 应为字符串");
    }

    private static string NormalizeCreatedAt(string? createdAt)
        => string.IsNullOrWhiteSpace(createdAt)
            ? DateTime.Now.ToString("s", CultureInfo.InvariantCulture)
            : createdAt;

    private static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var clean = name.Trim();
        return clean.Length > 60 ? clean[..60] : clean;
    }
}
