using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared.Enums;

namespace LargeScreenClockRevived.Models;

public static class CiCourseIdentity
{

    public static string? TryGetCurrentClassSubjectId(ILessonsService? lessons)
    {
        try
        {
            if (lessons is null) return null;
            if (lessons.CurrentState != TimeState.OnClass) return null;
            if (lessons.CurrentClassPlan is not { } plan) return null;

            var current = lessons.CurrentTimeLayoutItem;
            if (current is null) return null;

            foreach (var info in plan.Classes)
            {
                if (info.SubjectId == Guid.Empty) continue;

                var item = info.CurrentTimeLayoutItem;
                if (item is null) continue;

                var same = ReferenceEquals(item, current)
                                           || (item.StartTime == current.StartTime && item.EndTime == current.EndTime);
                if (same) return info.SubjectId.ToString();
            }
        }
        catch
        {

        }

        return null;
    }
}
