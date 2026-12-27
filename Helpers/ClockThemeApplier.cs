using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Helpers;

public static class ClockThemeApplier
{

    public static bool Apply(PluginSettings settings, bool ciIsDark)
    {
        var variant = ClockTheme.ResolveVariant(EffectiveMode(settings), ciIsDark, BackgroundIsDark(settings));
        if (settings.AppliedPaletteVariant == variant) return false;

        Capture(settings, settings.AppliedPaletteVariant);
        Restore(settings, variant);
        settings.AppliedPaletteVariant = variant;
        return true;
    }

    public static ClockThemeMode EffectiveMode(PluginSettings settings)
            => settings.BackgroundEnabled
                ? ((BackgroundThemeMode)settings.BackgroundThemeMode).ToClockThemeMode()
                : (ClockThemeMode)settings.ThemeMode;

    public static bool? BackgroundIsDark(PluginSettings settings)
    {
        var path = BackgroundImageStore.ResolvePath(settings.BackgroundImageFile);
        return BackgroundImageStore.ReadLuminance(path) is { } luminance
            ? BackgroundTone.IsDark(luminance, settings.BackgroundDim)
            : null;
    }

    public static ClockThemePalette ResolvePalette(PluginSettings settings, bool ciIsDark)
            => ClockTheme.Resolve(EffectiveMode(settings), ciIsDark, BackgroundIsDark(settings));

    public static void MigrateLegacySettings(PluginSettings settings)
    {
        if (settings.AppliedPaletteVariant != ClockTheme.VariantUnknown) return;

        Capture(settings, ClockTheme.VariantDark);
        settings.ThemeMode = (int)ClockThemeMode.Dark;
        settings.AppliedPaletteVariant = ClockTheme.VariantDark;
    }

    public static ThemeColorSet SetOf(PluginSettings settings, int variant)
            => variant == ClockTheme.VariantLight ? settings.LightColors : settings.DarkColors;

    public static void Capture(PluginSettings settings, int variant)
    {
        var set = SetOf(settings, variant);
        set.Background = settings.BackgroundColor;
        set.Font = settings.FontColor;
        set.CourseInfo = settings.CourseInfoColor;
        set.NoiseTitle = settings.NoiseTitleColor;
        set.Progress = settings.ProgressColor;
        set.Rain = settings.RainColor;
    }

    public static void Restore(PluginSettings settings, int variant)
    {
        var set = SetOf(settings, variant);
        settings.BackgroundColor = set.Background;
        settings.FontColor = set.Font;
        settings.CourseInfoColor = set.CourseInfo;
        settings.NoiseTitleColor = set.NoiseTitle;
        settings.ProgressColor = set.Progress;
        settings.RainColor = set.Rain;
    }

    public static bool SyncAccent(PluginSettings settings, string? ciAccent)
    {
        var next = settings.FollowClassIslandAccent && !string.IsNullOrWhiteSpace(ciAccent)
            ? ciAccent.Trim()
            : "";
        if (string.Equals(settings.ThemeAccentColor, next, StringComparison.OrdinalIgnoreCase)) return false;
        settings.ThemeAccentColor = next;
        return true;
    }

    public static string ResolveProgressColor(PluginSettings settings, ClockThemePalette palette)
    {
        var userColor = settings.ProgressColor;
        if (!settings.FollowClassIslandAccent) return userColor;
        if (string.IsNullOrWhiteSpace(settings.ThemeAccentColor)) return userColor;
        return IsPaletteDefault(userColor, palette.ProgressColor) ? settings.ThemeAccentColor : userColor;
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
