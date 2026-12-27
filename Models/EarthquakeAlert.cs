using System.Globalization;

namespace LargeScreenClockRevived.Models;

public record EarthquakeAlert(string Line1, string Line2, double Intensity, int SecondsLeft)
{

    public static string CountdownLine(int secondsLeft) => $"横波还有 {secondsLeft} 秒到达";

    public EarthquakeAlert WithSecondsLeft(int secondsLeft)
            => this with { Line1 = CountdownLine(secondsLeft), SecondsLeft = secondsLeft };
}

public static class EarthquakeAlertBuilder
{

    private static readonly string[] ShockTimeFormats =
    {
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd HH:mm:ss.fff",
        "yyyy-MM-dd HH时mm分ss秒",
        "yyyy-MM-dd HH时mm时ss",
    };

    public static EarthquakeAlert? Build(string? placeName, double magnitude, string? shockTime,
                                             double intensity, double threshold, double countdownSeconds,
                                             DateTime now)
    {
        if (string.IsNullOrWhiteSpace(placeName)) return null;
        if (!TryParseShockTime(shockTime, out var shock)) return null;
        if (intensity <= threshold) return null;

        var secondsLeft = (shock.AddSeconds(countdownSeconds) - now).TotalSeconds;
        if (secondsLeft < 0.5) return null;

        var shown = (int)Math.Round(secondsLeft);
        return new EarthquakeAlert(
            EarthquakeAlert.CountdownLine(shown),
            $"{placeName} 发生 {magnitude:0.#} 级地震",
            intensity,
            shown);
    }

    public static bool TryParseShockTime(string? value, out DateTime result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        return DateTime.TryParseExact(value, ShockTimeFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out result);
    }
}
