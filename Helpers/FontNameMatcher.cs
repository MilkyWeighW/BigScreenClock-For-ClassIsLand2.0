using System;
using Avalonia.Media;

namespace LargeScreenClockRevived.Helpers;

/// <summary>
/// 字体名解析（1.4.3.0）：用户手填的字体名不再要求与系统字体名逐字一致。
///
/// 匹配顺序（都不区分大小写）：
/// 1. 系统字体名完全相同；
/// 2. 请求名是系统字体名的一部分（「yahei」→「Microsoft YaHei」）；
/// 3. 系统字体名是请求名的一部分（「Microsoft YaHei UI 18pt」→「Microsoft YaHei」）。
/// 三条都不中时回退到调用方给的字体（组件里就是那段文字当前继承的字体，即「音量条当前字体」）。
/// 带逗号的字体回退列表（如「微软雅黑,SimHei」）原样交给 Avalonia，那是合法写法，不做名称匹配。
/// </summary>
public static class FontNameMatcher
{
    /// <summary>按名称匹配一个字体族；匹配不到时返回 <paramref name="fallback"/>。</summary>
    public static FontFamily Resolve(string? requested, FontFamily? fallback)
    {
        var fallbackFamily = fallback ?? FontFamily.Default;
        if (string.IsNullOrWhiteSpace(requested)) return fallbackFamily;

        var name = requested.Trim();

        // 逗号分隔的回退列表是 Avalonia 自己的语法，直接交给它解析
        if (name.Contains(','))
        {
            try { return FontFamily.Parse(name); }
            catch { return fallbackFamily; }
        }

        try
        {
            var systems = FontManager.Current.SystemFonts;

            foreach (var family in systems)
            {
                if (string.Equals(family.Name, name, StringComparison.OrdinalIgnoreCase))
                    return family;
            }

            foreach (var family in systems)
            {
                if (family.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
                    return family;
            }

            foreach (var family in systems)
            {
                if (name.Contains(family.Name, StringComparison.OrdinalIgnoreCase))
                    return family;
            }
        }
        catch
        {
            // 拿不到系统字体列表（无字体后端的极端环境）：按原样交给 Avalonia 试一次
        }

        try { return FontFamily.Parse(name); }
        catch { return fallbackFamily; }
    }
}
