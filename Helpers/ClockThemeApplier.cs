using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Helpers;

public static class ClockThemeApplier
{

    public static bool Apply(PluginSettings settings, bool ciIsDark)
    {
        var variant = ClockTheme.ResolveVariant(ClockThemeMode.Follow, ciIsDark);
        if (settings.AppliedPaletteVariant == variant) return false;

        Capture(settings, settings.AppliedPaletteVariant);
        Restore(settings, variant);
        settings.AppliedPaletteVariant = variant;
        return true;
    }

    public static bool? BackgroundIsDark(PluginSettings settings)
    {
        var path = BackgroundImageStore.ResolvePath(settings.BackgroundImageFile);
        return BackgroundImageStore.ReadLuminance(path) is { } luminance
            ? BackgroundTone.IsDark(luminance, settings.BackgroundDim)
            : null;
    }

    public static ClockThemePalette ResolvePalette(PluginSettings settings, bool ciIsDark)
            => ClockTheme.Resolve(ClockThemeMode.Follow, ciIsDark);

    public static void MigrateLegacySettings(PluginSettings settings)
    {
        if (settings.AppliedPaletteVariant != ClockTheme.VariantUnknown) return;

        Capture(settings, ClockTheme.VariantDark);
        settings.AppliedPaletteVariant = ClockTheme.VariantDark;
    }

    public static ThemeColorSet SetOf(PluginSettings settings, int variant)
            => variant == ClockTheme.VariantLight ? settings.LightColors : settings.DarkColors;

    public static void Capture(PluginSettings settings, int variant)
    {
        var set = SetOf(settings, variant);
        set.Background = settings.BackgroundColor;
        set.Font = settings.FontColor;
        set.NoiseTitle = settings.NoiseTitleColor;
        set.Progress = settings.ProgressColor;
        set.Rain = settings.RainColor;
    }

    public static void Restore(PluginSettings settings, int variant)
    {
        var set = SetOf(settings, variant);
        settings.BackgroundColor = set.Background;
        settings.FontColor = set.Font;
        settings.NoiseTitleColor = set.NoiseTitle;
        settings.ProgressColor = set.Progress;
        settings.RainColor = set.Rain;
    }

    public static string ResolveProgressColor(PluginSettings settings, ClockThemePalette palette)
    {
        var userColor = settings.ProgressColor;
        if (!IsPaletteDefault(userColor, palette.ProgressColor)) return userColor;
        var accent = CiThemeReader.TryReadAccentColor();
        return string.IsNullOrWhiteSpace(accent) ? userColor : accent;
    }

    public static string ResolveProgressColor(PluginSettings settings)
            => ResolveProgressColor(settings, ClockTheme.PaletteOf(settings.AppliedPaletteVariant));

    private static bool IsPaletteDefault(string value, string paletteDefault)
    {
        if (string.Equals(value, paletteDefault, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            return ColorEquals(value, paletteDefault);
        }
        catch
        {
            return false;
        }
    }

    private static bool ColorEquals(string a, string b)
    {
        var ca = ParseRgb(a);
        var cb = ParseRgb(b);
        return ca == cb;
    }

    private static uint ParseRgb(string hex)
    {
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 8) s = s.Substring(2);
        if (s.Length == 3)
        {
            s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
        }
        if (s.Length != 6) throw new FormatException($"无法解析颜色：{hex}");
        return Convert.ToUInt32(s, 16);
    }
}
