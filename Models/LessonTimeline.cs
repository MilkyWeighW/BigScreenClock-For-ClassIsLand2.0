namespace LargeScreenClockRevived.Models;

public sealed class LessonTimeline
{
    public static LessonTimeline Empty { get; } = new(Array.Empty<TimeSlot>(), 0);

    public LessonTimeline(IReadOnlyList<TimeSlot> slots, int offsetSeconds = 0)
    {
        Slots = slots.ToArray();
        OffsetSeconds = offsetSeconds;
    }

    public IReadOnlyList<TimeSlot> Slots { get; }

    public int OffsetSeconds { get; }

    public bool IsEmpty => Slots.Count == 0;

    public (TimeSlot? Current, TimeSlot? NextClass) FindCurrentAndNext(TimeSpan timeOfDay)
    {
        TimeSlot? current = null;
        TimeSlot? nextClass = null;

        for (var i = 0; i < Slots.Count; i++)
        {
            var slot = Slots[i];
            if (timeOfDay < slot.Start || timeOfDay >= slot.End) continue;

            current = slot;
            for (var j = i + 1; j < Slots.Count; j++)
            {
                var candidate = Slots[j];
                if (!candidate.IsClass || string.IsNullOrEmpty(candidate.SubjectName)) continue;
                nextClass = candidate;
                break;
            }
            break;
        }

        return (current, nextClass);
    }

    public ClassroomState ResolveClassroomState(DateTime now)
    {
        var current = FindCurrentSlot(now.TimeOfDay);
        if (current is null) return ClassroomState.Idle;

        if (!current.IsClass) return new ClassroomState(false, true, null, null, null);
        if (string.IsNullOrWhiteSpace(current.SubjectName)) return ClassroomState.Idle;

        return new ClassroomState(
            true,
            false,
            current.SubjectName,
            current.SubjectId,
            now.Date + current.Start);
    }

    public TimeSlot? FindCurrentClass(DateTime now)
    {
        var time = now.TimeOfDay;
        foreach (var slot in Slots)
        {
            if (slot.IsClass
                && !string.IsNullOrEmpty(slot.SubjectName)
                && time >= slot.Start
                && time < slot.End)
                return slot;
        }

        return null;
    }

    public DateTime? FindCurrentClassStart(DateTime now)
        => FindCurrentClass(now) is { } slot ? now.Date + slot.Start : null;

    public string? FindCurrentClassSubjectId(DateTime now)
        => FindCurrentClass(now)?.SubjectId;

    public DateTime? LookupActualClassStart(DateTime now, string? subjectName, string? subjectId = null)
    {
        if (IsEmpty) return null;
        if (string.IsNullOrEmpty(subjectName) && string.IsNullOrWhiteSpace(subjectId)) return null;

        var time = now.TimeOfDay;
        foreach (var slot in Slots)
        {
            if (!slot.IsClass) continue;
            if (time < slot.Start || time >= slot.End) continue;

            var matches = !string.IsNullOrWhiteSpace(subjectId) && !string.IsNullOrWhiteSpace(slot.SubjectId)
                ? slot.SubjectId == subjectId
                : slot.SubjectName == subjectName;
            if (matches) return now.Date + slot.Start;
        }

        return null;
    }

    public string CurrentCourseName(DateTime now)
        => FindCurrentClass(now)?.SubjectName ?? string.Empty;

    public string NextCourseName(DateTime now)
    {
        var time = now.TimeOfDay;
        foreach (var slot in Slots)
        {
            if (!slot.IsClass || string.IsNullOrWhiteSpace(slot.SubjectName)) continue;
            if (time < slot.Start) return slot.SubjectName;
        }

        return string.Empty;
    }

    public TimeSlot? FindCurrentSlot(TimeSpan timeOfDay)
    {
        foreach (var slot in Slots)
        {
            if (timeOfDay >= slot.Start && timeOfDay < slot.End)
                return slot;
        }

        return null;
    }
}
