using System.Globalization;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel
{
    private const int MillisecondDigits = 2;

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

    public bool IsMillisecondComponentEnabled
        => _settings.ComponentLayouts.TryGetValue("clockMs", out var layout)
           && layout is not null
           && layout.Enabled;

    private void UpdateClockParts(string clockText)
    {
        var parts = clockText.Split(':');
        if (parts.Length >= 2)
        {
            HourText = parts[0];
            MinuteText = parts[1];
        }

        if (parts.Length >= 3) SecondText = parts[2];
    }

    public void UpdateMillisecondText()
    {
        var millisecond = NowVirtual.Millisecond;
        MillisecondText = (millisecond / 10).ToString(
            new string('0', MillisecondDigits), CultureInfo.InvariantCulture);
    }
}
