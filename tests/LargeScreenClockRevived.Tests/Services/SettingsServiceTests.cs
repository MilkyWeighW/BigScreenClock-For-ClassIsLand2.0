using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class SettingsServiceTests
{
    private static (SettingsService Service, PluginSettings Settings, Func<int> SaveRequests, Func<int> Notifications) CreateService()
    {
        var settings = new PluginSettings();
        SettingsLayoutNormalizer.Normalize(settings);
        var saves = 0;
        var notifications = 0;
        settings.PropertyChanged += (_, _) => notifications++;
        var service = new SettingsService(
            "memory.json",
            settings,
            persistence: null,
            requestSave: () => Interlocked.Increment(ref saves));
        return (service, settings, () => Volatile.Read(ref saves), () => Volatile.Read(ref notifications));
    }

    [Fact]
    public void DefaultSettingsUseNonOverlappingComponentOffsetsAndBlackTintOverlay()
    {
        var settings = new PluginSettings();
        SettingsLayoutNormalizer.Normalize(settings);

        Assert.Equal(-15, settings.GetComponentLayout("clockHour").OffsetY);
        Assert.Equal(-15, settings.GetComponentLayout("clockMinute").OffsetY);
        Assert.Equal(-15, settings.GetComponentLayout("clockSecond").OffsetY);
        Assert.Equal(-15, settings.GetComponentLayout("clockMs").OffsetY);
        Assert.Equal(78, settings.GetComponentLayout("date").OffsetY);
        Assert.Equal(6, settings.GetComponentLayout("alertDetail").OffsetY);
        Assert.Equal(0.71, settings.GetComponentLayout("volume").Scale);
        Assert.Equal(-38, settings.GetComponentLayout("weekCourses").OffsetX);
        Assert.Equal(10, settings.GetComponentLayout("weekCourses").OffsetY);
        Assert.Equal(-20, settings.BackgroundDim);
        Assert.Equal("", settings.BaseLayer.TintColor);
        Assert.Equal(0, settings.BaseLayer.TintStrength);
        Assert.Equal(0, settings.GlassMaterialBrightness);
        settings.GlassMaterialBrightness = -10;
        Assert.Equal(0, settings.GlassMaterialBrightness);
        settings.GlassMaterialBrightness = 150;
        Assert.Equal(100, settings.GlassMaterialBrightness);
        Assert.True(settings.ShowClockColon);
        Assert.Equal(180, settings.GetComponentLayout("clockHour").FontSize);
        Assert.Equal(20, settings.GetComponentLayout("counter").FontSize);
        var volume = settings.GetComponentLayout("volume");
        Assert.Equal(28, volume.VolumeBarWidthPercent);
        volume.VolumeBarWidthPercent = 1;
        Assert.Equal(10, volume.VolumeBarWidthPercent);
        volume.VolumeBarWidthPercent = 999;
        Assert.Equal(100, volume.VolumeBarWidthPercent);
        var date = settings.GetComponentLayout("date");
        date.ColorOverlayOpacity = -5;
        Assert.Equal(0, date.ColorOverlayOpacity);
        date.ColorOverlayOpacity = 150;
        Assert.Equal(100, date.ColorOverlayOpacity);
    }

    [Fact]
    public void NormalizeLimitsGlassMaterialToClockComponents()
    {
        var settings = new PluginSettings();
        SettingsLayoutNormalizer.Normalize(settings);
        settings.GetComponentLayout("clockHour").TextMaterial = ComponentLayout.TextMaterialGlass;
        settings.GetComponentLayout("date").TextMaterial = ComponentLayout.TextMaterialGlass;

        SettingsLayoutNormalizer.Normalize(settings);

        Assert.Equal(ComponentLayout.TextMaterialGlass, settings.GetComponentLayout("clockHour").TextMaterial);
        Assert.Equal(ComponentLayout.TextMaterialNone, settings.GetComponentLayout("date").TextMaterial);
    }

    [Fact]
    public void DefaultCustomTextIncludesHitokotoVariablesAndAutoWrap()
    {
        var settings = new PluginSettings();
        var text = settings.AddTextInstance();
        var layout = settings.GetComponentLayout(text.ComponentId);

        Assert.True(layout.AutoWrap);
        Assert.Contains("{hitokoto}", layout.TextContent);
        Assert.Contains("{hitokoto_from}", layout.TextContent);
        Assert.Contains("{date} {time}", layout.TextContent);
    }

    [Fact]
    public void HitokotoRefreshMinutesDefaultsAndClamps()
    {
        var settings = new PluginSettings();
        Assert.Equal(10, settings.HitokotoRefreshMinutes);
        settings.HitokotoRefreshMinutes = 0;
        Assert.Equal(1, settings.HitokotoRefreshMinutes);
        settings.HitokotoRefreshMinutes = 5000;
        Assert.Equal(120, settings.HitokotoRefreshMinutes);
    }

    [Fact]
    public void TryUpdateCommitsAtomicallyWithOneNotificationAndOneSaveRequest()
    {
        var (service, settings, saves, notifications) = CreateService();

        var success = service.TryUpdate(staged =>
        {
            staged.WindowTitle = "batch";
            staged.BackgroundColor = "#112233";
            staged.ShowDecibelMeter = false;
            staged.BaseLayer.TintColor = "#AABBCC";
        }, out var error);

        Assert.True(success, error);
        Assert.Equal("batch", settings.WindowTitle);
        Assert.Equal("#112233", settings.BackgroundColor);
        Assert.False(settings.ShowDecibelMeter);
        Assert.Equal("#AABBCC", settings.BaseLayer.TintColor);
        Assert.Equal(1, saves());
        Assert.Equal(1, notifications());
    }

    [Fact]
    public void TextInstancesAreIndependentComponentsClonedThroughTransactions()
    {
        var (service, settings, saves, notifications) = CreateService();
        var first = settings.AddTextInstance();
        var second = settings.AddTextInstance();

        Assert.NotEqual(first.ComponentId, second.ComponentId);
        Assert.True(settings.ComponentLayouts.ContainsKey(first.ComponentId));
        Assert.True(settings.ComponentLayouts.ContainsKey(second.ComponentId));
        Assert.Equal("自定义文本\n{date} {time}\n{hitokoto}\n{hitokoto_from}", settings.GetComponentLayout(first.ComponentId).TextContent);
        var savesBefore = saves();
        var notificationsBefore = notifications();

        var success = service.TryUpdate(staged =>
        {
            var layout = staged.GetComponentLayout(second.ComponentId);
            layout.TextContent = "第二段";
            layout.TextAlignment = 2;
        }, out var error);

        Assert.True(success, error);
        Assert.Equal("第二段", settings.GetComponentLayout(second.ComponentId).TextContent);
        Assert.Equal(2, settings.GetComponentLayout(second.ComponentId).TextAlignment);
        Assert.NotEqual("第二段", settings.GetComponentLayout(first.ComponentId).TextContent);
        Assert.Equal(savesBefore + 1, saves());
        Assert.Equal(notificationsBefore + 1, notifications());

        var clone = SettingsMapper.Clone(settings);
        Assert.Equal(2, clone.TextInstances.Count);
        Assert.NotSame(settings.TextInstances[0], clone.TextInstances[0]);
        Assert.NotSame(settings.GetComponentLayout(first.ComponentId), clone.GetComponentLayout(first.ComponentId));

        var toRemove = settings.TextInstances[0];
        settings.RemoveTextInstance(toRemove);
        Assert.Single(settings.TextInstances);
        Assert.False(settings.ComponentLayouts.ContainsKey(toRemove.ComponentId));
    }

    [Fact]
    public void TryUpdateFailureLeavesOriginalUntouchedAndDoesNotNotifyOrSave()
    {
        var (service, settings, saves, notifications) = CreateService();
        settings.WindowTitle = "before";
        var baselineSaves = saves();
        var baselineNotifications = notifications();

        var success = service.TryUpdate(staged =>
        {
            staged.WindowTitle = "after";
            staged.ComponentLayouts[""] = new ComponentLayout();
        }, out var error);

        Assert.False(success);
        Assert.NotNull(error);
        Assert.Equal("before", settings.WindowTitle);
        Assert.False(settings.ComponentLayouts.ContainsKey(""));
        Assert.Equal(baselineSaves, saves());
        Assert.Equal(baselineNotifications, notifications());
    }

    [Fact]
    public void TryApplyPresetFailureLeavesOriginalUntouched()
    {
        var (service, settings, saves, notifications) = CreateService();
        settings.WindowTitle = "keep";
        var baselineSaves = saves();
        var baselineNotifications = notifications();

        var success = service.TryApplyPreset(new SettingsPreset { Name = "bad", Content = "broken = [" }, out var error);

        Assert.False(success);
        Assert.NotNull(error);
        Assert.Equal("keep", settings.WindowTitle);
        Assert.Equal(baselineSaves, saves());
        Assert.Equal(baselineNotifications, notifications());
    }

    [Fact]
    public void TryApplyPresetAppliesExplicitMappingAndPreservesPresetsAndSystemFields()
    {
        var (service, settings, saves, notifications) = CreateService();
        settings.Presets.Add(new SettingsPreset { Name = "existing", Content = "" });
        var source = new PluginSettings
        {
            WindowTitle = "preset title",
            ShowDecibelMeter = false,
            DecibelNoisyThreshold = 0.09,
            BackgroundKind = (int)BackgroundKind.Wallpaper,
            WallpaperBlurRadius = 36,
            BackgroundDim = -12,
            GlobalFontFamily = "Segoe UI",
        };
        SettingsLayoutNormalizer.Normalize(source);
        source.GetComponentLayout("clockHour").FontSize = 222;
        source.GetComponentLayout("date").ColorOverlay = "#AABBCC";
        source.GetComponentLayout("date").ColorOverlayOpacity = 40;
        source.BaseLayer.TintColor = "#123456";
        source.ImageInstances.Add(new ImageInstance { File = "a.png", Stretch = 1 });
        source.MonitoredCameras.Add("camera-1");
        source.ComponentLayouts["date"].OffsetY = 12;
        var sourceColors = new ThemeColorSet { Background = "#010203", Font = "#FEFEFE" };
        source.LightColors = sourceColors;
        var preset = new SettingsPreset { Name = "full", Content = PresetStore.Capture(source) };
        var baselineSaves = saves();
        var baselineNotifications = notifications();

        var success = service.TryApplyPreset(preset, out var error);

        Assert.True(success, error);
        Assert.Equal("preset title", settings.WindowTitle);
        Assert.False(settings.ShowDecibelMeter);
        Assert.Equal(0.09, settings.DecibelNoisyThreshold);
        Assert.Equal((int)BackgroundKind.Wallpaper, settings.BackgroundKind);
        Assert.Equal(36, settings.WallpaperBlurRadius);
        Assert.Equal(-12, settings.BackgroundDim);
        Assert.Equal("Segoe UI", settings.GlobalFontFamily);
        Assert.Equal(222, settings.GetComponentLayout("clockHour").FontSize);
        Assert.Equal("#AABBCC", settings.GetComponentLayout("date").ColorOverlay);
        Assert.Equal(40, settings.GetComponentLayout("date").ColorOverlayOpacity);
        Assert.Equal("#123456", settings.BaseLayer.TintColor);
        Assert.Equal("#010203", settings.LightColors.Background);
        Assert.Equal("a.png", Assert.Single(settings.ImageInstances).File);
        Assert.Equal("camera-1", Assert.Single(settings.MonitoredCameras));
        Assert.Equal(12, settings.GetComponentLayout("date").OffsetY);
        Assert.Equal(0.015, settings.DecibelGoodThreshold);
        Assert.Single(settings.Presets);
        Assert.Equal("existing", settings.Presets[0].Name);
        Assert.Equal(baselineSaves + 1, saves());
        Assert.Equal(baselineNotifications + 1, notifications());
    }

    [Fact]
    public void TryResetRestoresDefaultsPreservesPresetsAndClearsUnknownFields()
    {
        var (service, settings, saves, notifications) = CreateService();
        settings.WindowTitle = "changed";
        settings.ShowDecibelMeter = false;
        settings.GlobalFontFamily = "Custom";
        settings.Presets.Add(new SettingsPreset { Name = "keep", Content = "" });
        var baselineSaves = saves();
        var baselineNotifications = notifications();

        var success = service.TryReset(out var error);

        Assert.True(success, error);
        Assert.Equal("大屏时钟", settings.WindowTitle);
        Assert.True(settings.ShowDecibelMeter);
        Assert.Equal("", settings.GlobalFontFamily);
        Assert.Single(settings.Presets);
        Assert.Equal("keep", settings.Presets[0].Name);
        Assert.True(settings.ComponentLayouts.ContainsKey("clockHour"));
        Assert.Equal(baselineSaves + 1, saves());
        Assert.Equal(baselineNotifications + 1, notifications());
    }

    [Fact]
    public void LoadCorruptSettingsResetsToDefaults()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.toml");
            File.WriteAllText(path, "windowTitle = [ definitely broken");

            var outcome = SettingsService.Load(path);

            Assert.True(outcome.WasReset);
            Assert.Equal("大屏时钟", outcome.Settings.WindowTitle);
            Assert.True(outcome.Settings.ShowDecibelMeter);
            Assert.True(outcome.Settings.ComponentLayouts.ContainsKey("clockHour"));
            Assert.True(outcome.Settings.ComponentLayouts.ContainsKey("weekCourses"));
            Assert.Equal(ComponentLayout.DefaultCourseDays,
                outcome.Settings.GetComponentLayout("weekCourses").CourseDays);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LoadValidSettingsDoesNotRunLegacyMigrations()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.toml");
            File.WriteAllText(path, """
                windowTitle = "legacy"

                [componentLayouts.clock]
                scale = 0.5
                offsetX = 12
                enabled = true
                """);

            var outcome = SettingsService.Load(path);

            Assert.False(outcome.WasReset);
            Assert.Equal("legacy", outcome.Settings.WindowTitle);
            Assert.True(outcome.Settings.ComponentLayouts.ContainsKey("clock"));
            Assert.True(outcome.Settings.ComponentLayouts.ContainsKey("clockHour"));
            Assert.Equal(0, outcome.Settings.GetComponentLayout("clockHour").OffsetX);
            Assert.Equal(0.5, outcome.Settings.GetComponentLayout("clock").Scale);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LoadRestoresPreviousPaletteWhenThemeFollowingMatchesLightPalette()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.toml");
            var settings = new PluginSettings();
            settings.DarkColors.Background = "#101010";
            settings.DarkColors.Font = "#f0f0f0";
            settings.BackgroundColor = settings.LightColors.Background;
            settings.ProgressColor = settings.LightColors.Progress;
            settings.AppliedPaletteVariant = ClockTheme.VariantLight;
            File.WriteAllBytes(path, SettingsStore.Serialize(settings));

            var outcome = SettingsService.Load(path);

            Assert.False(outcome.WasReset);
            Assert.True(outcome.NeedsSave);
            Assert.Equal(ClockTheme.VariantDark, outcome.Settings.AppliedPaletteVariant);
            Assert.Equal("#101010", outcome.Settings.BackgroundColor);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PresetServiceSavesAppliesAndDeletesWithSingleTransactions()
    {
        var (service, settings, saves, notifications) = CreateService();
        var presets = new PresetService(service);

        Assert.True(presets.TrySaveCurrent("Lesson", out var created, out var error), error);
        Assert.NotNull(created);
        Assert.Single(settings.Presets);
        Assert.Equal(1, saves());
        Assert.Equal(1, notifications());

        settings.WindowTitle = "changed";
        var changedSaves = saves();
        var changedNotifications = notifications();
        Assert.True(presets.TryApply(created, out error), error);
        Assert.Equal("大屏时钟", settings.WindowTitle);
        Assert.Equal(changedSaves + 1, saves());
        Assert.Equal(changedNotifications + 1, notifications());

        Assert.True(presets.TryDelete(settings.Presets[0], out error), error);
        Assert.Empty(settings.Presets);
        Assert.Equal(changedSaves + 2, saves());
        Assert.Equal(changedNotifications + 2, notifications());
    }
}
