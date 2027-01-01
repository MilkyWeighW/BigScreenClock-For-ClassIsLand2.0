namespace LargeScreenClockRevived.Settings;

public sealed partial class SettingsPageViewModel
{
    public double ClockFontSize
    {
        get => _settings.ClockFontSize;
        set
        {
            var next = (int)value;
            if (_settings.ClockFontSize == next) return;
            BeginLayoutAdjust();
            Commit(s => s.ClockFontSize = next);
            OnPropertyChanged();
            OnPropertyChanged(nameof(ClockFontSizeText));
        }
    }

    public double CountFontSize
    {
        get => _settings.CountFontSize;
        set
        {
            var next = (int)value;
            if (_settings.CountFontSize == next) return;
            BeginLayoutAdjust();
            Commit(s => s.CountFontSize = next);
            OnPropertyChanged();
            OnPropertyChanged(nameof(CountFontSizeText));
        }
    }

    private void BeginLayoutAdjust() => Preview.BeginLayoutAdjust();

    public void EndLayoutPointerAdjust()
    {
        Preview.EndLayoutPointerDrag();
        Preview.FlushPending();
    }

    public void BeginLayoutPointerAdjust() => Preview.BeginLayoutPointerDrag();

    public string ClockFontSizeText => $"{_settings.ClockFontSize}px";

    public string CountFontSizeText => $"{_settings.CountFontSize}px";
}
