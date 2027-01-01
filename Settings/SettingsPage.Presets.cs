using System.IO;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Settings;

public partial class SettingsPage
{
    public IReadOnlyList<SettingsPreset> PresetOptions => _settings.Presets.ToList();

    private SettingsPreset? _selectedPreset;

    public SettingsPreset? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (ReferenceEquals(_selectedPreset, value)) return;
            _selectedPreset = value;
            OnPropertyChanged(nameof(SelectedPreset));
            OnPropertyChanged(nameof(HasSelectedPreset));
        }
    }

    public bool HasSelectedPreset => SelectedPreset is not null;

    private string _newPresetName = "";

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

    private string _presetHint = "";

    public string PresetHint
    {
        get => _presetHint;
        private set
        {
            if (string.Equals(_presetHint, value, StringComparison.Ordinal)) return;
            _presetHint = value;
            OnPropertyChanged(nameof(PresetHint));
        }
    }

    private void SavePreset_Click(object? sender, RoutedEventArgs e)
    {
        if (!_presetService.TrySaveCurrent(NewPresetName, out var preset, out var error))
        {
            PresetHint = error ?? "保存失败";
            return;
        }

        NewPresetName = "";
        PresetHint = "已保存";
        OnPropertyChanged(nameof(PresetOptions));
        SelectedPreset = _settings.Presets.FirstOrDefault(p =>
            string.Equals(p.Name, preset!.Name, StringComparison.Ordinal)) ?? preset;
    }

    private void ApplyPreset_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedPreset is null) return;

        if (!_presetService.TryApply(SelectedPreset, out var error))
        {
            PresetHint = error ?? "套用失败";
            return;
        }

        RefreshComponentItemsAfterReset();
        HitokotoService.Restart();
        OnPropertyChanged(string.Empty);
        PresetHint = "已套用";

        try { _previewViewModel?.RefreshForPreview(); }
        catch { }
    }

    private void DeletePreset_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedPreset is not { } preset) return;

        if (!_presetService.TryDelete(preset, out var error))
        {
            PresetHint = error ?? "删除失败";
            return;
        }

        SelectedPreset = _settings.Presets.FirstOrDefault();
        PresetHint = "已删除";
        OnPropertyChanged(nameof(PresetOptions));
    }

    private async void ExportPreset_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedPreset is not { } preset)
        {
            PresetHint = "请先选择预设";
            return;
        }

        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            var fileName = SafeFileName(preset.Name);
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出预设",
                SuggestedFileName = fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    ? fileName
                    : fileName + ".json",
                FileTypeChoices =
                [
                    new FilePickerFileType("预设文件") { Patterns = ["*.json"] },
                ],
            });
            var path = file?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) return;

            await File.WriteAllTextAsync(path, PresetStore.Export(preset), new UTF8Encoding(false));
            PresetHint = "已导出";
        }
        catch (Exception ex)
        {
            PresetHint = "导出失败";
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private async void ImportPreset_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入预设",
                AllowMultiple = true,
                FileTypeFilter =
                [
                    new FilePickerFileType("预设文件") { Patterns = ["*.json"] },
                ],
            });
            if (files.Count == 0) return;

            var imported = new List<SettingsPreset>();
            foreach (var file in files)
            {
                var path = file.TryGetLocalPath();
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
                var text = await File.ReadAllTextAsync(path);
                var fallback = Path.GetFileNameWithoutExtension(path);
                imported.AddRange(PresetStore.Import(text, fallback));
            }

            if (imported.Count == 0)
            {
                PresetHint = "未识别到预设";
                return;
            }

            if (!_presetService.TryAddImported(imported, out var addedCount, out var error))
            {
                PresetHint = error ?? "导入失败";
                return;
            }

            SelectedPreset = _settings.Presets.LastOrDefault();
            OnPropertyChanged(nameof(PresetOptions));
            PresetHint = $"已导入 {addedCount} 个预设";
        }
        catch (Exception ex)
        {
            PresetHint = "导入失败";
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private static string SafeFileName(string? name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var text = new string((name ?? "预设").Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(text) ? "预设" : text;
    }
}
