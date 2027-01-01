using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Helpers;

public static class ClockThemeApplier
{

    public static bool? BackgroundIsDark(PluginSettings settings)
    {
        var path = BackgroundImageStore.ResolvePath(settings.BackgroundImageFile);
        return BackgroundImageStore.ReadLuminance(path) is { } luminance
            ? BackgroundTone.IsDark(luminance, settings.BackgroundDim)
            : null;
    }

    public static ClockThemePalette ResolvePalette(PluginSettings settings, bool ciIsDark)
            => ClockTheme.Dark;

    public static string ResolveProgressColor(PluginSettings settings) => settings.ProgressColor;

    public static bool ReleaseThemeFollowedColors(PluginSettings settings)
    {
        if (settings.AppliedPaletteVariant != ClockTheme.VariantLight) return false;

        var light = settings.LightColors;
        if (!SameColor(settings.BackgroundColor, light.Background) ||
            !SameColor(settings.FontColor, light.Font) ||
            !SameColor(settings.NoiseTitleColor, light.NoiseTitle) ||
            !SameColor(settings.ProgressColor, light.Progress) ||
            !SameColor(settings.RainColor, light.Rain))
            return false;

        var dark = settings.DarkColors;
        settings.BackgroundColor = dark.Background;
        settings.FontColor = dark.Font;
        settings.NoiseTitleColor = dark.NoiseTitle;
        settings.ProgressColor = dark.Progress;
        settings.RainColor = dark.Rain;
        settings.AppliedPaletteVariant = ClockTheme.VariantDark;
        return true;
    }

    private static bool SameColor(string? left, string? right)
    {
        if (string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        try
        {
            var a = Avalonia.Media.Color.Parse(left.Trim());
            var b = Avalonia.Media.Color.Parse(right.Trim());
            return a == b;
        }
        catch
        {
            return false;
        }
    }
}
