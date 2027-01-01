using System.Text;

namespace LargeScreenClockRevived.Services;

/// <summary>整理 TOML 文本版式：不同表头之间留出空行，便于阅读。</summary>
public static class TomlFormatter
{
    public static string Format(string? toml)
    {
        if (string.IsNullOrEmpty(toml)) return "";

        var normalized = toml.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var builder = new StringBuilder(normalized.Length + 64);
        var hasContent = false;

        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            var isSection = trimmed.StartsWith('[') && trimmed.EndsWith(']');
            if (isSection && hasContent && builder.Length > 0)
            {
                // 去掉上一行已有的空行，统一只保留一个空行分隔。
                while (builder.Length >= 2 && builder[^1] == '\n' && builder[^2] == '\n')
                    builder.Length--;
                if (builder[^1] != '\n') builder.Append('\n');
                builder.Append('\n');
            }

            builder.Append(line).Append('\n');
            if (line.Length > 0) hasContent = true;
        }

        // 输入本来就以换行结尾时会多出一个空行，去掉。
        if (normalized.EndsWith('\n') && builder.Length > 0 && builder[^1] == '\n')
            builder.Length--;

        return builder.ToString();
    }
}
