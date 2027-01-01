using System.Text.Json;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class SettingsMigrationPipelineTests
{
    private static PluginSettings Migrate(string json, bool loadedFromFile = true)
    {
        var settings = SettingsStore.Deserialize(json);
        Assert.NotNull(settings);
        var result = new SettingsMigrationPipeline().Run(settings!, loadedFromFile);
        Assert.Equal(SettingsMigrationPipeline.CurrentSchemaVersion, settings!.SchemaVersion);
        Assert.True(result.ToVersion >= result.FromVersion);
        return settings;
    }

    private static string Serialize(PluginSettings settings)
        => System.Text.Encoding.UTF8.GetString(SettingsStore.Serialize(settings));

    [Fact]
    public void CurrentFixtureIsNoOpAndRepeatRunIsIdempotent()
    {
        var pipeline = new SettingsMigrationPipeline();
        var settings = new PluginSettings();
        SettingsLayoutNormalizer.Normalize(settings);

        var first = pipeline.Run(settings, loadedFromFile: true);
        Assert.True(first.Changed);
        Assert.Equal(SettingsMigrationPipeline.CurrentSchemaVersion, settings.SchemaVersion);
        var snapshot = Serialize(settings);

        var second = pipeline.Run(settings, loadedFromFile: true);
        Assert.False(second.Changed);
        Assert.Empty(second.AppliedSteps);
        Assert.Equal(snapshot, Serialize(settings));
    }

    [Fact]
    public void FutureSchemaVersionIsLeftUntouched()
    {
        var settings = new PluginSettings
        {
            SchemaVersion = SettingsMigrationPipeline.CurrentSchemaVersion + 5,
            WindowTitle = "future",
        };
        settings.AdditionalData = new Dictionary<string, JsonElement>
        {
            ["futureOnly"] = JsonDocument.Parse("123").RootElement.Clone(),
        };

        var result = new SettingsMigrationPipeline().Run(settings, loadedFromFile: true);

        Assert.False(result.Changed);
        Assert.Equal(SettingsMigrationPipeline.CurrentSchemaVersion + 5, settings.SchemaVersion);
        Assert.Equal("future", settings.WindowTitle);
        Assert.Empty(settings.ComponentLayouts);
        var roundTrip = SettingsStore.Deserialize(Serialize(settings));
        Assert.NotNull(roundTrip);
        Assert.Equal(SettingsMigrationPipeline.CurrentSchemaVersion + 5, roundTrip!.SchemaVersion);
        Assert.True(roundTrip.AdditionalData!.ContainsKey("futureOnly"));
    }

    [Fact]
    public void ClockSplitLegacyFixtureMigratesLayoutAndIsIdempotent()
    {
        const string json = """
            {
              "schemaVersion": 0,
              "clockSplitMigrationVersion": 0,
              "clockHour": { "x": 1 },
              "componentVisibilityMigrationVersion": 1,
              "stickerFontMigrationVersion": 1,
              "componentDefaultsMigrationVersion": 3,
              "backgroundDimMigrationVersion": 2,
              "stickerMigrationVersion": 1,
              "componentLayouts": {
                "clock": { "scale": 0.8, "offsetX": 12, "offsetY": -8, "enabled": true }
              }
            }
            """;

        var settings = Migrate(json);

        Assert.False(settings.ComponentLayouts.ContainsKey("clock"));
        Assert.True(settings.ComponentLayouts.TryGetValue("clockHour", out var hour));
        Assert.Equal(0.8, hour!.Scale);
        Assert.Equal(12, hour.OffsetX);
        Assert.Equal(-8, hour.OffsetY);
        Assert.True(settings.ComponentLayouts.ContainsKey("clockMinute"));
        Assert.True(settings.ComponentLayouts.ContainsKey("clockSecond"));
        Assert.True(settings.ComponentLayouts.TryGetValue("clockMs", out var ms));
        Assert.False(ms!.Enabled);
        Assert.True(settings.ComponentLayouts.ContainsKey("date"));

        var snapshot = Serialize(settings);
        var repeat = new SettingsMigrationPipeline().Run(settings, loadedFromFile: true);
        Assert.False(repeat.Changed);
        Assert.Equal(snapshot, Serialize(settings));
    }

    [Fact]
    public void LegacyVisibilityFixtureMovesFlagsIntoLayoutsOnce()
    {
        const string json = """
            {
              "schemaVersion": 0,
              "clockSplitMigrationVersion": 1,
              "stickerFontMigrationVersion": 1,
              "componentDefaultsMigrationVersion": 3,
              "backgroundDimMigrationVersion": 2,
              "stickerMigrationVersion": 1,
              "componentVisibilityMigrationVersion": 0,
              "showDecibelMeter": false,
              "showNoisyCounter": false,
              "showReminderPanel": false,
              "showWeatherReminder": true,
              "showAlertsReminder": false,
              "showTextReminder": false,
              "showRainReminder": true,
              "showEarthquakeReminder": false
            }
            """;

        var settings = Migrate(json);

        Assert.False(settings.GetComponentLayout("volume").Enabled);
        Assert.False(settings.GetComponentLayout("counter").Enabled);
        Assert.False(settings.GetComponentLayout("reminderPanel").Enabled);
        Assert.False(settings.GetComponentLayout("alertDetail").Enabled);
        Assert.False(settings.GetComponentLayout("textMerge").Enabled);
        Assert.False(settings.GetComponentLayout("earthquake").Enabled);
        Assert.True(settings.ShowDecibelMeter);
        Assert.True(settings.ShowNoisyCounter);
        Assert.True(settings.ShowReminderPanel);
        Assert.True(settings.ShowAlertsReminder);
        Assert.True(settings.ShowTextReminder);
        Assert.True(settings.ShowEarthquakeReminder);
        Assert.Equal(1, settings.ComponentVisibilityMigrationVersion);

        var snapshot = Serialize(settings);
        Assert.False(new SettingsMigrationPipeline().Run(settings, true).Changed);
        Assert.Equal(snapshot, Serialize(settings));
    }

    [Fact]
    public void ComponentDefaultsFixtureFixesLegacyOffsetsAndDisablesOverlappingWidgets()
    {
        const string json = """
            {
              "schemaVersion": 0,
              "clockSplitMigrationVersion": 1,
              "stickerFontMigrationVersion": 1,
              "componentVisibilityMigrationVersion": 1,
              "backgroundDimMigrationVersion": 2,
              "stickerMigrationVersion": 1,
              "componentDefaultsMigrationVersion": 0,
              "clockPositionPercent": 30,
              "componentLayouts": {
                "clockHour": { "scale": 1, "offsetX": 13, "offsetY": -5 },
                "clockMinute": { "scale": 1, "offsetX": 0, "offsetY": 15 },
                "clockSecond": { "scale": 0.2, "offsetX": -13, "offsetY": 30 },
                "date": { "offsetX": -41 },
                "weather": { "enabled": true },
                "image": { "enabled": true }
              }
            }
            """;

        var settings = Migrate(json);

        var hour = settings.GetComponentLayout("clockHour");
        Assert.Equal(0, hour.OffsetX);
        Assert.Equal(0, hour.OffsetY);
        Assert.Equal(0, settings.GetComponentLayout("clockMinute").OffsetY);
        var second = settings.GetComponentLayout("clockSecond");
        Assert.Equal(1, second.Scale);
        Assert.Equal(0, second.OffsetX);
        Assert.Equal(0, second.OffsetY);
        Assert.Equal(0, settings.GetComponentLayout("date").OffsetX);
        Assert.Equal(50, settings.ClockPositionPercent);
        Assert.False(settings.GetComponentLayout("weather").Enabled);
        Assert.False(settings.GetComponentLayout("rainMerge").Enabled);
        Assert.False(settings.ComponentLayouts.ContainsKey(ComponentIds.LegacyImage));
        Assert.Equal(3, settings.ComponentDefaultsMigrationVersion);

        var snapshot = Serialize(settings);
        Assert.False(new SettingsMigrationPipeline().Run(settings, true).Changed);
        Assert.Equal(snapshot, Serialize(settings));
    }

    [Fact]
    public void BackgroundDimFixtureMovesLegacyDimToBaseLayerAndClearsIt()
    {
        const string json = """
            {
              "schemaVersion": 0,
              "clockSplitMigrationVersion": 1,
              "stickerFontMigrationVersion": 1,
              "componentVisibilityMigrationVersion": 1,
              "componentDefaultsMigrationVersion": 3,
              "backgroundDimMigrationVersion": 1,
              "stickerMigrationVersion": 1,
              "backgroundDim": -30,
              "currentScreenDim": -30,
              "baseLayer": { "brightness": -46.83544303797469 }
            }
            """;

        var settings = Migrate(json);

        Assert.Equal(0, settings.BackgroundDim);
        Assert.Equal(0, settings.CurrentScreenDim);
        Assert.Equal(0, settings.BaseLayer!.Brightness);
        Assert.Equal(2, settings.BackgroundDimMigrationVersion);

        var snapshot = Serialize(settings);
        Assert.False(new SettingsMigrationPipeline().Run(settings, true).Changed);
        Assert.Equal(snapshot, Serialize(settings));
    }

    [Fact]
    public void StickerFontFixtureClearsLegacyFontOverrides()
    {
        const string json = """
            {
              "schemaVersion": 0,
              "clockSplitMigrationVersion": 1,
              "stickerFontMigrationVersion": 0,
              "componentVisibilityMigrationVersion": 1,
              "componentDefaultsMigrationVersion": 3,
              "backgroundDimMigrationVersion": 2,
              "stickerMigrationVersion": 1,
              "componentLayouts": {
                "image:abc": {
                  "fontFamily": "Legacy",
                  "fontSize": 28,
                  "fontWeight": 700,
                  "textMaterial": 2
                }
              }
            }
            """;

        var settings = Migrate(json);

        var layout = settings.GetComponentLayout("image:abc");
        Assert.Equal("", layout.FontFamily);
        Assert.Equal(0, layout.FontSize);
        Assert.Equal(0, layout.FontWeight);
        Assert.Equal(0, layout.TextMaterial);

        var snapshot = Serialize(settings);
        Assert.False(new SettingsMigrationPipeline().Run(settings, true).Changed);
        Assert.Equal(snapshot, Serialize(settings));
    }

    [Fact]
    public void StickerAndLegacyBackgroundFixtureMigratesCustomImageAndTheme()
    {
        const string json = """
            {
              "schemaVersion": 0,
              "clockSplitMigrationVersion": 1,
              "stickerFontMigrationVersion": 1,
              "componentVisibilityMigrationVersion": 1,
              "componentDefaultsMigrationVersion": 3,
              "backgroundDimMigrationVersion": 2,
              "stickerMigrationVersion": 0,
              "customImageFile": "legacy.png",
              "customImageStretch": 2,
              "backgroundImageFile": "wallpaper.png",
              "appliedPaletteVariant": -1
            }
            """;

        var settings = Migrate(json);

        var instance = Assert.Single(settings.ImageInstances);
        Assert.Equal("legacy.png", instance.File);
        Assert.Equal(2, instance.Stretch);
        Assert.Equal("", settings.CustomImageFile);
        Assert.Equal(0, settings.CustomImageStretch);
        Assert.Equal(1, settings.StickerMigrationVersion);
        Assert.Equal((int)BackgroundKind.CustomImage, settings.BackgroundKind);
        Assert.True(settings.ComponentLayouts.ContainsKey(instance.ComponentId));
        Assert.Equal(ClockTheme.VariantDark, settings.AppliedPaletteVariant);
    }

    [Fact]
    public void LoadCorruptSettingsBacksUpFileAndRecoversDefaults()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-migrate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.json");
            const string corrupt = "{ definitely not json";
            File.WriteAllText(path, corrupt);

            var outcome = SettingsService.Load(path);

            Assert.True(outcome.WasRecovered);
            Assert.Equal(SettingsMigrationPipeline.CurrentSchemaVersion, outcome.Settings.SchemaVersion);
            Assert.Equal("大屏时钟", outcome.Settings.WindowTitle);
            Assert.NotNull(outcome.BackupPath);
            Assert.Equal(corrupt, File.ReadAllText(outcome.BackupPath!));
            Assert.Equal(corrupt, File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LoadOldSettingsBacksUpOriginalPreservesUnknownFieldsAndDoesNotRemigrate()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-migrate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.json");
            const string json = """
                {
                  "windowTitle": "legacy",
                  "schemaVersion": 0,
                  "futureFlag": { "enabled": true, "count": 3 }
                }
                """;
            File.WriteAllText(path, json);

            var outcome = SettingsService.Load(path);

            Assert.True(outcome.WasMigrated);
            Assert.Equal(SettingsMigrationPipeline.CurrentSchemaVersion, outcome.Settings.SchemaVersion);
            Assert.Equal("legacy", outcome.Settings.WindowTitle);
            Assert.NotNull(outcome.BackupPath);
            Assert.Equal(json, File.ReadAllText(outcome.BackupPath!));
            Assert.NotNull(outcome.Settings.AdditionalData);
            Assert.True(outcome.Settings.AdditionalData!.ContainsKey("futureFlag"));
            Assert.True(outcome.Settings.ComponentLayouts.ContainsKey("date"));

            var serialized = Serialize(outcome.Settings);
            using (var document = JsonDocument.Parse(serialized))
                Assert.Equal(3, document.RootElement.GetProperty("futureFlag").GetProperty("count").GetInt32());

            File.WriteAllText(path, serialized);
            var reloaded = SettingsService.Load(path);
            Assert.False(reloaded.WasMigrated);
            Assert.Equal(SettingsMigrationPipeline.CurrentSchemaVersion, reloaded.Settings.SchemaVersion);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void GetComponentLayoutDoesNotMutateCollection()
    {
        var settings = new PluginSettings();

        var layout = settings.GetComponentLayout("date");

        Assert.True(layout.OffsetY > 0);
        Assert.Empty(settings.ComponentLayouts);
        Assert.False(settings.ComponentLayouts.ContainsKey("date"));

        var added = settings.GetOrAddComponentLayout("date");
        Assert.Same(added, settings.GetComponentLayout("date"));
        Assert.Single(settings.ComponentLayouts);
    }
}
