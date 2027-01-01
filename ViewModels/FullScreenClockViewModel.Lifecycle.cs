using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel
{
    private DateTime _lastDateTextDay;

    public event EventHandler? MinimizeRequested;

    public event EventHandler? ExitRequested;

    public async Task PrepareForShowAsync()
    {
        _clockProvider.Invalidate();
        CiThemeReader.Invalidate();
        _environmentService.EnsureSubscribed();

        ShowDecibelMeter = _settings.ShowDecibelMeter;
        ClockFontSize = _settings.ClockFontSize;
        CountFontSize = _settings.CountFontSize;

        ApplyThemePalette();
        await RefreshClockFontAsync();
        RefreshAppearanceBindings();
        await RefreshRemindersNowAsync();
        UpdateEarthquakeAlert();
    }

    public void BeginNewDisplaySession()
    {
        _counter.StartNewClass();
        _counter.SetBreak(false);
        _currentClassName = "";
        _isInBreak = false;
        _noiseSig = "";
        CourseInfoText = "";
    }

    public async Task LoadTodayScheduleAsync()
    {
        var date = _clockProvider.GetNow().Date;
        await RequestScheduleReloadAsync(date, clearBeforeLoad: true);
    }

    public void CompleteShowPreparation()
    {
        _classStartTime = LookupCurrentClassStart() ?? _classStartTime;
    }

    public void RefreshClassStartAfterResume()
    {
        _classStartTime = LookupCurrentClassStart() ?? _classStartTime;
    }

    public void CancelPendingWork()
    {
        _clockFontCts?.Cancel();
        CancelOutstandingReads();
        CancelWeekCoursesRequest();
    }

    public void RefreshThemePalette() => ApplyThemePalette();

    public void SetDisplayVisible(bool visible)
    {
        if (_isWindowVisible == visible) return;
        _isWindowVisible = visible;
        OnPropertyChanged(nameof(IsWindowVisible));
    }

    public void Minimize()
        => MinimizeRequested?.Invoke(this, EventArgs.Empty);

    public void ExitFullScreen()
        => ExitRequested?.Invoke(this, EventArgs.Empty);

    private void ReloadTodayScheduleAsync()
    {
        var date = _clockProvider.GetNow().Date;
        _ = RequestScheduleReloadAsync(date, clearBeforeLoad: false);
    }

    private string BuildDateText(DateTime now)
    {
        var solar = now.ToString("yyyy年M月d日 dddd");
        return _settings.DateStyle switch
        {
            1 => LunarDateText.ShortText(now) is { } lunar ? solar + " · " + lunar : solar,
            2 => LunarDateText.ClassicalText(now, _settings.ClassicalDateTemplate) ?? solar,
            _ => solar,
        };
    }

    public void RefreshAll()
    {
        var now = _clockProvider.GetNow();
        if (_scheduleDate != now.Date) ReloadTodayScheduleAsync();

        CurrentTime = now.ToString("HH:mm:ss");

        if (now.Date != _lastDateTextDay || string.IsNullOrEmpty(CurrentDate))
        {
            _lastDateTextDay = now.Date;
            CurrentDate = BuildDateText(now);
        }

        UpdateDateSubtitle();

        ApplyClassroomStateFromProvider(fromClassEvent: false);
        UpdateCourseInfo(now);
        RefreshCustomText(now);
        RefreshWeekCourses(now);

        UpdateNoisyDisplay();

        UpdateAlertItems();

        UpdateEarthquakeAlert();

        _reminderTick++;
        if (_reminderTick % 3 == 0) RefreshComponents();
        if ((now - _lastWeatherRead).TotalSeconds >= 60)
        {
            _lastWeatherRead = now;
            RequestWeatherRefresh();
        }
    }
}
