using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public sealed record SettingsMigrationResult(
    int FromVersion,
    int ToVersion,
    IReadOnlyList<string> AppliedSteps)
{
    public bool Changed => AppliedSteps.Count > 0 || FromVersion != ToVersion;
}

public sealed class SettingsMigrationPipeline
{
    public const int CurrentSchemaVersion = 9;

    private readonly IReadOnlyList<MigrationStep> _steps;

    public SettingsMigrationPipeline()
    {
        _steps = new MigrationStep[]
        {
            new(1, "clock-split", MigrateClockSplit),
            new(2, "sticker-font-defaults", MigrateStickerFontDefaults),
            new(3, "legacy-component-visibility", MigrateLegacyComponentVisibility),
            new(4, "component-defaults", MigrateComponentDefaults),
            new(5, "background-dim-default", MigrateBackgroundDimDefault),
            new(6, "legacy-background-and-theme", MigrateLegacyBackgroundAndTheme),
            new(7, "sticker-instances", MigrateStickerInstances),
            new(8, "layout-normalization", (settings, _) => SettingsLayoutNormalizer.Normalize(settings)),
            new(9, "preset-cleanup", (settings, _) => PresetStore.TrimInflatedPresets(settings)),
        };
    }

    public SettingsMigrationResult Run(PluginSettings settings, bool loadedFromFile = true)
    {
        var fromVersion = settings.SchemaVersion;
        if (fromVersion > CurrentSchemaVersion)
        {
            return new SettingsMigrationResult(fromVersion, fromVersion, Array.Empty<string>());
        }

        var applied = new List<string>();
        foreach (var step in _steps)
        {
            if (settings.SchemaVersion >= step.Version) continue;
            step.Apply(settings, loadedFromFile);
            settings.SchemaVersion = step.Version;
            applied.Add(step.Name);
        }

        return new SettingsMigrationResult(fromVersion, settings.SchemaVersion, applied);
    }

    private static void MigrateClockSplit(PluginSettings settings, bool _)
    {
        if (settings.ClockSplitMigrationVersion >= 1) return;
        settings.ClockSplitMigrationVersion = 1;

        if (!settings.ComponentLayouts.TryGetValue(PluginSettings.LegacyClockComponentId, out var legacy)
            || legacy is null)
            return;

        foreach (var id in PluginSettings.ClockComponentIds)
        {
            if (settings.ComponentLayouts.ContainsKey(id)) continue;
            var layout = settings.GetOrAddComponentLayout(id);
            SettingsLayoutNormalizer.CopyLayoutValues(legacy, layout);
            if (id == "clockMs") layout.Enabled = false;
        }

        settings.ComponentLayouts.Remove(PluginSettings.LegacyClockComponentId);
    }

    private static void MigrateStickerFontDefaults(PluginSettings settings, bool _)
    {
        if (settings.StickerFontMigrationVersion >= 1) return;
        settings.StickerFontMigrationVersion = 1;

        foreach (var (id, layout) in settings.ComponentLayouts)
        {
            if (layout is null || !id.StartsWith(ComponentIds.ImagePrefix, StringComparison.Ordinal)) continue;
            layout.FontFamily = "";
            layout.FontSize = 0;
            layout.FontWeight = 0;
            layout.TextMaterial = 0;
        }
    }

    private static void MigrateLegacyComponentVisibility(PluginSettings settings, bool _)
    {
        if (settings.ComponentVisibilityMigrationVersion >= 1) return;

        void Move(string componentId, bool visible)
            => settings.GetOrAddComponentLayout(componentId).Enabled = visible;

        Move("volume", settings.ShowDecibelMeter);
        Move("counter", settings.ShowNoisyCounter);
        Move("reminderPanel", settings.ShowReminderPanel);
        Move("weather", settings.ShowWeatherReminder);
        Move("alertDetail", settings.ShowAlertsReminder);
        Move("textMerge", settings.ShowTextReminder);
        Move("rainMerge", settings.ShowRainReminder);
        Move("earthquake", settings.ShowEarthquakeReminder);

        settings.ShowDecibelMeter = true;
        settings.ShowNoisyCounter = true;
        settings.ShowReminderPanel = true;
        settings.ShowWeatherReminder = true;
        settings.ShowAlertsReminder = true;
        settings.ShowTextReminder = true;
        settings.ShowRainReminder = true;
        settings.ShowEarthquakeReminder = true;
        settings.ComponentVisibilityMigrationVersion = 1;
    }

