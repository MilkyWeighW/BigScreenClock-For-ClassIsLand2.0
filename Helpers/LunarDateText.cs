using System;
using System.Globalization;

namespace LargeScreenClockRevived.Helpers;

/// <summary>
/// 农历文字（1.4.3.0）：把 <see cref="ChineseLunisolarCalendar"/> 给出的年/月/日翻成中文，
/// 并支持「文言」模板渲染。
///
/// 只做展示用的一小层，不参与任何日期计算 —— 闰月、大小月都由框架的农历算法决定：
/// <see cref="ChineseLunisolarCalendar.GetMonth(DateTime)"/> 在闰年闰月后会把月份整体后移一位，
/// 所以这里先用 <see cref="ChineseLunisolarCalendar.GetLeapMonth(int)"/> 换算回「真实的第几个月」。
/// </summary>
public static class LunarDateText
{
    /// <summary>默认文言模板。改这里等于改新装用户的默认值，老配置照旧读自己存的那份。</summary>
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

    /// <summary>农历分解结果：干支年（如「甲辰」）、生肖（如「龙」）、月名（含「闰」）、日名。</summary>
    public readonly record struct Parts(string StemBranch, string Animal, string Month, string Day, bool IsLeapMonth)
    {
        /// <summary>不带「闰」的月份文字，用于「农历冬月廿三」这种短写。</summary>
        public string ShortMonth => Month.TrimStart('闰');
    }

    /// <summary>取某个公历日期对应的农历文字；超出农历支持范围（1901–2100 之外）时返回 false。</summary>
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
                month -= 1;             // 闰月之后整体后移了一位，换算回真实月份
            }

            if (month < 1 || month > 12 || day < 1 || day > 30) return false;

            // 干支按农历年算（以立春/春节为界的差别这里不追，展示用足够稳定）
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
            // 日期超出农历范围（历法只覆盖 1901-02-19 ~ 2100-12-31）
            return false;
        }
    }

    /// <summary>「农历冬月廿三」这种短写（不带干支），用于公历 + 农历并排显示。</summary>
    public static string? ShortText(DateTime date)
        => TryGet(date, out var parts) ? "农历" + parts.ShortMonth + parts.Day : null;

    /// <summary>
    /// 按模板渲染文言日期。模板里的占位符：{干支} {年} {月} {日} {生肖} {农历}。
    /// 模板为空或渲染后什么都不剩时回退到 <see cref="DefaultTemplate"/>，保证永远有一行字。
    /// </summary>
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
