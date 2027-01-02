using System.Collections.ObjectModel;
using System.Diagnostics;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel
{
    public const string WeekCoursesComponentId = "weekCourses";

    private string _weekCoursesText = "";
    private DateTime _weekCoursesDate;
    private int _weekCoursesDays = -1;
    private int _weekCoursesRefreshCountdown;
    private CancellationTokenSource? _weekCoursesCts;
    private readonly ObservableCollection<WeekCourseLine> _weekCoursesLines = new();

    public ObservableCollection<WeekCourseLine> WeekCoursesLines => _weekCoursesLines;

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
            _weekCoursesDays == days &&
            _weekCoursesRefreshCountdown > 0)
        {
            _weekCoursesRefreshCountdown--;
            return;
        }

        _weekCoursesDate = now.Date;
        _weekCoursesDays = days;
        _weekCoursesRefreshCountdown = 15;
        _ = ReloadWeekCoursesAsync(now.Date, days);
    }

    private async Task ReloadWeekCoursesAsync(DateTime today, int days)
    {
        _weekCoursesCts?.Cancel();
        var cts = new CancellationTokenSource();
        _weekCoursesCts = cts;

        try
        {
            var weekDays = await _scheduleProvider.ReadWeekAsync(today, days, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(_weekCoursesCts, cts)) return;
            ApplyWeekCourses(weekDays);
        }
        catch (OperationCanceledException)
        {
            // 周课表读取随会话取消，属正常退出路径。
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ViewModel] 读取剩余课程失败：{ex}");
            if (ReferenceEquals(_weekCoursesCts, cts)) ApplyWeekCourses(Array.Empty<WeekCourseDay>());
        }
        finally
        {
            if (ReferenceEquals(_weekCoursesCts, cts)) _weekCoursesCts = null;
            cts.Dispose();
        }
    }

    private void ApplyWeekCourses(IReadOnlyList<WeekCourseDay> weekDays)
    {
        var lines = WeekCoursesFormatter.BuildLines(weekDays);
        WeekCoursesText = WeekCoursesFormatter.Format(weekDays);
        _weekCoursesLines.Clear();
        foreach (var line in lines) _weekCoursesLines.Add(line);
    }

    private void CancelWeekCoursesRequest()
    {
        _weekCoursesCts?.Cancel();
        _weekCoursesCts = null;
    }

}
