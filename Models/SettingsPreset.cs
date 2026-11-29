namespace LargeScreenClockRevived.Models;

/// <summary>
/// 一组保存下来的设置快照（1.4.3.0 的预设系统）。
///
/// 存的是整份 <see cref="PluginSettings"/> 的序列化结果（外观 + 组件配置 + 行为设置全在内），
/// 应用时走 <see cref="PluginSettings.ApplyPreset"/> 逐项拷贝回当前实例 —— 这样所有绑定、
/// 组件外壳、背景层都不需要重建，天然是热重载。
/// </summary>
public sealed class SettingsPreset
{
    /// <summary>预设名字（设置页下拉里显示）。</summary>
    public string Name { get; set; } = "";

    /// <summary>整份设置的 JSON（camelCase，与 Settings.json 同一套规则）。</summary>
    public string Json { get; set; } = "";

    /// <summary>保存时间（ISO 8601，只用来给人看与排序）。</summary>
    public string CreatedAt { get; set; } = "";
}
