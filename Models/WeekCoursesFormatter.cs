using System.Text;

namespace LargeScreenClockRevived.Models;

public static class WeekCoursesFormatter
{
    public const string EmptyText = "暂无剩余课程";
    public const string GroupSeparator = "  |  ";

    public static string Format(IReadOnlyList<WeekCourseDay> days)
    {
        var lines = new List<string>();
        foreach (var day in days)
        {
            var line = FormatDay(day);
            if (line.Length > 0) lines.Add(line);
        }

        return lines.Count == 0 ? EmptyText : string.Join(Environment.NewLine, lines);
    }

    public static string FormatDay(WeekCourseDay day)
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

            var subject = course.SubjectName?.Trim();
            if (!string.IsNullOrEmpty(subject)) currentGroup.Add(subject);
        }

        if (currentGroup.Count > 0) groups.Add(string.Join(' ', currentGroup));
        if (groups.Count == 0) return "";

        var builder = new StringBuilder();
        builder.Append(string.Join(GroupSeparator, groups));
        return builder.ToString();
    }
}
