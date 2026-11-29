using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

/// <summary>
/// 预设的序列化（1.4.3.0）：与 <see cref="SettingsStore"/> 用同一套 JSON 规则
/// （camelCase + 不写 null + 中文不转义），这样预设字符串直接可读、可手改。
/// </summary>
public static class PresetStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    /// <summary>
    /// 把整份设置压成一个预设字符串。
    ///
    /// **必须排除预设列表本身**：<see cref="PluginSettings.Presets"/> 里每一项都存着一份完整设置的 JSON，
    /// 若把列表也一起序列化，第 n 个预设就会包含前 n-1 个预设的全部内容（近似指数增长），
    /// Settings.json 也会跟着膨胀到几十 MB 乃至 GB。快照只描述「设置」，不描述「预设清单」。
    /// </summary>
    public static string Capture(PluginSettings settings)
    {
        var node = JsonSerializer.SerializeToNode(settings, Options);
        if (node is JsonObject obj)
        {
            // 键名随全局 camelCase 策略；两套都删一遍，容忍策略变化与手改过的旧数据。
            obj.Remove("presets");
            obj.Remove(nameof(PluginSettings.Presets));
        }

        return node?.ToJsonString(Options) ?? "{}";
    }

    /// <summary>
    /// 清理历史遗留的「自包含预设」：旧版本的快照把 presets 列表也写了进去，
    /// 第 n 个预设里嵌着前 n-1 个的完整 JSON（转义后体积极大）。这里就地剥掉内嵌的 presets，
    /// 超过上限或无法解析的条目直接丢弃——它们已经无法作为可用快照还原。
    /// 返回被清理/丢弃的条目数。
    /// </summary>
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

    /// <summary>把预设字符串还原成一份独立的设置实例；坏数据返回 null（绝不让设置页崩）。</summary>
    public static PluginSettings? Restore(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<PluginSettings>(json, Options); }
        catch { return null; }
    }
}
