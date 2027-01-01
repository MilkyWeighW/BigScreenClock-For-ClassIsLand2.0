using System.Diagnostics;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel
{
    public const string WeekCoursesComponentId = "weekCourses";

    private string _weekCoursesText = "";
    private DateTime _weekCoursesDate;
    private int _weekCoursesHiddenMask = -1;
    private int _weekCoursesDays = -1;
    private int _weekCoursesRefreshCountdown;
    private CancellationTokenSource? _weekCoursesCts;

    public string WeekCoursesText
    {
        get => _weekCoursesText;
        private set => SetProperty(ref _weekCoursesText, value);
    }

    private void RefreshWeekCourses(DateTime now, bool force = false)
    {
        var layout = _settings.GetComponentLayout(WeekCoursesComponentId);
        var days = Math.Clamp(layout.CourseDays, ComponentLayout.MinCourseDays, ComponentLayout.MaxCourseDays);
        if (!force &&
            _weekCoursesDate == now.Date &&
            _weekCoursesHiddenMask == layout.CourseHiddenMask &&
            _weekCoursesDays == days &&
            _weekCoursesRefreshCountdown > 0)
        {
            _weekCoursesRefreshCountdown--;
            return;
        }

        _weekCoursesDate = now.Date;
        _weekCoursesHiddenMask = layout.CourseHiddenMask;
        _weekCoursesDays = days;
        _weekCoursesRefreshCountdown = 15;
        _ = ReloadWeekCoursesAsync(now.Date, layout.CourseHiddenMask, days);
    }

    private async Task ReloadWeekCoursesAsync(DateTime today, int hiddenMask, int days)
    {
        _weekCoursesCts?.Cancel();
        var cts = new CancellationTokenSource();
        _weekCoursesCts = cts;

        try
        {
            var weekDays = await _scheduleProvider.ReadWeekAsync(today, days, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(_weekCoursesCts, cts)) return;
            WeekCoursesText = WeekCoursesFormatter.Format(weekDays, hiddenMask);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ViewModel] 读取剩余课程失败：{ex}");
            if (ReferenceEquals(_weekCoursesCts, cts)) WeekCoursesText = WeekCoursesFormatter.EmptyText;
        }
        finally
        {
            if (ReferenceEquals(_weekCoursesCts, cts)) _weekCoursesCts = null;
            cts.Dispose();
        }
    }

    private void CancelWeekCoursesRequest()
    {
        _weekCoursesCts?.Cancel();
        _weekCoursesCts = null;
    }

}
