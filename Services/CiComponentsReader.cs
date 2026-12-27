using System.Reflection;

namespace LargeScreenClockRevived.Services;

public static class CiComponentsReader
{

    public const string CountdownSettingsTypeName = "CountDownComponentSettings";

    public const string TextSettingsTypeName = "TextComponentSettings";

    public static (string? Title, string? Remaining, string? Text) Extract(object? settings, DateTime now)
    {
        if (settings is null) return (null, null, null);
        var type = settings.GetType();

        if (type.Name == CountdownSettingsTypeName)
        {
            var title = GetProp<string>(settings, "CountDownName");
            var overTime = GetProp<DateTime?>(settings, "OverTime");
            var daysLeft = GetProp<int?>(settings, "DaysLeft");
            var remaining = FormatRemaining(overTime ?? DateTime.MinValue, daysLeft, now);
            return (string.IsNullOrWhiteSpace(title) ? null : title, remaining, null);
        }

        if (type.Name == TextSettingsTypeName)
        {
            var text = GetProp<string>(settings, "TextContent");
            return (null, null, string.IsNullOrWhiteSpace(text) ? null : text);
        }

        return (null, null, null);
    }

    public static string? FormatRemaining(DateTime overTime, int? daysLeft, DateTime now)
    {
        int days;
        if (overTime != DateTime.MinValue)
        {
            days = (int)Math.Ceiling((overTime - now).TotalDays);
        }
        else if (daysLeft is not null)
        {
            days = daysLeft.Value;
        }
        else return null;

        return days switch
        {
            > 1 => $"还有 {days} 天",
            1 => "还有 1 天",
            0 => "就是今天",
            _ => $"已过 {-days} 天",
        };
    }

    private static T? GetProp<T>(object obj, string name)
    {
        var prop = obj.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (prop is null) return default;
        var v = prop.GetValue(obj);
        return v is null ? default : (T)v;
    }
}
