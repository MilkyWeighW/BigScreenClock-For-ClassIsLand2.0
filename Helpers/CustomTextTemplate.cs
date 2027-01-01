using System.Globalization;
using System.Text.RegularExpressions;

namespace LargeScreenClockRevived.Helpers;

public static class CustomTextTemplate
{
    private static readonly Regex TokenPattern = new(
        @"\{([a-zA-Z_]+)(?::([^{}]+))?\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("zh-CN");

    public static string Render(
        string? template,
        DateTime now,
        string? course,
        string? className,
        string? nextCourse,
        string? courseInfo,
        string? hitokoto = null,
        string? hitokotoFrom = null)
    {
        if (string.IsNullOrEmpty(template)) return "";

        return TokenPattern.Replace(template, match =>
        {
            var name = match.Groups[1].Value.ToLowerInvariant();
            var format = match.Groups[2].Success ? match.Groups[2].Value : null;
            return name switch
            {
                "date" => Format(now, format, "yyyy年M月d日"),
                "time" => Format(now, format, "HH:mm:ss"),
                "weekday" => Format(now, format, "dddd"),
                "datetime" => Format(now, format, "yyyy年M月d日 HH:mm:ss"),
                "lunar" => LunarDateText.ShortText(now) ?? "",
                "course" or "subject" or "class" or "classname" => className ?? course ?? "",
                "next" or "nextcourse" => nextCourse ?? "",
                "courseinfo" => courseInfo ?? "",
                "hitokoto" => hitokoto ?? "",
                "hitokoto_from" or "hitokotofrom" => hitokotoFrom ?? "",
                _ => match.Value,
            };
        });
    }

    private static string Format(DateTime now, string? format, string fallback)
    {
        if (string.IsNullOrWhiteSpace(format)) return now.ToString(fallback, Culture);
        try { return now.ToString(format, Culture); }
        catch { return now.ToString(fallback, Culture); }
    }
}
