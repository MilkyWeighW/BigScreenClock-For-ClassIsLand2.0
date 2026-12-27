using System;
using System.Globalization;

namespace LargeScreenClockRevived.Helpers;

public static class LunarDateText
{

    public const string DefaultTemplate = "{干支}年{月}{日}";

    private static readonly ChineseLunisolarCalendar Calendar = new();

    private static readonly string[] MonthNames =
    {
        "正月", "二月", "三月", "四月", "五月", "六月",
        "七月", "八月", "九月", "十月", "冬月", "腊月",
    };

    private static readonly string[] DayNames =
    {
        "初一", "初二", "初三", "初四", "初五", "初六", "初七", "初八", "初九", "初十",
        "十一", "十二", "十三", "十四", "十五", "十六", "十七", "十八", "十九", "二十",
        "廿一", "廿二", "廿三", "廿四", "廿五", "廿六", "廿七", "廿八", "廿九", "三十",
    };

    private static readonly string[] HeavenlyStems = { "甲", "乙", "丙", "丁", "戊", "己", "庚", "辛", "壬", "癸" };
    private static readonly string[] EarthlyBranches = { "子", "丑", "寅", "卯", "辰", "巳", "午", "未", "申", "酉", "戌", "亥" };
    private static readonly string[] Animals = { "鼠", "牛", "虎", "兔", "龙", "蛇", "马", "羊", "猴", "鸡", "狗", "猪" };

    public readonly record struct Parts(string StemBranch, string Animal, string Month, string Day, bool IsLeapMonth)
    {

        public string ShortMonth => Month.TrimStart('闰');
    }

    public static bool TryGet(DateTime date, out Parts parts)
    {
        parts = default;
        try
        {
            var year = Calendar.GetYear(date);
            var month = Calendar.GetMonth(date);
            var day = Calendar.GetDayOfMonth(date);

            var leapMonth = Calendar.GetLeapMonth(year);
            var isLeap = false;
            if (leapMonth > 0 && month >= leapMonth)
            {
                if (month == leapMonth) isLeap = true;
                month -= 1;
            }

            if (month < 1 || month > 12 || day < 1 || day > 30) return false;

            var stem = HeavenlyStems[((year - 4) % 10 + 10) % 10];
            var branch = EarthlyBranches[((year - 4) % 12 + 12) % 12];

            parts = new Parts(
                stem + branch,
                Animals[((year - 4) % 12 + 12) % 12],
                (isLeap ? "闰" : "") + MonthNames[month - 1],
                DayNames[day - 1],
                isLeap);
            return true;
        }
        catch
        {

            return false;
        }
    }

    public static string? ShortText(DateTime date)
            => TryGet(date, out var parts) ? "农历" + parts.ShortMonth + parts.Day : null;

    public static string? ClassicalText(DateTime date, string? template)
    {
        if (!TryGet(date, out var parts)) return null;

        var text = Render(date, parts, string.IsNullOrWhiteSpace(template) ? DefaultTemplate : template);
        if (string.IsNullOrWhiteSpace(text))
            text = Render(date, parts, DefaultTemplate);
        return text;
    }

    private static string Render(DateTime date, Parts parts, string template)
        => template
            .Replace("{干支}", parts.StemBranch, StringComparison.Ordinal)
            .Replace("{生肖}", parts.Animal, StringComparison.Ordinal)
            .Replace("{农历}", parts.ShortMonth + parts.Day, StringComparison.Ordinal)
            .Replace("{年}", date.Year.ToString(CultureInfo.InvariantCulture) + "年", StringComparison.Ordinal)
            .Replace("{月}", parts.Month, StringComparison.Ordinal)
            .Replace("{日}", parts.Day, StringComparison.Ordinal)
            .Trim();
}
