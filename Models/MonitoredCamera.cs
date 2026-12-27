namespace LargeScreenClockRevived.Models;

public readonly record struct MonitoredCamera(string Name, string SymbolicLink)
{

    private const string Separator = "|||";

    public static MonitoredCamera Parse(string entry)
    {
        entry ??= "";
        var at = entry.IndexOf(Separator, StringComparison.Ordinal);
        return at < 0
            ? new MonitoredCamera(entry.Trim(), "")
            : new MonitoredCamera(entry[..at].Trim(), entry[(at + Separator.Length)..].Trim());
    }

    public string ToSettingValue()
            => SymbolicLink.Length == 0 ? Name : Name + Separator + SymbolicLink;

    public bool Matches(string deviceName, string deviceLink)
    {
        if (SymbolicLink.Length > 0 && deviceLink.Length > 0)
            return string.Equals(SymbolicLink, deviceLink, StringComparison.OrdinalIgnoreCase);

        return Name.Length > 0 && string.Equals(Name, deviceName, StringComparison.OrdinalIgnoreCase);
    }
}
