

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LargeScreenClockRevived.ViewModels;

namespace LargeScreenClockRevived.Settings;

public partial class SettingsPage
{

    public double ClockFontSize
    {
        get => _settings.ClockFontSize;
        set { BeginLayoutAdjust(); _settings.ClockFontSize = (int)value; OnPropertyChanged(nameof(ClockFontSize)); OnPropertyChanged(nameof(ClockFontSizeText)); }
    }

    public double CourseInfoFontSize
    {
        get => _settings.CourseInfoFontSize;
        set { BeginLayoutAdjust(); _settings.CourseInfoFontSize = (int)value; OnPropertyChanged(nameof(CourseInfoFontSize)); OnPropertyChanged(nameof(CourseInfoFontSizeText)); }
    }

    public double CountFontSize
    {
        get => _settings.CountFontSize;
        set { BeginLayoutAdjust(); _settings.CountFontSize = (int)value; OnPropertyChanged(nameof(CountFontSize)); OnPropertyChanged(nameof(CountFontSizeText)); }
    }

    private void BeginLayoutAdjust()
    {
        _settings.AdjustingLayout = true;
        _layoutAdjustTimer ??= CreateLayoutAdjustTimer();
        _layoutAdjustTimer.Stop();
        _layoutAdjustTimer.Start();
    }

    private DispatcherTimer CreateLayoutAdjustTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {

            if (_layoutPinned)
            {
                StartLayoutPinWatch();
                return;
            }

            timer.Stop();
            _settings.AdjustingLayout = false;
        };
        return timer;
    }

    private void HookLayoutSliders()
    {
        if (_layoutSliders.Count > 0) return;

        _layoutSliders.AddRange(new[]
        {
            ClockFontSlider, CourseInfoFontSlider, CountFontSlider,
            CameraAlertFontSlider,
        });

        foreach (var slider in _layoutSliders)
        {
            slider.AddHandler(PointerPressedEvent, OnLayoutSliderPressed, RoutingStrategies.Tunnel, true);
            slider.AddHandler(PointerReleasedEvent, OnLayoutSliderReleased, RoutingStrategies.Tunnel, true);
            slider.AddHandler(PointerCaptureLostEvent, OnLayoutSliderReleased, RoutingStrategies.Tunnel, true);
        }
    }

    private void OnLayoutSliderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        _layoutPointer = e.Pointer;
        _layoutPinned = true;
        BeginLayoutAdjust();
        StartLayoutPinWatch();
    }

    private void OnLayoutSliderReleased(object? sender, RoutedEventArgs e)
    {
        if (!_layoutPinned) return;
        ReleaseLayoutPin();
        BeginLayoutAdjust();
    }

    private void StartLayoutPinWatch()
    {
        if (!_layoutPinned) return;

        _layoutPinWatch ??= CreateLayoutPinWatch();
        if (!_layoutPinWatch.IsEnabled) _layoutPinWatch.Start();
    }

    private DispatcherTimer CreateLayoutPinWatch()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {
            if (IsLayoutPointerBusy()) return;

            ReleaseLayoutPin();
            BeginLayoutAdjust();
        };
        return timer;
    }

    private bool IsLayoutPointerBusy()
    {
        if (_layoutPointer?.Captured is not Visual captured) return false;

        foreach (var slider in _layoutSliders)
            if (ReferenceEquals(captured, slider) || slider.GetVisualDescendants().Contains(captured))
                return true;

        return false;
    }

    private void ReleaseLayoutPin()
    {
        _layoutPinned = false;
        _layoutPointer = null;
        _layoutPinWatch?.Stop();
    }

    private void StopLayoutAdjust()
    {
        ReleaseLayoutPin();
        _layoutAdjustTimer?.Stop();
        _settings.AdjustingLayout = false;
    }

    public string ClockFontSizeText => $"{_settings.ClockFontSize}px";

    public string CourseInfoFontSizeText => $"{_settings.CourseInfoFontSize}px";

    public string CountFontSizeText => $"{_settings.CountFontSize}px";
}
