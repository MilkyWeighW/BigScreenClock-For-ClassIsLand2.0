using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public sealed class PresetService
{
    private readonly SettingsService _settingsService;

    public PresetService(SettingsService settingsService)
    {
        _settingsService = settingsService;
    }

    public IReadOnlyList<SettingsPreset> GetPresets() => _settingsService.Settings.Presets.ToList();

    public bool TrySaveCurrent(string? requestedName, out SettingsPreset? created, out string? error)
    {
        created = null;
        var baseName = string.IsNullOrWhiteSpace(requestedName)
            ? $"预设 {_settingsService.Settings.Presets.Count + 1}"
            : requestedName.Trim();
        var preset = new SettingsPreset
        {
            Name = UniquePresetName(baseName),
            Content = PresetStore.Capture(_settingsService.Settings),
            CreatedAt = DateTime.Now.ToString("s"),
        };

        if (!_settingsService.TryUpdate(settings => settings.Presets.Add(ClonePreset(preset)), out error))
            return false;

        created = preset;
        return true;
    }

    public bool TryDelete(SettingsPreset? preset, out string? error)
    {
        if (preset is null)
        {
            error = "请先选择预设";
            return false;
        }

        var index = _settingsService.Settings.Presets.IndexOf(preset);
        if (index < 0)
        {
            error = "预设不存在";
            return false;
        }

        return _settingsService.TryUpdate(settings =>
        {
            if (index < settings.Presets.Count) settings.Presets.RemoveAt(index);
        }, out error);
    }

    public bool TryApply(SettingsPreset? preset, out string? error)
        => _settingsService.TryApplyPreset(preset, out error);

    public bool TryAddImported(IEnumerable<SettingsPreset> presets, out int addedCount, out string? error)
    {
        addedCount = 0;
        var incoming = presets.ToList();
        if (incoming.Count == 0)
        {
            error = "未识别到预设";
            return false;
        }

        var count = 0;
        if (!_settingsService.TryUpdate(settings =>
        {
            foreach (var preset in incoming)
            {
                var name = UniquePresetName(preset.Name, settings.Presets);
                settings.Presets.Add(new SettingsPreset
                {
                    Name = name,
                    Content = preset.Content,
                    CreatedAt = preset.CreatedAt,
                });
                count++;
            }
        }, out error))
            return false;

        addedCount = count;
        return true;
    }

    public string UniquePresetName(string? requested, IEnumerable<SettingsPreset>? existing = null)
    {
        var baseName = string.IsNullOrWhiteSpace(requested) ? "预设" : requested.Trim();
        var name = baseName;
        var suffix = 2;
        var taken = (existing ?? _settingsService.Settings.Presets).ToList();
        while (taken.Any(preset => string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase)))
            name = $"{baseName} ({suffix++})";
        return name;
    }

    private static SettingsPreset ClonePreset(SettingsPreset preset)
        => new()
        {
            Name = preset.Name,
            Content = preset.Content,
            CreatedAt = preset.CreatedAt,
        };
}
