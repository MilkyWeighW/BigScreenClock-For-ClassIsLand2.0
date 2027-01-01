namespace LargeScreenClockRevived.Models;

public sealed record WeatherSnapshot(
    string? WeatherCode,
    string? Temperature,
    IReadOnlyList<AlertInfo> Alerts,
    int? RainHours,
    string? RainReminder);
