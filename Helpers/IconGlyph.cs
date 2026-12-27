using ClassIsland.Core.Icons;

namespace LargeScreenClockRevived.Helpers;

public static class IconGlyph
{

    public static string Of(LucideIconKind kind) => kind switch
    {
        LucideIconKind.Sun => "\uF467",
        LucideIconKind.CloudSun => "\uF44F",
        LucideIconKind.Cloud => "\uF43D",
        LucideIconKind.CloudDrizzle => "\uF43F",
        LucideIconKind.CloudLightning => "\uF46B",
        LucideIconKind.CloudSnow => "\uF45B",
        LucideIconKind.CloudRain => "\uF453",
        LucideIconKind.Snowflake => "\uF461",
        LucideIconKind.CloudFog => "\uF443",
        LucideIconKind.Wind => "\uF441",
        LucideIconKind.Droplets => "\uE795",
        LucideIconKind.Flame => "\uE83D",
        LucideIconKind.Hourglass => "\uE9A8",
        LucideIconKind.Thermometer => "\uF1B4",
        LucideIconKind.CircleCheck => "\uE426",
        LucideIconKind.Webcam => "\uE392",
        _ => "\uF431"
    };

    public static string Of(string? name, LucideIconKind fallback = LucideIconKind.TriangleAlert)
            => !string.IsNullOrEmpty(name) && Enum.TryParse<LucideIconKind>(name, out var kind)
                ? Of(kind)
                : Of(fallback);
}
