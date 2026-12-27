namespace LargeScreenClockRevived.Models;

public sealed class ThemeColorSet
{
    public string Background { get; set; } = "#000000";
    public string Font { get; set; } = "#FFFFFF";
    public string CourseInfo { get; set; } = "#88CCFF";
    public string NoiseTitle { get; set; } = "#BBFFFFFF";
    public string Progress { get; set; } = "#4FC3F7";
    public string Rain { get; set; } = "#7FD4FF";

    public static ThemeColorSet FromPalette(ClockThemePalette p) => new()
    {
        Background = p.BackgroundColor,
        Font = p.FontColor,
        CourseInfo = p.CourseInfoColor,
        NoiseTitle = p.NoiseTitleColor,
        Progress = p.ProgressColor,
        Rain = p.RainColor,
    };

    public IEnumerable<string> Values()
    {
        yield return Background;
        yield return Font;
        yield return CourseInfo;
        yield return NoiseTitle;
        yield return Progress;
        yield return Rain;
    }
}
