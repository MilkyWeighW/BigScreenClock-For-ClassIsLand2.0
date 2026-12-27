namespace LargeScreenClockRevived.Models;

public enum ClockThemeMode
{

    Follow = 0,

    Light = 1,

    Dark = 2,

    Auto = 3,
}

public sealed class ClockThemePalette
{

    public required bool IsLight { get; init; }

    public required string TextPrimary { get; init; }

    public required string TextBody { get; init; }

    public required string TextSecondary { get; init; }

    public required string TextMuted { get; init; }

    public required string TextFaint { get; init; }

    public required string Countdown { get; init; }

    public required string Divider { get; init; }

    public required string ButtonForeground { get; init; }

    public required string ButtonBackground { get; init; }

    public required string ButtonHover { get; init; }

    public required string PopupBackground { get; init; }

    public required string PopupBorder { get; init; }

    public required string PopupText { get; init; }

    public required string VolumeTrack { get; init; }

    public required string PanelBackground { get; init; }

    public required string BackgroundColor { get; init; }

    public required string FontColor { get; init; }

    public required string CourseInfoColor { get; init; }

    public required string NoiseTitleColor { get; init; }

    public required string ProgressColor { get; init; }

    public required string RainColor { get; init; }
}

public static class ClockTheme
{

    public const int VariantUnknown = -1;

    public const int VariantLight = 0;

    public const int VariantDark = 1;

    public static readonly ClockThemePalette Dark = new()
    {
        IsLight = false,
        TextPrimary = "#FFFFFF",
        TextBody = "#DDFFFFFF",
        TextSecondary = "#AAFFFFFF",
        TextMuted = "#66FFFFFF",
        TextFaint = "#40FFFFFF",
        Countdown = "#FFFFDD",
        Divider = "#66FFFFFF",

        ButtonForeground = "#FFFFFF",
        ButtonBackground = "#59000000",
        ButtonHover = "#80000000",
        PopupBackground = "#14141F",
        PopupBorder = "#44FFFFFF",
        PopupText = "#DDFFFFFF",
        VolumeTrack = "#B31C3047",
        PanelBackground = "#1A1A2E",
        BackgroundColor = "#000000",
        FontColor = "#FFFFFF",
        CourseInfoColor = "#88CCFF",
        NoiseTitleColor = "#BBFFFFFF",
        ProgressColor = "#4FC3F7",
        RainColor = "#7FD4FF",
    };

    public static readonly ClockThemePalette Light = new()
    {
        IsLight = true,
        TextPrimary = "#000000",
        TextBody = "#DD000000",
        TextSecondary = "#99000000",
        TextMuted = "#66000000",
        TextFaint = "#40000000",
        Countdown = "#8A6D00",
        Divider = "#55000000",

        ButtonForeground = "#000000",
        ButtonBackground = "#59FFFFFF",
        ButtonHover = "#80FFFFFF",
        PopupBackground = "#FFFFFF",
        PopupBorder = "#22000000",
        PopupText = "#DD000000",
        VolumeTrack = "#B3D5DEE8",
        PanelBackground = "#E8EDF3",
        BackgroundColor = "#FFFFFF",
        FontColor = "#000000",
        CourseInfoColor = "#1565C0",
        NoiseTitleColor = "#99000000",
        ProgressColor = "#0288D1",
        RainColor = "#0277BD",
    };

    public static int ResolveVariant(ClockThemeMode mode, bool ciIsDark, bool? backgroundIsDark = null) => mode switch
    {
        ClockThemeMode.Light => VariantLight,
        ClockThemeMode.Dark => VariantDark,

        ClockThemeMode.Auto => backgroundIsDark is { } dark
            ? (dark ? VariantLight : VariantDark)
            : (ciIsDark ? VariantDark : VariantLight),
        _ => ciIsDark ? VariantDark : VariantLight,
    };

    public static ClockThemePalette PaletteOf(int variant)
            => variant == VariantLight ? Light : Dark;

    public static ClockThemePalette Resolve(ClockThemeMode mode, bool ciIsDark, bool? backgroundIsDark = null)
            => PaletteOf(ResolveVariant(mode, ciIsDark, backgroundIsDark));
}
