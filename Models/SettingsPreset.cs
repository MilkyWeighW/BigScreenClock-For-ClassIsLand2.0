namespace LargeScreenClockRevived.Models;

public sealed class SettingsPreset
{

    public string Name { get; set; } = "";

    /// <summary>预设保存的设置内容（TOML 文本，不含 presets 字段）。</summary>
    public string Content { get; set; } = "";

    public string CreatedAt { get; set; } = "";
}
