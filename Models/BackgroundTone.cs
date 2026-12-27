namespace LargeScreenClockRevived.Models;

public static class BackgroundTone
{

    public const double DarkThreshold = 0.5;

    public static double AverageLuminance(ReadOnlySpan<uint> bgra)
    {
        double sum = 0;
        var n = 0;

        foreach (var p in bgra)
        {
            if ((p >> 24) == 0) continue;
            sum += 0.2126 * ((p >> 16) & 0xFF) + 0.7152 * ((p >> 8) & 0xFF) + 0.0722 * (p & 0xFF);
            n++;
        }

        return n == 0 ? DarkThreshold : sum / n / 255.0;
    }

    public static bool IsDark(double luminance, double dim)
    {
        var alpha = Math.Clamp(Math.Abs(dim), 0, 100) / 100.0;

        var effective = dim < 0 ? luminance * (1 - alpha) : luminance * (1 - alpha) + alpha;
        return effective < DarkThreshold;
    }
}
