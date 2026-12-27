namespace LargeScreenClockRevived.Models;

public static class SemanticColors
{

    public static string CountNormalHex(bool light) => light ? "#B58900" : "#FFDE02";

    public static string CountNoisyHex(bool light) => light ? "#C62828" : "#FF5555";

    public static string EarthquakeHex(double intensity, bool light) => (intensity, light) switch
    {
        ( <= 2, false) => "#55AAFF",
        ( <= 2, true) => "#1976D2",
        ( <= 4, false) => "#FFDD44",
        ( <= 4, true) => "#B58900",
        ( <= 6, false) => "#FF9933",
        ( <= 6, true) => "#E06C00",
        (_, false) => "#FF5555",
        (_, true) => "#D32F2F",
    };

    public static string? AlertHex(string? level, bool light) => (level, light) switch
    {
        ("蓝色", false) => "#55AAFF",
        ("蓝色", true) => "#1976D2",
        ("黄色", false) => "#FFDD44",
        ("黄色", true) => "#B58900",
        ("橙色", false) => "#FF9933",
        ("橙色", true) => "#E06C00",
        ("红色", false) => "#FF5555",
        ("红色", true) => "#D32F2F",
        _ => null,
    };
}
