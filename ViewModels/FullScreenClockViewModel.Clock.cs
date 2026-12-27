

using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel
{

    private static readonly TimeSpan MillisecondTickInterval = TimeSpan.FromMilliseconds(33);

    private const int MillisecondDigits = 2;

    private DispatcherTimer? _millisecondTicker;

    private string _hourText = "00";
    private string _minuteText = "00";
    private string _secondText = "00";
    private string _millisecondText = "00";

    public string HourText
    {
        get => _hourText;
        set => SetProperty(ref _hourText, value);
    }

    public string MinuteText
    {
        get => _minuteText;
        set => SetProperty(ref _minuteText, value);
    }

    public string SecondText
    {
        get => _secondText;
        set => SetProperty(ref _secondText, value);
    }

    public string MillisecondText
    {
        get => _millisecondText;
        set => SetProperty(ref _millisecondText, value);
    }

    private void UpdateClockParts(string clockText)
    {
        var parts = clockText.Split(':');
        if (parts.Length >= 2)
        {
            HourText = parts[0];
            MinuteText = parts[1];
        }
        if (parts.Length >= 3) SecondText = parts[2];

        EnsureMillisecondTicker();
    }

    private void HookClockTicker()
    {
        PropertyChanged -= OnSelfPropertyChangedForClockTicker;
        PropertyChanged += OnSelfPropertyChangedForClockTicker;

        _settings.PropertyChanged -= OnSettingsPropertyChangedForClockTicker;
        _settings.PropertyChanged += OnSettingsPropertyChangedForClockTicker;

        EnsureMillisecondTicker();
    }

    private void OnSelfPropertyChangedForClockTicker(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsWindowVisible)) EnsureMillisecondTicker();
    }

    private void OnSettingsPropertyChangedForClockTicker(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {

        if (e.PropertyName is nameof(PluginSettings.ComponentLayouts)) EnsureMillisecondTicker();
    }

    private bool NeedsMillisecondTicker
            => IsWindowVisible
               && _window is { IsVisible: true, WindowState: not WindowState.Minimized }
               && IsMillisecondComponentEnabled;

    private bool IsMillisecondComponentEnabled
            => _settings.ComponentLayouts.TryGetValue("clockMs", out var layout)
               && layout is not null
               && layout.Enabled;

    private void EnsureMillisecondTicker()
    {
        if (NeedsMillisecondTicker) StartMillisecondTicker();
        else StopMillisecondTicker();
    }

    public void StartMillisecondTicker()
    {
        if (!NeedsMillisecondTicker) return;

        if (_millisecondTicker is null)
        {
            _millisecondTicker = new DispatcherTimer { Interval = MillisecondTickInterval };
            _millisecondTicker.Tick += OnMillisecondTick;
        }

        if (!_millisecondTicker.IsEnabled) _millisecondTicker.Start();
        UpdateMillisecondText();
    }

    public void StopMillisecondTicker()
    {
        if (_millisecondTicker is { IsEnabled: true }) _millisecondTicker.Stop();
    }

    private void OnMillisecondTick(object? sender, EventArgs e)
    {

        if (!NeedsMillisecondTicker)
        {
            StopMillisecondTicker();
            return;
        }

        UpdateMillisecondText();
    }

    private void UpdateMillisecondText()
    {

        var millisecond = NowVirtual.Millisecond;
        MillisecondText = (millisecond / 10).ToString(
            new string('0', MillisecondDigits), CultureInfo.InvariantCulture);
    }
}
