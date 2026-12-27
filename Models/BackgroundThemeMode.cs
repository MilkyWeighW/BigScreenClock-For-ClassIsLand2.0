namespace LargeScreenClockRevived.Models;

public enum BackgroundThemeMode
{

    Auto = 0,

    Dark = 1,

    Light = 2,
}

public static class BackgroundThemeModes
{

    public static ClockThemeMode ToClockThemeMode(this BackgroundThemeMode mode) => mode switch
    {
        BackgroundThemeMode.Dark => ClockThemeMode.Dark,
        BackgroundThemeMode.Light => ClockThemeMode.Light,
        _ => ClockThemeMode.Auto,
    };
}
