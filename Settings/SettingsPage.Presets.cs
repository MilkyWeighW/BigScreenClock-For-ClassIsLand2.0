using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Interactivity;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Settings;

/// <summary>
/// SettingsPage 拆分之一：预设（1.4.3.0）。
///
/// 预设存的是整份 <see cref="PluginSettings"/> 的快照（外观 + 组件 + 行为），
/// 套用时逐项拷贝回同一个设置实例，所以绑定、组件外壳、背景层都不用重建 —— 天然热重载。
/// </summary>
public partial class SettingsPage
{
    /// <summary>预设下拉的数据源。列表一变就重新通知（ComboBox 不监听集合内部变化）。</summary>
    public IReadOnlyList<SettingsPreset> PresetOptions => _settings.Presets.ToList();

    private SettingsPreset? _selectedPreset;

    /// <summary>当前选中的预设（下拉里的那一项）。</summary>
    public SettingsPreset? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (ReferenceEquals(_selectedPreset, value)) return;
            _selectedPreset = value;
            OnPropertyChanged(nameof(SelectedPreset));
        }
    }

    private string _newPresetName = "";

    /// <summary>「保存当前设置」那一栏里填的名字。</summary>
    public string NewPresetName
    {
        get => _newPresetName;
        set
        {
            var next = value ?? "";
            if (string.Equals(_newPresetName, next, StringComparison.Ordinal)) return;
            _newPresetName = next;
            OnPropertyChanged(nameof(NewPresetName));
        }
    }

    /// <summary>把此刻的全部设置存成一个命名预设（名字空就用「预设 N」）。</summary>
    private void SavePreset_Click(object? sender, RoutedEventArgs e)
    {
        var name = string.IsNullOrWhiteSpace(NewPresetName)
            ? $"预设 {_settings.Presets.Count + 1}"
            : NewPresetName.Trim();

        var preset = new SettingsPreset
        {
            Name = name,
            Json = PresetStore.Capture(_settings),
            CreatedAt = DateTime.Now.ToString("s"),
        };

        _settings.Presets.Add(preset);

        NewPresetName = "";
        OnPropertyChanged(nameof(PresetOptions));
        SelectedPreset = preset;

        Plugin.SaveSettings();
    }

    /// <summary>套用选中预设：逐项拷贝回当前设置，然后让页面与大屏预览重新求值。</summary>
    private void ApplyPreset_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedPreset is null) return;

        _settings.ApplyPreset(SelectedPreset);
        Plugin.SaveSettings();

        // 空字符串 = 「所有属性都变了」：设置页整片绑定重算，不用逐项通知
        OnPropertyChanged(string.Empty);

        try { _clockViewModel?.RefreshForPreview(); }
        catch { /* 预览刷新失败不影响设置已经套用 */ }
    }

    /// <summary>删除选中预设。</summary>
    private void DeletePreset_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedPreset is not { } preset) return;

        _settings.Presets.Remove(preset);
        SelectedPreset = null;
        OnPropertyChanged(nameof(PresetOptions));

        Plugin.SaveSettings();
    }
}
