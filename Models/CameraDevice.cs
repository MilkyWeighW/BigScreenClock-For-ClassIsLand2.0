namespace LargeScreenClockRevived.Models;

public sealed record CameraDevice(string Name, string SymbolicLink);

public sealed record CameraActivity(string Name, string SymbolicLink, string Process);

public static class CameraDeviceNaming
{

    public static string ShortId(string symbolicLink)
    {
        var parts = (symbolicLink ?? "").Trim().Split('#');
        if (parts.Length < 3) return "";

        var bits = parts[2].Split('&', StringSplitOptions.RemoveEmptyEntries);
        var hash = bits.Length >= 2 ? bits[1].Trim() : "";
        return hash.Length is > 0 and <= 12 ? hash : "";
    }

    private static string PathTail(string symbolicLink)
    {
        var link = (symbolicLink ?? "").Trim();
        if (link.Length == 0) return "";
        return link.Length <= 12 ? link : "…" + link[^12..];
    }

    public static List<string> DisplayNames(IReadOnlyList<CameraDevice> devices)
    {
        var duplicated = devices
            .GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var names = new List<string>(devices.Count);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var device in devices)
        {
            if (!duplicated.Contains(device.Name))
            {
                names.Add(device.Name);
                continue;
            }

            var label = $"（{ShortId(device.SymbolicLink)}）";
            if (label.Length <= 2 || !used.Add(device.Name + label))
            {
                label = $"（{PathTail(device.SymbolicLink)}）";
                used.Add(device.Name + label);
            }

            names.Add(device.Name + label);
        }

        return names;
    }
}
