namespace LargeScreenClockRevived.Models;

public static class CiMainFont
{

    public const string Fallback = "Microsoft YaHei UI, SimHei";

    public static string? Build(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        foreach (var part in raw.Split(','))
        {
            var name = part.Trim();
            if (name.Length > 0) return $"{name}, {Fallback}";
        }
        return null;
    }
}
