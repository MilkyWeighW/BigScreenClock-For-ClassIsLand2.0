namespace LargeScreenClockRevived.Models;

public static class CameraAlertBuilder
{

    public const string AlertTitle = "摄像头使用中";

    public const string AlertLevel = "橙色";

    public const string AlertIcon = "Webcam";

    public static List<AlertInfo> Build(IEnumerable<string> monitoredDevices, IReadOnlyList<CameraActivity> occupancy,
                                            double titleFontSize = AlertInfo.DefaultFontSize)
    {
        var result = new List<AlertInfo>();
        var wanted = monitoredDevices
            .Select(MonitoredCamera.Parse)
            .Where(m => m.Name.Length > 0 || m.SymbolicLink.Length > 0)
            .ToList();

        if (wanted.Count == 0 || occupancy.Count == 0) return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var activity in occupancy.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (!wanted.Any(m => m.Matches(activity.Name, activity.SymbolicLink))) continue;

            var device = activity.Name.Length > 0 ? activity.Name : activity.SymbolicLink;
            if (device.Length == 0 || !seen.Add(device)) continue;

            var who = string.IsNullOrWhiteSpace(activity.Process) ? "某个程序" : activity.Process.Trim();
            result.Add(new AlertInfo
            {
                Title = AlertTitle,
                Detail = $"{who} 正在使用 {device}",
                Level = AlertLevel,
                IconName = AlertIcon,
                FontSize = titleFontSize,
            });
        }

        return result;
    }
}
