namespace LargeScreenClockRevived.Models;

public class ReminderData
{

    public string? CountdownTitle { get; set; }

    public string? CountdownRemaining { get; set; }

    public string? TextContent { get; set; }

    public string? WeatherIcon { get; set; }

    public string? WeatherText { get; set; }

    public List<AlertInfo> Alerts { get; } = new();

    public bool HasCountdown => !string.IsNullOrWhiteSpace(CountdownTitle) || !string.IsNullOrWhiteSpace(CountdownRemaining);
    public bool HasText => !string.IsNullOrWhiteSpace(TextContent);
    public bool HasWeather => !string.IsNullOrWhiteSpace(WeatherText);
    public bool HasAlerts => Alerts.Count > 0;
}

public class AlertInfo
{

    public required string Title { get; init; }

    public string? Level { get; init; }

    public string? Type { get; init; }

    public string? Detail { get; init; }

    public string? IconName { get; init; }

    public double FontSize { get; init; } = DefaultFontSize;

    public const double DefaultFontSize = 16;
}
