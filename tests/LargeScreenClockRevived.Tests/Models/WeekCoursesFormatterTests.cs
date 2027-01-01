using LargeScreenClockRevived.Models;
using Xunit;

namespace LargeScreenClockRevived.Tests.Models;

public sealed class WeekCoursesFormatterTests
{
    private static readonly DateTime Tuesday = new(2026, 9, 1);

    private static WeekCourseDay ExampleDay()
    {
        var day = new WeekCourseDay(Tuesday, new[]
        {
            new WeekCourseEntry(1, TimeSpan.FromHours(8), TimeSpan.FromHours(8.75), "语"),
            new WeekCourseEntry(2, TimeSpan.FromHours(9), TimeSpan.FromHours(9.75), "数", BreakBefore: true),
            new WeekCourseEntry(3, TimeSpan.FromHours(10), TimeSpan.FromHours(10.75), "数"),
            new WeekCourseEntry(4, TimeSpan.FromHours(11), TimeSpan.FromHours(11.75), "化"),
            new WeekCourseEntry(5, TimeSpan.FromHours(14), TimeSpan.FromHours(14.75), "化"),
            new WeekCourseEntry(6, TimeSpan.FromHours(15), TimeSpan.FromHours(15.75), "物", BreakBefore: true),
            new WeekCourseEntry(7, TimeSpan.FromHours(16), TimeSpan.FromHours(16.75), "物"),
            new WeekCourseEntry(8, TimeSpan.FromHours(17), TimeSpan.FromHours(17.75), "英"),
            new WeekCourseEntry(9, TimeSpan.FromHours(18), TimeSpan.FromHours(18.75), "英"),
        });
        return day;
    }

    [Fact]
    public void FormatMatchesClassIslandStyleSubjectLine()
    {
        var text = WeekCoursesFormatter.Format(new[] { ExampleDay() }, hiddenMask: 1 | 2 | 4);

        Assert.Equal("语  |  数 数 化 化  |  物 物 英 英", text);
        Assert.DoesNotContain("\n", text);
        Assert.DoesNotContain("\r", text);
    }

    [Fact]
    public void FormatPutsEachDayOnItsOwnLineWithoutWrappingWithinDay()
    {
        var day2 = new WeekCourseDay(Tuesday.AddDays(1), new[]
        {
            new WeekCourseEntry(1, TimeSpan.FromHours(8), TimeSpan.FromHours(8.75), "物"),
            new WeekCourseEntry(2, TimeSpan.FromHours(9), TimeSpan.FromHours(9.75), "英", BreakBefore: true),
        });

        var text = WeekCoursesFormatter.Format(new[] { ExampleDay(), day2 }, hiddenMask: 1 | 2 | 4);
        var lines = text.Split(Environment.NewLine);

        Assert.Equal(2, lines.Length);
        Assert.Equal("语  |  数 数 化 化  |  物 物 英 英", lines[0]);
        Assert.Equal("物  |  英", lines[1]);
    }

    [Fact]
    public void FormatKeepsDateOnTheSameDayLineWhenEnabled()
    {
        var text = WeekCoursesFormatter.Format(new[] { ExampleDay() }, hiddenMask: 2 | 4);

        Assert.StartsWith("9月1日 星期二  ", text);
        Assert.Contains("语  |  数 数 化 化  |  物 物 英 英", text);
        Assert.DoesNotContain("\n", text);
    }

    [Fact]
    public void FormatIncludesSelectedFieldsAndFallsBackWhenEverythingIsHidden()
    {
        var text = WeekCoursesFormatter.Format(new[] { ExampleDay() }, hiddenMask: 1);
        Assert.Contains("第1节 08:00-08:45 语", text);

        Assert.Equal(WeekCoursesFormatter.EmptyText, WeekCoursesFormatter.Format(new[] { ExampleDay() }, hiddenMask: 15));
    }

    [Fact]
    public void EmptyDaysReturnsEmptyMessage()
    {
        Assert.Equal(WeekCoursesFormatter.EmptyText,
            WeekCoursesFormatter.Format(Array.Empty<WeekCourseDay>(), hiddenMask: 0));
    }
}
