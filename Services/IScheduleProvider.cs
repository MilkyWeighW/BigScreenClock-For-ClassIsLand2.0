using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public interface IScheduleProvider
{
    event EventHandler? TimeStateChanged;

    Task<ScheduleSnapshot?> ReadTodayAsync(DateTime date, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WeekCourseDay>> ReadWeekAsync(DateTime today, CancellationToken cancellationToken = default);

    ClassroomState GetCurrentState(DateTime now, LessonTimeline timeline, CancellationToken cancellationToken = default);
}
