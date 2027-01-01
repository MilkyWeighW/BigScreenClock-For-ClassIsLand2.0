using System.Diagnostics;
using LargeScreenClockRevived.Models;
using Microsoft.Extensions.Hosting;

namespace LargeScreenClockRevived.Services;

public sealed record SettingsLoadOutcome(
    PluginSettings Settings,
    bool WasMigrated,
    bool WasRecovered,
    string? BackupPath,
    SettingsMigrationResult Migration);

public sealed class SettingsService : IDisposable
{
    private readonly Action _requestSave;
    private bool _disposed;

    public SettingsService(
        string settingsPath,
        PluginSettings settings,
        SettingsPersistence? persistence = null,
        Action? requestSave = null)
    {
        SettingsPath = settingsPath;
        Settings = settings;
        Persistence = persistence;
        _requestSave = requestSave ?? (() => persistence?.RequestSave());
        Settings.PropertyChanged += OnSettingsPropertyChanged;
    }

    public string SettingsPath { get; }

    public PluginSettings Settings { get; }

    public SettingsPersistence? Persistence { get; }

    public event EventHandler? BatchApplied;

    public long RequestSave()
    {
        if (_disposed) return Persistence?.CurrentVersion ?? 0;
        return Persistence?.RequestSave() ?? 0;
    }

    public static SettingsLoadOutcome Load(string path, SettingsMigrationPipeline? pipeline = null)
    {
        pipeline ??= new SettingsMigrationPipeline();
        var settings = new PluginSettings();
        var wasRecovered = false;
        var loadedFromFile = false;
        string? backupPath = null;

        if (File.Exists(path))
        {
            string? text = null;
            try { text = File.ReadAllText(path); }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SettingsService] 读取配置文件失败：{ex.Message}");
            }

            var parsed = text is null ? null : SettingsStore.Deserialize(text);
            if (parsed is null)
            {
                wasRecovered = true;
                backupPath = BackupFile(path, path + ".corrupt.bak");
                Debug.WriteLine($"[SettingsService] 配置文件损坏，已备份并回退默认设置：{path}");
            }
            else
            {
                settings = parsed;
                loadedFromFile = true;
            }
        }

        var migration = pipeline.Run(settings, loadedFromFile);
        var wasMigrated = migration.Changed;
        if (wasMigrated && loadedFromFile)
        {
            var migrationBackup = BackupFile(path, path + ".bak");
            backupPath ??= migrationBackup;
        }

        return new SettingsLoadOutcome(settings, wasMigrated, wasRecovered, backupPath, migration);
    }

    public bool TryUpdate(Action<PluginSettings> mutate, out string? error)
    {
        if (mutate is null)
        {
            error = "更新操作不能为空";
            return false;
        }

        var staged = SettingsMapper.Clone(Settings);
        try
        {
            mutate(staged);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        return ValidateAndCommit(staged, out error);
    }

    public bool TryApplyPreset(SettingsPreset? preset, out string? error)
    {
        if (preset is null)
        {
            error = "请先选择预设";
            return false;
        }

        var snapshot = PresetStore.Restore(preset.Json);
        if (snapshot is null)
        {
            error = "预设内容无效";
            return false;
        }

        var staged = SettingsMapper.Clone(Settings);
        using (staged.SuspendNotifications())
        {
            SettingsMapper.CopyPresetValues(snapshot, staged);
            SettingsLayoutNormalizer.Normalize(staged);
        }

        staged.SchemaVersion = Settings.SchemaVersion;
        staged.ClockSplitMigrationVersion = Settings.ClockSplitMigrationVersion;
        staged.StickerFontMigrationVersion = Settings.StickerFontMigrationVersion;
        staged.ComponentVisibilityMigrationVersion = Settings.ComponentVisibilityMigrationVersion;
        staged.ComponentDefaultsMigrationVersion = Settings.ComponentDefaultsMigrationVersion;
        staged.BackgroundDimMigrationVersion = Settings.BackgroundDimMigrationVersion;
        staged.StickerMigrationVersion = Settings.StickerMigrationVersion;
        staged.AppliedPaletteVariant = Settings.AppliedPaletteVariant;
        staged.AdditionalData = null;
        return ValidateAndCommit(staged, out error);
    }

    public bool TryReset(out string? error)
    {
        var staged = new PluginSettings();
        SettingsLayoutNormalizer.Normalize(staged);
        staged.SchemaVersion = Settings.SchemaVersion;
        staged.ClockSplitMigrationVersion = Settings.ClockSplitMigrationVersion;
        staged.StickerFontMigrationVersion = Settings.StickerFontMigrationVersion;
        staged.ComponentVisibilityMigrationVersion = Settings.ComponentVisibilityMigrationVersion;
        staged.ComponentDefaultsMigrationVersion = Settings.ComponentDefaultsMigrationVersion;
        staged.BackgroundDimMigrationVersion = Settings.BackgroundDimMigrationVersion;
        staged.StickerMigrationVersion = Settings.StickerMigrationVersion;
        staged.AppliedPaletteVariant = Settings.AppliedPaletteVariant;
        foreach (var preset in Settings.Presets)
        {
            staged.Presets.Add(new SettingsPreset
            {
                Name = preset.Name,
                Json = preset.Json,
                CreatedAt = preset.CreatedAt,
            });
        }

        return ValidateAndCommit(staged, out error);
    }

    private bool ValidateAndCommit(PluginSettings staged, out string? error)
    {
        if (!SettingsValidator.TryValidate(staged, out error)) return false;
        Commit(staged);
        return true;
    }

    private void Commit(PluginSettings staged)
    {
        using (Settings.SuspendNotifications())
        {
            SettingsMapper.CopyAllValues(staged, Settings);
        }

        BatchApplied?.Invoke(this, EventArgs.Empty);
    }

    private static string? BackupFile(string source, string destination)
    {
        try
        {
            if (!File.Exists(source)) return null;
            File.Copy(source, destination, overwrite: true);
            return destination;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsService] 备份配置失败：{ex.Message}");
            return null;
        }
    }

    private void OnSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => _requestSave();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Settings.PropertyChanged -= OnSettingsPropertyChanged;
    }
}
