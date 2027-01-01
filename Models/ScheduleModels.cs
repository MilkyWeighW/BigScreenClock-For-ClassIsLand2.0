namespace LargeScreenClockRevived.Models;

public sealed record ScheduleSnapshot(IReadOnlyList<TimeSlot> Slots, int? OffsetSeconds = null);

public sealed record WeekCourseEntry(
    int Period,
    TimeSpan Start,
    TimeSpan End,
    string SubjectName,
    bool BreakBefore = false);

public sealed record WeekCourseDay(DateTime Date, IReadOnlyList<WeekCourseEntry> Courses);

public sealed record ClassroomState(
    bool IsOnClass,
    bool IsBreaking,
    string? SubjectName,
    string? SubjectId,
    DateTime? ClassStart)
{
    public static ClassroomState Idle { get; } = new(false, false, null, null, null);
}
