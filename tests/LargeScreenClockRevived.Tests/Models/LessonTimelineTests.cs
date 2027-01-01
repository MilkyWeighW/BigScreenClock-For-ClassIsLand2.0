using LargeScreenClockRevived.Models;
using Xunit;

namespace LargeScreenClockRevived.Tests.Models;

public sealed class LessonTimelineTests
{
    private static readonly DateTime Day = new(2026, 3, 2, 0, 0, 0, DateTimeKind.Local);

    private static LessonTimeline CreateTimeline(int offsetSeconds = 0) => new(
        new[]
        {
            new TimeSlot(TimeSpan.FromHours(8), TimeSpan.FromHours(8.75), true, "数学", "math"),
            new TimeSlot(TimeSpan.FromHours(8.75), TimeSpan.FromHours(9), false),
            new TimeSlot(TimeSpan.FromHours(9), TimeSpan.FromHours(9.75), true, "语文", "chinese"),
        },
        offsetSeconds);

    [Fact]
    public void FindCurrentAndNextUsesInclusiveStartExclusiveEnd()
    {
        var timeline = CreateTimeline();

        var atStart = timeline.FindCurrentAndNext(TimeSpan.FromHours(8));
        Assert.NotNull(atStart.Current);
        Assert.Equal("数学", atStart.Current!.SubjectName);
        Assert.Equal("语文", atStart.NextClass!.SubjectName);

        var atEnd = timeline.FindCurrentAndNext(TimeSpan.FromHours(8.75));
        Assert.False(atEnd.Current!.IsClass);
        Assert.Equal("语文", atEnd.NextClass!.SubjectName);

        var outside = timeline.FindCurrentAndNext(TimeSpan.FromHours(10));
        Assert.Null(outside.Current);
        Assert.Null(outside.NextClass);
    }

    [Fact]
    public void FindCurrentClassSkipsBreakAndRequiresSubjectName()
    {
        var timeline = CreateTimeline();

        Assert.Null(timeline.FindCurrentClass(Day.AddHours(8.8)));
        Assert.Equal("语文", timeline.FindCurrentClass(Day.AddHours(9.2))?.SubjectName);
    }

    [Fact]
    public void ResolveClassroomStateDistinguishesClassBreakAndIdle()
    {
        var timeline = CreateTimeline();

        var onClass = timeline.ResolveClassroomState(Day.AddHours(8.25));
        Assert.True(onClass.IsOnClass);
        Assert.False(onClass.IsBreaking);
        Assert.Equal("数学", onClass.SubjectName);
        Assert.Equal("math", onClass.SubjectId);
        Assert.Equal(Day.AddHours(8), onClass.ClassStart);

        var breaking = timeline.ResolveClassroomState(Day.AddHours(8.8));
        Assert.False(breaking.IsOnClass);
        Assert.True(breaking.IsBreaking);

        var idle = timeline.ResolveClassroomState(Day.AddHours(10));
        Assert.False(idle.IsOnClass);
        Assert.False(idle.IsBreaking);
    }

    [Fact]
    public void LookupActualClassStartMatchesSubjectIdBeforeName()
    {
        var timeline = CreateTimeline();
        var now = Day.AddHours(8.2);

        Assert.Equal(Day.AddHours(8), timeline.LookupActualClassStart(now, "数学", "math"));
        Assert.Null(timeline.LookupActualClassStart(now, "数学", "other"));
        Assert.Equal(Day.AddHours(8), timeline.LookupActualClassStart(now, "数学"));
        Assert.Null(timeline.LookupActualClassStart(Day.AddHours(10), "数学"));
    }

    [Fact]
    public void CourseNamesUseTimelineAndSkipBreak()
    {
        var timeline = CreateTimeline();

        Assert.Equal("数学", timeline.CurrentCourseName(Day.AddHours(8.1)));
        Assert.Equal(string.Empty, timeline.CurrentCourseName(Day.AddHours(8.8)));
        Assert.Equal("语文", timeline.NextCourseName(Day.AddHours(8.8)));
        Assert.Equal(string.Empty, timeline.NextCourseName(Day.AddHours(9.5)));
    }

    [Fact]
    public void OffsetIsRetained()
    {
        Assert.Equal(1800, CreateTimeline(1800).OffsetSeconds);
        Assert.True(LessonTimeline.Empty.IsEmpty);
    }
}
