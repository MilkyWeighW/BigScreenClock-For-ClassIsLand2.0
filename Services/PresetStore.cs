using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public static class PresetStore
{
    private const string FileFormat = "LargeScreenClockRevived.Preset";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    private static readonly JsonSerializerOptions FileOptions = new(Options)
    {
        WriteIndented = true,
    };

    public static string Capture(PluginSettings settings)
    {
        var node = JsonSerializer.SerializeToNode(settings, Options);
        if (node is JsonObject obj)
        {

            obj.Remove("presets");
            obj.Remove(nameof(PluginSettings.Presets));
        }

        return node?.ToJsonString(Options) ?? "{}";
    }

    public static int TrimInflatedPresets(PluginSettings settings, long maxBytes = 2L * 1024 * 1024)
    {
        var touched = 0;
        for (var i = settings.Presets.Count - 1; i >= 0; i--)
        {
            var preset = settings.Presets[i];
            var json = preset.Json;
            if (string.IsNullOrWhiteSpace(json))
            {
                settings.Presets.RemoveAt(i);
                touched++;
                continue;
            }

            if (json.Length <= maxBytes && !json.Contains("\"presets\"", StringComparison.Ordinal)
                && !json.Contains("\"Presets\"", StringComparison.Ordinal))
                continue;

            try
            {
                if (JsonNode.Parse(json) is JsonObject obj)
                {
                    obj.Remove("presets");
                    obj.Remove(nameof(PluginSettings.Presets));
                    preset.Json = obj.ToJsonString(Options);
                }

                if (preset.Json.Length > maxBytes)
                {
                    settings.Presets.RemoveAt(i);
                    touched++;
                }
                else
                {
                    touched++;
                }
            }
            catch
            {
                settings.Presets.RemoveAt(i);
                touched++;
            }
        }

        return touched;
    }

    public static PluginSettings? Restore(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<PluginSettings>(json, Options); }
        catch { return null; }
    }

    public static string Export(SettingsPreset preset)
    {
        JsonNode settings;
        try { settings = JsonNode.Parse(preset.Json) ?? new JsonObject(); }
        catch { settings = new JsonObject(); }

        var root = new JsonObject
        {
            ["format"] = FileFormat,
            ["version"] = 1,
            ["name"] = string.IsNullOrWhiteSpace(preset.Name) ? "预设" : preset.Name.Trim(),
            ["createdAt"] = string.IsNullOrWhiteSpace(preset.CreatedAt)
                ? DateTime.Now.ToString("s")
                : preset.CreatedAt,
            ["settings"] = settings,
        };
        return root.ToJsonString(FileOptions);
    }

    public static IReadOnlyList<SettingsPreset> Import(string? json, string? fallbackName = null)
    {
        var result = new List<SettingsPreset>();
        if (string.IsNullOrWhiteSpace(json)) return result;

        JsonNode? root;
        try { root = JsonNode.Parse(json.TrimStart('\uFEFF')); }
        catch { return result; }
        if (root is null) return result;

        var fallback = CleanName(fallbackName) ?? "导入预设";
        if (root is JsonArray array)
        {
            AddImported(array, fallback, result);
            return result;
        }

        if (root is not JsonObject obj) return result;
        var nested = Find(obj, "presets");
        if (nested is JsonArray presets)
        {
            AddImported(presets, fallback, result);
            return result;
        }

        var preset = ReadPreset(obj, fallback);
        if (preset is not null) result.Add(preset);
        return result;
    }

    private static void AddImported(JsonArray items, string fallback, List<SettingsPreset> result)
    {
        var index = 1;
        foreach (var item in items)
        {
            var name = items.Count > 1 ? $"{fallback} {index++}" : fallback;
            if (item is JsonObject obj && ReadPreset(obj, name) is { } preset)
                result.Add(preset);
        }
    }

    private static SettingsPreset? ReadPreset(JsonObject obj, string fallback)
    {
        var name = CleanName(AsString(Find(obj, "name"))) ?? fallback;
        var created = AsString(Find(obj, "createdAt")) ?? DateTime.Now.ToString("s");

        JsonNode? settingsNode = null;
        if (Find(obj, "settings") is { } settings)
            settingsNode = settings is JsonValue value && value.TryGetValue<string>(out var text)
                ? ParseNode(text)
                : settings.DeepClone();
        else if (Find(obj, "json") is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var presetJson))
            settingsNode = ParseNode(presetJson);
        else if (Find(obj, "preset") is JsonObject presetObject)
            return ReadPreset(presetObject, name);
        else
            settingsNode = obj.DeepClone();

        if (settingsNode is not JsonObject settingsObject) return null;
        Remove(settingsObject, "presets");

        var normalized = settingsObject.ToJsonString(Options);
        if (Restore(normalized) is null) return null;

        return new SettingsPreset { Name = name, Json = normalized, CreatedAt = created };
    }

    private static JsonNode? ParseNode(string text)
    {
        try { return JsonNode.Parse(text); }
        catch { return null; }
    }

    private static JsonNode? Find(JsonObject obj, string name)
    {
        if (obj.TryGetPropertyValue(name, out var exact)) return exact;
        foreach (var pair in obj)
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                return pair.Value;
        return null;
    }

    private static void Remove(JsonObject obj, string name)
    {
        foreach (var key in obj.Select(pair => pair.Key)
                     .Where(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase)).ToList())
            obj.Remove(key);
    }

    private static string? AsString(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var clean = name.Trim();
        return clean.Length > 60 ? clean[..60] : clean;
    }
}
