using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using ClassIsland.Core;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.ViewModels;

namespace LargeScreenClockRevived.Views;

public partial class ClockSurface
{
    private const double ClockVolumeGap = 24;

    private bool _applyingLayout;

    private void ApplyBodyPositions()
    {
        if (Settings is not { } settings) return;
        if (_applyingLayout) return;
        var areaHeight = BodyArea.Bounds.Height;
        if (areaHeight <= 0) return;

        _applyingLayout = true;
        try
        {

            const double topLimit = 0.0;

            var areaWidth = BodyArea.Bounds.Width;
            if (areaWidth > 0)
            {
                var volumeWidth = settings.GetComponentLayout("volume").VolumeBarWidthPercent;
                var barWidth = Math.Round(areaWidth * Math.Clamp(volumeWidth, 10, 100) / 100.0);
                if (Math.Abs(VolumePanel.Width - barWidth) > 0.5)
                    VolumePanel.Width = barWidth;
            }

            var clockHeight = ClockStrip.Bounds.Height;
            var volumeVisible = VolumeHost.IsVisible;
            var volumeHeight = VolumeHost.Bounds.Height;

            var clockFirst = ClockOrder(settings) <= EffectiveOrder(settings, "volume");

            double clockTop, clockLower, clockUpper;
            double volumeTop, volumeLower, volumeUpper;

            if (clockFirst)
            {
                clockLower = topLimit;
                clockUpper = Math.Max(clockLower, areaHeight - clockHeight);
                clockTop = Math.Clamp(TopFor(settings.ClockPositionPercent, areaHeight, clockHeight), clockLower, clockUpper);

                volumeLower = clockTop + clockHeight + ClockVolumeGap;
                volumeUpper = Math.Max(0, areaHeight - volumeHeight);
                if (!volumeVisible)
                {
                    volumeTop = 0;
                }
                else if (volumeLower <= volumeUpper)
                {
                    volumeTop = Math.Clamp(TopFor(settings.VolumePositionPercent, areaHeight, volumeHeight), volumeLower, volumeUpper);
                }
                else
                {
                    var above = clockTop - ClockVolumeGap - volumeHeight;
                    volumeTop = above >= 0
                        ? Math.Clamp(TopFor(settings.VolumePositionPercent, areaHeight, volumeHeight), 0, above)
                        : Math.Clamp(TopFor(settings.VolumePositionPercent, areaHeight, volumeHeight), 0, volumeUpper);
                }
            }
            else
            {
                volumeLower = topLimit;
                volumeUpper = Math.Max(0, areaHeight - volumeHeight);
                volumeTop = volumeVisible
                    ? Math.Clamp(TopFor(settings.VolumePositionPercent, areaHeight, volumeHeight), volumeLower, volumeUpper)
                    : 0.0;

                clockLower = volumeVisible ? volumeTop + volumeHeight + ClockVolumeGap : topLimit;
                clockUpper = Math.Max(clockLower, areaHeight - clockHeight);
                if (clockLower <= areaHeight - clockHeight)
                {
                    clockTop = Math.Clamp(TopFor(settings.ClockPositionPercent, areaHeight, clockHeight), clockLower, clockUpper);
                }
                else
                {
                    var above = volumeTop - ClockVolumeGap - clockHeight;
                    clockTop = above >= 0
                        ? Math.Clamp(TopFor(settings.ClockPositionPercent, areaHeight, clockHeight), 0, above)
                        : clockLower;
                }
            }

            if (volumeVisible) SetTop(VolumeHost, volumeTop);
            SetTop(ClockStrip, clockTop);

        }
        finally
        {
            _applyingLayout = false;
        }
    }

    private static int ClockOrder(PluginSettings settings)
    {
        var order = int.MaxValue;
        foreach (var id in PluginSettings.ClockComponentIds)
            order = Math.Min(order, EffectiveOrder(settings, id));
        return order;
    }

    private void UpdateClockSeparators()
    {

        var showColon = Settings?.ShowClockColon ?? true;
        HourMinuteSeparator.IsVisible = showColon && HourHost.IsVisible && MinuteHost.IsVisible;
        MinuteSecondSeparator.IsVisible = showColon && MinuteHost.IsVisible && SecondHost.IsVisible;
        SecondMillisecondSeparator.IsVisible = SecondHost.IsVisible && MillisecondHost.IsVisible;
    }

    private static double TopFor(double percent, double areaHeight, double height)
            => percent / 100.0 * areaHeight - height / 2.0;

    private static void SetTop(Control block, double top)
    {
        if (Math.Abs(block.Margin.Top - top) > 0.5)
            block.Margin = new Thickness(0, top, 0, 0);
    }
}