    private static void MigrateComponentDefaults(PluginSettings settings, bool _)
    {
        if (settings.ComponentDefaultsMigrationVersion < 1)
        {
            foreach (var id in new[] { "weather", "date", "rainMerge", "textMerge", "reminderPanel" })
                settings.GetOrAddComponentLayout(id).Enabled = false;

            settings.ComponentLayouts.Remove(ComponentIds.LegacyImage);
            settings.ComponentDefaultsMigrationVersion = 1;
        }

        static bool Near(double value, double expected) => Math.Abs(value - expected) < 0.0001;

        if (settings.ComponentDefaultsMigrationVersion < 2)
        {
            var hour = settings.GetOrAddComponentLayout("clockHour");
            if (Near(hour.Scale, 1) && Near(hour.OffsetX, 13) && Near(hour.OffsetY, -5))
            {
                hour.OffsetX = 0;
                hour.OffsetY = 0;
            }

            var minute = settings.GetOrAddComponentLayout("clockMinute");
            if (Near(minute.Scale, 1) && Near(minute.OffsetX, 0) && Near(minute.OffsetY, 15))
                minute.OffsetY = 0;

            var second = settings.GetOrAddComponentLayout("clockSecond");
            if (Near(second.Scale, 0.2) && Near(second.OffsetX, -13) && Near(second.OffsetY, 30))
            {
                second.Scale = 1;
                second.OffsetX = 0;
                second.OffsetY = 0;
            }

            settings.ComponentDefaultsMigrationVersion = 2;
        }

        if (settings.ComponentDefaultsMigrationVersion >= 3) return;

        if (Near(settings.ClockPositionPercent, 30)) settings.ClockPositionPercent = 50;
        var date = settings.GetOrAddComponentLayout("date");
        if (Near(date.OffsetX, -41)) date.OffsetX = 0;
        settings.ComponentDefaultsMigrationVersion = 3;
    }

    private static void MigrateBackgroundDimDefault(PluginSettings settings, bool _)
    {
        if (settings.BackgroundDimMigrationVersion >= 2) return;

        static bool Near(double value, double expected) => Math.Abs(value - expected) < 0.01;

        var oldBase = settings.BaseLayer?.Brightness ?? 0;
        var oldBaseDefault = Near(oldBase, -46.83544303797469);
        if (!oldBaseDefault && Near(settings.BackgroundDim, -30) && Math.Abs(oldBase) > 0.5)
            settings.BackgroundDim = oldBase;
        else if (Near(settings.BackgroundDim, -30) || (Near(settings.BackgroundDim, 0) && oldBaseDefault))
            settings.BackgroundDim = 0;

        if (settings.BaseLayer is not null && (oldBaseDefault || Near(oldBase, settings.BackgroundDim)))
            settings.BaseLayer.Brightness = 0;
        if (Near(settings.CurrentScreenDim, -30)) settings.CurrentScreenDim = 0;
        settings.BackgroundDimMigrationVersion = 2;
    }

    private static void MigrateLegacyBackgroundAndTheme(PluginSettings settings, bool loadedFromFile)
    {
        if (!loadedFromFile) return;

        if (!string.IsNullOrWhiteSpace(settings.BackgroundImageFile)
            && settings.BackgroundKind != (int)BackgroundKind.CustomImage)
            settings.BackgroundKind = (int)BackgroundKind.CustomImage;

        ClockThemeApplier.MigrateLegacySettings(settings);
    }

    private static void MigrateStickerInstances(PluginSettings settings, bool _)
    {
        if (settings.StickerMigrationVersion < 1)
        {
            if (settings.ImageInstances.Count == 0 && !string.IsNullOrWhiteSpace(settings.CustomImageFile))
            {
                settings.ImageInstances.Add(new ImageInstance
                {
                    File = settings.CustomImageFile,
                    Stretch = settings.CustomImageStretch,
                });
                settings.CustomImageFile = "";
                settings.CustomImageStretch = 0;
            }

            settings.StickerMigrationVersion = 1;
        }

        foreach (var instance in settings.ImageInstances)
            settings.GetOrAddComponentLayout(instance.ComponentId);
    }

    private sealed record MigrationStep(int Version, string Name, Action<PluginSettings, bool> Apply);
}
