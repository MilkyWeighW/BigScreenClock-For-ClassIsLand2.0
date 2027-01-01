namespace LargeScreenClockRevived.Models;

public sealed record TimeSlot(
    TimeSpan Start,
    TimeSpan End,
    bool IsClass,
    string? SubjectName = null,
    string? SubjectId = null);
