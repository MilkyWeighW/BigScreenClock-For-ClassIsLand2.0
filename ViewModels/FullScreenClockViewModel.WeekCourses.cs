using System.Diagnostics;
using System.Globalization;
using System.Text;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel
{
    public const string WeekCoursesComponentId = "weekCourses";

    private static readonly CultureInfo ChineseCulture = CultureInfo.GetCultureInfo("zh-CN");

    private string _weekCoursesText = "";
    private DateTime _weekCoursesDate;
    private int _weekCoursesHiddenMask = -1;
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
        if (!force &&
            _weekCoursesDate == now.Date &&
            _weekCoursesHiddenMask == layout.CourseHiddenMask &&
            _weekCoursesRefreshCountdown > 0)
        {
            _weekCoursesRefreshCountdown--;
            return;
        }

        _weekCoursesDate = now.Date;
        _weekCoursesHiddenMask = layout.CourseHiddenMask;
        _weekCoursesRefreshCountdown = 15;
        _ = ReloadWeekCoursesAsync(now.Date, layout.CourseHiddenMask);
    }

    private async Task ReloadWeekCoursesAsync(DateTime today, int hiddenMask)
    {
        _weekCoursesCts?.Cancel();
        var cts = new CancellationTokenSource();
        _weekCoursesCts = cts;

        try
        {
            var days = await _scheduleProvider.ReadWeekAsync(today, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(_weekCoursesCts, cts)) return;
            WeekCoursesText = FormatWeekCourses(days, hiddenMask);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ViewModel] 读取剩余课程失败：{ex}");
            if (ReferenceEquals(_weekCoursesCts, cts)) WeekCoursesText = "暂无剩余课程";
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

    private static string FormatWeekCourses(IReadOnlyList<WeekCourseDay> days, int hiddenMask)
    {
        var builder = new StringBuilder();
        foreach (var day in days)
        {
            var lines = BuildWeekCourseDayLines(day, hiddenMask);
            if (lines.Count == 0) continue;

            if ((hiddenMask & 1) == 0)
                builder.AppendLine(day.Date.ToString("M月d日 dddd", ChineseCulture));
            foreach (var line in lines) builder.AppendLine(line);
        }

        return builder.Length == 0 ? "暂无剩余课程" : builder.ToString().TrimEnd();
    }

    private static List<string> BuildWeekCourseDayLines(WeekCourseDay day, int hiddenMask)
    {
        var lines = new List<string>(day.Courses.Count);
        foreach (var course in day.Courses)
        {
            var parts = new List<string>(3);
            if ((hiddenMask & 4) == 0) parts.Add($"第{course.Period}节");
            if ((hiddenMask & 2) == 0)
                parts.Add($"{FormatTime(course.Start)}-{FormatTime(course.End)}");
            if ((hiddenMask & 8) == 0) parts.Add(course.SubjectName);
            if (parts.Count > 0) lines.Add(string.Join("  ", parts));
        }

        return lines;
    }

    private static string FormatTime(TimeSpan value)
        => value.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
}
