using System.Diagnostics;
using Avalonia.Threading;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel
{
    public string CourseInfoText
    {
        get => _courseInfoText;
        set => SetProperty(ref _courseInfoText, value);
    }

    private async Task LoadTodayScheduleAsync()
    {
        var date = _clockProvider.GetNow().Date;
        await RequestScheduleReloadAsync(date, clearBeforeLoad: true);
    }

    private void ReloadTodayScheduleAsync()
    {
        var date = _clockProvider.GetNow().Date;
        _ = RequestScheduleReloadAsync(date, clearBeforeLoad: false);
    }

    private async Task RequestScheduleReloadAsync(DateTime date, bool clearBeforeLoad)
    {
        if (!clearBeforeLoad && _scheduleReadCts is not null && _scheduleDate == date)
            return;

        _scheduleReadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scheduleReadCts = cts;
        _scheduleDate = date;
        if (clearBeforeLoad) _timeline = LessonTimeline.Empty;

        try
        {
            var snapshot = await _scheduleProvider.ReadTodayAsync(date, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(_scheduleReadCts, cts)) return;
            if (snapshot is null) return;

            var offsetSeconds = snapshot.OffsetSeconds ?? _timeline.OffsetSeconds;
            _timeline = new LessonTimeline(snapshot.Slots, offsetSeconds);

            var now = _clockProvider.GetNow();
            ApplyClassroomStateFromProvider(fromClassEvent: false);
            UpdateCourseInfo(now);
            RefreshWeekCourses(now, force: true);
            UpdateNoisyDisplay();
            UpdateRecording();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ViewModel] 异步重载课表: {ex}");
        }
        finally
        {
            if (ReferenceEquals(_scheduleReadCts, cts)) _scheduleReadCts = null;
            cts.Dispose();
        }
    }

    private void UpdateCourseInfo(DateTime now)
    {
        var (current, nextClass) = _timeline.FindCurrentAndNext(now.TimeOfDay);

        if (current is { IsClass: true } && !string.IsNullOrEmpty(current.SubjectName))
        {
            CourseInfoText = $"当前课程为 {current.SubjectName}   {current.Start:hh\\:mm} — {current.End:hh\\:mm}{FormatBellTime(current)}";
        }
        else if (_isInBreak && nextClass is not null)
        {
            CourseInfoText = $"下节课程为 {nextClass.SubjectName}   {nextClass.Start:hh\\:mm} — {nextClass.End:hh\\:mm}{FormatBellTime(nextClass)}";
        }
        else
        {
            CourseInfoText = "";
        }
    }

    private string FormatBellTime(TimeSlot slot)
    {
        var offsetSeconds = _timeline.OffsetSeconds;
        if (!_settings.ShowBellTime || offsetSeconds == 0) return "";

        var offset = TimeSpan.FromSeconds(offsetSeconds);
        var bellStart = slot.Start - offset;
        var bellEnd = slot.End - offset;
        var format = offsetSeconds % 60 == 0 ? @"hh\:mm" : @"hh\:mm\:ss";
        return $"（实际打铃 {bellStart.ToString(format)} — {bellEnd.ToString(format)}）";
    }

    private void SubscribeToClassEvents()
    {
        _scheduleProvider.TimeStateChanged -= OnTimeStateChanged;
        _scheduleProvider.TimeStateChanged += OnTimeStateChanged;

        Dispatcher.UIThread.Post(() => OnTimeStateChanged(null, EventArgs.Empty));
    }

    private void UnsubscribeToClassEvents()
    {
        _scheduleProvider.TimeStateChanged -= OnTimeStateChanged;
    }

    private void OnTimeStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            ApplyClassroomStateFromProvider(fromClassEvent: true);
            RefreshWeekCourses(_clockProvider.GetNow(), force: true);
        });
    }

    private void ApplyClassroomStateFromProvider(bool fromClassEvent)
    {
        var now = NowVirtual;
        var state = _scheduleProvider.GetCurrentState(now, _timeline);

        if (state.IsOnClass)
        {
            _currentClassName = state.SubjectName ?? "";
            _counter.SetBreak(false);
            if (fromClassEvent) _counter.StartNewClass();
            _classStartTime = state.ClassStart
                              ?? _timeline.FindCurrentClassStart(now)
                              ?? _classStartTime;
            _isInBreak = false;
            CurrentCourseName = state.SubjectName ?? "";
            UpdateNoisyDisplay();
            UpdateRecording();
        }
        else if (state.IsBreaking)
        {
            _counter.SetBreak(true);
            _isInBreak = true;
            CurrentCourseName = "";
            UpdateNoisyDisplay();
            UpdateRecording();
        }
    }

    private DateTime? LookupCurrentClassStart()
    {
        var now = NowVirtual;
        return _scheduleProvider.GetCurrentState(now, _timeline).ClassStart
               ?? _timeline.FindCurrentClassStart(now);
    }
}
