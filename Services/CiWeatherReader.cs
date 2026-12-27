using System.Text.Json;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public static class CiWeatherReader
{

    public static readonly IReadOnlyDictionary<string, string> WeatherIcons = new Dictionary<string, string>
    {
        ["00"] = "Sun",
        ["01"] = "CloudSun",
        ["02"] = "Cloud",
        ["03"] = "CloudDrizzle",
        ["04"] = "CloudLightning",
        ["05"] = "CloudLightning",
        ["06"] = "CloudSnow",
        ["07"] = "CloudRain",
        ["08"] = "CloudRain",
        ["09"] = "CloudRain",
        ["10"] = "CloudRain",
        ["11"] = "CloudRain",
        ["12"] = "CloudRain",
        ["13"] = "Snowflake",
        ["14"] = "CloudSnow",
        ["15"] = "Snowflake",
        ["16"] = "Snowflake",
        ["17"] = "CloudRain",
        ["18"] = "CloudRain",
        ["19"] = "CloudFog",
        ["20"] = "CloudRain",
        ["21"] = "CloudRain",
        ["22"] = "CloudFog",
        ["23"] = "CloudFog",
        ["24"] = "Wind",
        ["25"] = "CloudSnow",
        ["26"] = "Snowflake",
        ["27"] = "Droplets",
        ["28"] = "Droplets",
        ["29"] = "Droplets",
        ["30"] = "Flame",
        ["31"] = "Flame",
        ["32"] = "Wind",
        ["33"] = "Wind",
        ["34"] = "CloudSun",
        ["53"] = "Hourglass",
    };

    public static readonly IReadOnlyDictionary<string, string> WeatherTextCn = new Dictionary<string, string>
    {
        ["00"] = "晴",
        ["01"] = "多云",
        ["02"] = "阴",
        ["03"] = "阵雨",
        ["04"] = "雷阵雨",
        ["05"] = "雷阵雨伴有冰雹",
        ["06"] = "雨夹雪",
        ["07"] = "小雨",
        ["08"] = "中雨",
        ["09"] = "大雨",
        ["10"] = "暴雨",
        ["11"] = "大暴雨",
        ["12"] = "特大暴雨",
        ["13"] = "阵雪",
        ["14"] = "小雪",
        ["15"] = "中雪",
        ["16"] = "大雪",
        ["17"] = "暴雪",
        ["18"] = "雾",
        ["19"] = "冻雨",
        ["20"] = "沙尘暴",
        ["21"] = "小到中雨",
        ["22"] = "中到大雨",
        ["23"] = "大到暴雨",
        ["24"] = "暴雨到大暴雨",
        ["25"] = "大暴雨到特大暴雨",
        ["26"] = "小雪到中雪",
        ["27"] = "中雪到大雪",
        ["28"] = "大雪到暴雪",
        ["29"] = "浮尘",
        ["30"] = "扬沙",
        ["31"] = "强沙尘暴",
        ["32"] = "霾",
        ["33"] = "晴间多云",
        ["34"] = "多云间阴",
    };

    public static string? GetWeatherDescription(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var padded = code.PadLeft(2, '0');
        return WeatherTextCn.TryGetValue(padded, out var text) ? text : null;
    }

    public static (string? WeatherCode, string? Temperature, List<AlertInfo> Alerts) ReadLastWeather(string settingsPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
            return TryGetProp(doc.RootElement, "LastWeatherInfo", out var lw)
                ? ReadWeatherFrom(lw)
                : (null, null, new());
        }
        catch
        {
            return (null, null, new());
        }
    }

    public static ((string? WeatherCode, string? Temperature, List<AlertInfo> Alerts) Weather,
            int? RainHours, string? RainReminder) ReadAll(string settingsPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (!TryGetProp(doc.RootElement, "LastWeatherInfo", out var lw))
                return ((null, null, new()), null, null);

            var weather = ReadWeatherFrom(lw);
            var (minutely, hourly) = ReadRainArraysFrom(lw);
            return (weather, ComputeRainHours(minutely, hourly), ComputeRainReminder(minutely, hourly));
        }
        catch
        {
            return ((null, null, new()), null, null);
        }
    }

    private static (string? WeatherCode, string? Temperature, List<AlertInfo> Alerts) ReadWeatherFrom(JsonElement lw)
    {
        if (!TryGetProp(lw, "current", out var current)) return (null, null, new());

        var code = TryGetProp(current, "weather", out var w) ? w.GetString() : null;
        if (!string.IsNullOrEmpty(code)) code = code.PadLeft(2, '0');

        var temp = TryGetProp(current, "temperature", out var t)
            && TryGetProp(t, "value", out var tv)
            ? tv.GetString()
            : null;

        var alerts = new List<AlertInfo>();
        if (TryGetProp(lw, "alerts", out var alertsEl) && alertsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in alertsEl.EnumerateArray())
            {
                var title = GetStr(a, "title");
                if (string.IsNullOrWhiteSpace(title)) continue;
                alerts.Add(new AlertInfo
                {
                    Title = title,
                    Level = GetStr(a, "level"),
                    Type = GetStr(a, "type"),
                    Detail = GetStr(a, "detail"),
                });
            }
        }

        return (code, temp, alerts);
    }

    public static readonly IReadOnlySet<string> RainCodes = new HashSet<string>
    {
        "03", "04", "05", "06", "07", "08", "09", "10", "11", "12",
        "13", "14", "15", "16", "17", "19",
        "21", "22", "23", "24", "25", "26", "27", "28",
    };

    public static string? ReadRainReminder(string settingsPath)
    {
        var (minutely, hourly) = ReadRainArrays(settingsPath);
        return ComputeRainReminder(minutely, hourly);
    }

    public static int? ReadRainHours(string settingsPath)
    {
        var (minutely, hourly) = ReadRainArrays(settingsPath);
        return ComputeRainHours(minutely, hourly);
    }

    private static (int[]? Minutely, int[]? Hourly) ReadRainArrays(string settingsPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
            return TryGetProp(doc.RootElement, "LastWeatherInfo", out var lw)
                ? ReadRainArraysFrom(lw)
                : (null, null);
        }
        catch
        {
            return (null, null);
        }
    }

    private static (int[]? Minutely, int[]? Hourly) ReadRainArraysFrom(JsonElement lw)
    {
        int[]? minutely = null;
        if (TryGetProp(lw, "minutely", out var minEl)
            && TryGetProp(minEl, "precipitation", out var precEl)
            && TryGetProp(precEl, "value", out var mv) && mv.ValueKind == JsonValueKind.Array)
            minutely = ReadIntArray(mv);

        int[]? hourly = null;
        if (TryGetProp(lw, "forecastHourly", out var fhEl)
            && TryGetProp(fhEl, "weather", out var whEl)
            && TryGetProp(whEl, "value", out var hv) && hv.ValueKind == JsonValueKind.Array)
            hourly = ReadIntArray(hv);

        return (minutely, hourly);
    }

    public static string? ComputeRainReminder(IReadOnlyList<int>? minutely, IReadOnlyList<int>? hourlyWeather)
    {
        if (minutely is { Count: > 0 })
        {
            for (var i = 0; i < minutely.Count; i++)
            {
                if (minutely[i] <= 0) continue;
                return i == 0 ? "当前正在降雨" : $"当前地区未来{i / 60 + 1}小时内有降雨";
            }
        }

        if (hourlyWeather is { Count: > 0 })
        {
            for (var h = 0; h < hourlyWeather.Count; h++)
            {
                if (!RainCodes.Contains(hourlyWeather[h].ToString("D2"))) continue;
                return h == 0 ? "当前正在降雨" : $"当前地区未来{h}小时内有降雨";
            }
        }

        return null;
    }

    public static int? ComputeRainHours(IReadOnlyList<int>? minutely, IReadOnlyList<int>? hourlyWeather)
    {
        if (minutely is { Count: > 0 })
        {
            for (var i = 0; i < minutely.Count; i++)

                if (minutely[i] > 0) return (i + 59) / 60;
        }

        if (hourlyWeather is { Count: > 0 })
        {
            for (var h = 0; h < hourlyWeather.Count; h++)
                if (RainCodes.Contains(hourlyWeather[h].ToString("D2"))) return h;
        }

        return null;
    }

    private static int[]? ReadIntArray(JsonElement el)
    {
        var list = new List<int>();
        foreach (var v in el.EnumerateArray())
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n))
                list.Add(n);
        return list.ToArray();
    }

    private static string? GetStr(JsonElement el, string name)
        => TryGetProp(el, name, out var p) ? p.GetString() : null;

    private static bool TryGetProp(JsonElement el, string name, out JsonElement value)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out value)) return true;
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in el.EnumerateObject())
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = p.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }
}
