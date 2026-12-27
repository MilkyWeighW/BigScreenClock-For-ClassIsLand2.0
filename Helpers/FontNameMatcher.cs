using System;
using System.Collections.Concurrent;
using Avalonia.Media;

namespace LargeScreenClockRevived.Helpers;

public static class FontNameMatcher
{
    private static readonly ConcurrentDictionary<(string Name, string Fallback), FontFamily> Cache = new();

    public static FontFamily Resolve(string? requested, FontFamily? fallback)
    {
        var fallbackFamily = fallback ?? FontFamily.Default;
        if (string.IsNullOrWhiteSpace(requested)) return fallbackFamily;

        var name = requested.Trim();
        var fallbackKey = fallbackFamily.ToString();
        var key = (name.ToLowerInvariant(), fallbackKey);
        if (Cache.TryGetValue(key, out var cached)) return cached;

        if (name.Contains(','))
        {
            try { return Cache.GetOrAdd(key, FontFamily.Parse(name)); }
            catch { return fallbackFamily; }
        }

        try
        {
            var systems = FontManager.Current.SystemFonts;

            foreach (var family in systems)
            {
                if (string.Equals(family.Name, name, StringComparison.OrdinalIgnoreCase))
                    return Cache.GetOrAdd(key, family);
            }

            foreach (var family in systems)
            {
                if (family.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
                    return Cache.GetOrAdd(key, family);
            }

            foreach (var family in systems)
            {
                if (name.Contains(family.Name, StringComparison.OrdinalIgnoreCase))
                    return Cache.GetOrAdd(key, family);
            }
        }
        catch
        {

        }

        try { return Cache.GetOrAdd(key, FontFamily.Parse(name)); }
        catch { return Cache.GetOrAdd(key, fallbackFamily); }
    }
}
