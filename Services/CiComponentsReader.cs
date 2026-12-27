using System.Reflection;

namespace LargeScreenClockRevived.Services;

public static class CiComponentsReader
{
    public const string TextSettingsTypeName = "TextComponentSettings";

    public static string? Extract(object? settings)
    {
        if (settings is null) return null;
        if (settings.GetType().Name != TextSettingsTypeName) return null;

        var text = GetProp<string>(settings, "TextContent");
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static T? GetProp<T>(object obj, string name)
    {
        var prop = obj.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (prop is null) return default;
        var value = prop.GetValue(obj);
        return value is null ? default : (T)value;
    }
}
