using Avalonia.Media;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Helpers;

public sealed class ClockBrushes
{

    public bool IsLight { get; }

    public IBrush TextPrimary { get; }
    public IBrush TextBody { get; }
    public IBrush TextSecondary { get; }
    public IBrush TextMuted { get; }
    public IBrush TextFaint { get; }
    public IBrush Countdown { get; }
    public IBrush Divider { get; }
    public IBrush ButtonForeground { get; }
    public IBrush ButtonBackground { get; }
    public IBrush ButtonHover { get; }
    public IBrush PopupBackground { get; }
    public IBrush PopupBorder { get; }
    public IBrush PopupText { get; }
    public IBrush VolumeTrack { get; }
    public IBrush PanelBackground { get; }

    private ClockBrushes(ClockThemePalette p)
    {
        IsLight = p.IsLight;
        TextPrimary = Solid(p.TextPrimary);
        TextBody = Solid(p.TextBody);
        TextSecondary = Solid(p.TextSecondary);
        TextMuted = Solid(p.TextMuted);
        TextFaint = Solid(p.TextFaint);
        Countdown = Solid(p.Countdown);
        Divider = Solid(p.Divider);
        ButtonForeground = Solid(p.ButtonForeground);
        ButtonBackground = Solid(p.ButtonBackground);
        ButtonHover = Solid(p.ButtonHover);
        PopupBackground = Solid(p.PopupBackground);
        PopupBorder = Solid(p.PopupBorder);
        PopupText = Solid(p.PopupText);
        VolumeTrack = Solid(p.VolumeTrack);
        PanelBackground = Solid(p.PanelBackground);
    }

    public static ClockBrushes From(ClockThemePalette palette) => new(palette);

    private static IBrush Solid(string hex) => new SolidColorBrush(Color.Parse(hex));
}
