using System.Globalization;
using System.Text;

namespace LargeScreenClockRevived.Models;

public static class WeekCoursesFormatter
{
    public const string EmptyText = "暂无剩余课程";
    public const string GroupSeparator = "  |  ";

    private static readonly CultureInfo ChineseCulture = CultureInfo.GetCultureInfo("zh-CN");

    public static string Format(IReadOnlyList<WeekCourseDay> days, int hiddenMask)
    {
        var lines = new List<string>();
        foreach (var day in days)
        {
            var line = FormatDay(day, hiddenMask);
            if (line.Length > 0) lines.Add(line);
        }

        return lines.Count == 0 ? EmptyText : string.Join(Environment.NewLine, lines);
    }

    public static string FormatDay(WeekCourseDay day, int hiddenMask)
    {
        var groups = new List<string>();
        var currentGroup = new List<string>();
        foreach (var course in day.Courses)
        {
            if (course.BreakBefore && currentGroup.Count > 0)
            {
                groups.Add(string.Join(' ', currentGroup));
                currentGroup.Clear();
            }

            var label = FormatCourse(course, hiddenMask);
            if (label.Length > 0) currentGroup.Add(label);
        }

        if (currentGroup.Count > 0) groups.Add(string.Join(' ', currentGroup));
        if (groups.Count == 0) return "";

        var builder = new StringBuilder();
        if ((hiddenMask & 1) == 0)
            builder.Append(day.Date.ToString("M月d日 dddd", ChineseCulture)).Append("  ");
        builder.Append(string.Join(GroupSeparator, groups));
        return builder.ToString();
    }

    private static string FormatCourse(WeekCourseEntry course, int hiddenMask)
    {
        var parts = new List<string>(3);
        if ((hiddenMask & 4) == 0) parts.Add($"第{course.Period}节");
        if ((hiddenMask & 2) == 0)
            parts.Add($"{FormatTime(course.Start)}-{FormatTime(course.End)}");
        if ((hiddenMask & 8) == 0) parts.Add(course.SubjectName);
        return string.Join(' ', parts);
    }

    private static string FormatTime(TimeSpan value)
        => value.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
}
