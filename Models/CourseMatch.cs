namespace LargeScreenClockRevived.Models;

public static class CourseMatch
{

    public static bool IsMatch(string? courseName, IEnumerable<string>? targets)
    {
        if (string.IsNullOrWhiteSpace(courseName) || targets == null) return false;

        var name = courseName.Trim();
        foreach (var target in targets)
        {
            if (string.IsNullOrWhiteSpace(target)) continue;
            if (string.Equals(name, target.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
