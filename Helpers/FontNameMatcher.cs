using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;

namespace LargeScreenClockRevived.Helpers;

public static class FontNameMatcher
{
    private static readonly object Gate = new();
    private static Dictionary<string, FontFamily>? _families;
    private static IReadOnlyList<string>? _names;

    public static IReadOnlyList<string> GetOptions(string defaultLabel)
    {
        var names = GetNames();
        var options = new string[names.Count + 1];
        options[0] = defaultLabel;
        for (var i = 0; i < names.Count; i++) options[i + 1] = names[i];
        return options;
    }

    public static string? MatchName(string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested)) return null;
        var families = EnsureFamilies();
        foreach (var part in SplitNames(requested))
        {
            if (families.TryGetValue(part, out var family)) return family.Name;
        }
        return null;
    }

    public static FontFamily Resolve(string? requested, FontFamily? fallback)
    {
        var fallbackFamily = fallback ?? FontFamily.Default;
        if (string.IsNullOrWhiteSpace(requested)) return fallbackFamily;

        var families = EnsureFamilies();
        foreach (var part in SplitNames(requested))
        {
            if (families.TryGetValue(part, out var family)) return family;
        }
        return fallbackFamily;
    }

    private static IReadOnlyList<string> GetNames()
    {
        EnsureFamilies();
        return _names ?? Array.Empty<string>();
    }

    private static Dictionary<string, FontFamily> EnsureFamilies()
    {
        if (_families is { } cached) return cached;
        lock (Gate)
        {
            if (_families is { } loaded) return loaded;
            var families = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);
            var names = new List<string>();
            try
            {
                foreach (var family in FontManager.Current.SystemFonts)
                {
                    var name = family.Name?.Trim();
                    if (string.IsNullOrWhiteSpace(name) || !families.TryAdd(name, family)) continue;
                    names.Add(name);
                }
            }
            catch
            {
                return families;
            }

            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            _names = names;
            _families = families;
            return families;
        }
    }

    private static string[] SplitNames(string value)
        => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
