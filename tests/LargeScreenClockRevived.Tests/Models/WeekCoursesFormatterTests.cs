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
        var text = WeekCoursesFormatter.Format(new[] { ExampleDay() });

        Assert.Equal("9月1日 语  |  数 数 化 化  |  物 物 英 英", text);
        Assert.DoesNotContain(Environment.NewLine, text);
        Assert.DoesNotContain("星期", text);
        Assert.DoesNotContain(":", text);
    }

    [Fact]
    public void FormatPutsEachDayOnItsOwnLineWithItsDateAndWithoutWrappingWithinDay()
    {
        var day2 = new WeekCourseDay(Tuesday.AddDays(1), new[]
        {
            new WeekCourseEntry(1, TimeSpan.FromHours(8), TimeSpan.FromHours(8.75), "物"),
            new WeekCourseEntry(2, TimeSpan.FromHours(9), TimeSpan.FromHours(9.75), "英", BreakBefore: true),
        });

        var lines = WeekCoursesFormatter.BuildLines(new[] { ExampleDay(), day2 });

        Assert.Equal(2, lines.Count);
        Assert.Equal("9月1日", lines[0].DateLabel);
        Assert.Equal("语  |  数 数 化 化  |  物 物 英 英", lines[0].CoursesText);
        Assert.Equal("9月2日", lines[1].DateLabel);
        Assert.Equal("物  |  英", lines[1].CoursesText);
        Assert.DoesNotContain(Environment.NewLine, lines[0].CoursesText);
    }

    [Fact]
    public void SubjectNamesAreAbbreviatedToTheirFirstCharacter()
    {
        var day = new WeekCourseDay(Tuesday, new[]
        {
            new WeekCourseEntry(1, TimeSpan.FromHours(8), TimeSpan.FromHours(8.75), "物理"),
            new WeekCourseEntry(2, TimeSpan.FromHours(9), TimeSpan.FromHours(9.75), "英语", BreakBefore: true),
            new WeekCourseEntry(3, TimeSpan.FromHours(10), TimeSpan.FromHours(10.75), " 化学 "),
        });

        var summary = WeekCoursesFormatter.FormatDay(day);

        Assert.Equal("物  |  英 化", summary);
        Assert.Equal("物", WeekCoursesFormatter.AbbreviateSubject("物理"));
        Assert.Equal("语", WeekCoursesFormatter.AbbreviateSubject("语文"));
        Assert.Equal("", WeekCoursesFormatter.AbbreviateSubject("   "));
    }

    [Fact]
    public void EmptyDaysReturnsEmptyMessageLineWithoutDate()
    {
        var lines = WeekCoursesFormatter.BuildLines(Array.Empty<WeekCourseDay>());

        var line = Assert.Single(lines);
        Assert.False(line.HasDate);
        Assert.Equal(WeekCoursesFormatter.EmptyText, line.CoursesText);
        Assert.Equal(WeekCoursesFormatter.EmptyText, WeekCoursesFormatter.Format(Array.Empty<WeekCourseDay>()));
    }
}
