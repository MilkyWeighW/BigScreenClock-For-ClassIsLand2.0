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
}
