using System.Globalization;
using System.Text;

namespace LargeScreenClockRevived.Models;

public sealed record WeekCourseLine(string DateLabel, string CoursesText)
{
    public bool HasDate => !string.IsNullOrEmpty(DateLabel);
}

public static class WeekCoursesFormatter
{
    public const string EmptyText = "暂无剩余课程";
    public const string GroupSeparator = "  |  ";

    public static IReadOnlyList<WeekCourseLine> BuildLines(IReadOnlyList<WeekCourseDay> days)
    {
        var lines = new List<WeekCourseLine>();
        foreach (var day in days)
        {
            var courses = FormatDay(day);
            if (courses.Length == 0) continue;
            lines.Add(new WeekCourseLine(FormatDate(day.Date), courses));
        }

        if (lines.Count == 0)
            lines.Add(new WeekCourseLine("", EmptyText));
        return lines;
    }

    public static string Format(IReadOnlyList<WeekCourseDay> days)
    {
        var lines = BuildLines(days);
        return string.Join(Environment.NewLine, lines.Select(line =>
            line.HasDate ? line.DateLabel + " " + line.CoursesText : line.CoursesText));
    }

    public static string FormatDate(DateTime date) => $"{date.Month}月{date.Day}日";

    public static string AbbreviateSubject(string? subjectName)
    {
        var trimmed = subjectName?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return "";

        var enumerator = StringInfo.GetTextElementEnumerator(trimmed);
        return enumerator.MoveNext() ? enumerator.GetTextElement() : trimmed;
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

            var subject = AbbreviateSubject(course.SubjectName);
            if (subject.Length > 0) currentGroup.Add(subject);
        }

        if (currentGroup.Count > 0) groups.Add(string.Join(' ', currentGroup));
        if (groups.Count == 0) return "";

        var builder = new StringBuilder();
        builder.Append(string.Join(GroupSeparator, groups));
        return builder.ToString();
    }
}
