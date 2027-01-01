using System.Diagnostics;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Settings;

public sealed partial class SettingsPageViewModel
{
    public AsyncCommand SavePresetCommand { get; private set; } = null!;
    public AsyncCommand ApplyPresetCommand { get; private set; } = null!;
    public AsyncCommand DeletePresetCommand { get; private set; } = null!;
    public AsyncCommand ExportPresetCommand { get; private set; } = null!;
    public AsyncCommand ImportPresetCommand { get; private set; } = null!;
    public AsyncCommand OpenPresetsFolderCommand { get; private set; } = null!;

    public string PresetsFolderPath => string.IsNullOrWhiteSpace(_configFolder)
        ? ""
        : PresetArchive.GetPresetsFolder(_configFolder);

    public IReadOnlyList<SettingsPreset> PresetOptions => _settings.Presets.ToList();

    private SettingsPreset? _selectedPreset;

    public SettingsPreset? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (ReferenceEquals(_selectedPreset, value)) return;
            _selectedPreset = value;
            OnPropertyChanged();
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
            OnPropertyChanged();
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
            OnPropertyChanged();
        }
    }

    private Task SavePresetAsync()
    {
        if (!_presetService.TrySaveCurrent(NewPresetName, out var preset, out var error))
        {
            PresetHint = error ?? "保存失败";
            return Task.CompletedTask;
        }

        NewPresetName = "";
        PresetHint = "已保存";
        OnPropertyChanged(nameof(PresetOptions));
        SelectedPreset = _settings.Presets.FirstOrDefault(p =>
            string.Equals(p.Name, preset!.Name, StringComparison.Ordinal)) ?? preset;
        return Task.CompletedTask;
    }

    private Task ApplyPresetAsync()
    {
        if (SelectedPreset is null) return Task.CompletedTask;
        if (!_presetService.TryApply(SelectedPreset, out var error))
        {
            PresetHint = error ?? "套用失败";
            return Task.CompletedTask;
        }

        ReloadComponentItemsFromSettings();
        HitokotoService.Restart();
        OnPropertyChanged(string.Empty);
        PresetHint = "已套用";
        Preview.RefreshNow();
        return Task.CompletedTask;
    }

    private Task DeletePresetAsync()
    {
        if (SelectedPreset is not { } preset) return Task.CompletedTask;
        if (!_presetService.TryDelete(preset, out var error))
        {
            PresetHint = error ?? "删除失败";
            return Task.CompletedTask;
        }

        SelectedPreset = _settings.Presets.FirstOrDefault();
        PresetHint = "已删除";
        OnPropertyChanged(nameof(PresetOptions));
        return Task.CompletedTask;
    }

    private async Task ExportPresetAsync()
    {
        if (SelectedPreset is not { } preset)
        {
            PresetHint = "请先选择预设";
            return;
        }

        try
        {
            var path = await Task.Run(() => PresetArchive.Export(_configFolder, preset));
            PresetHint = $"已导出到 {PresetArchive.PresetsFolderName}/{Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            PresetHint = "导出失败：" + ex.Message;
            Debug.WriteLine(ex);
        }
    }

    private async Task ImportPresetAsync()
    {
        try
        {
            var paths = await _fileDialogs.OpenFilesAsync("导入预设", ["*.zip"]);
            if (paths.Count == 0) return;

            var imported = new List<SettingsPreset>();
            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
                imported.AddRange(await Task.Run(() => PresetArchive.Import(path, _configFolder)));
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
            PresetHint = "导入失败：" + ex.Message;
            Debug.WriteLine(ex);
        }
    }

    private void OpenPresetsFolder()
    {
        var folder = PresetsFolderPath;
        if (string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo
        {
            FileName = folder,
            UseShellExecute = true,
        });
    }
}
