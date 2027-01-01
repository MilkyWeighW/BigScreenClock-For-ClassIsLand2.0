using System.Globalization;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using Tomlyn;
using Tomlyn.Model;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class PresetStoreRestoreAndCaptureTests
{
    [Fact]
    public void RestoreKeepsDefaultsForMissingFields()
    {
        var settings = PresetStore.Restore("showDecibelMeter = true");

        Assert.NotNull(settings);
        Assert.Equal(0.005, settings.DecibelQuietThreshold);
        Assert.Equal(0.015, settings.DecibelGoodThreshold);
        Assert.Equal(0.04, settings.DecibelNormalThreshold);
        Assert.Equal(0.08, settings.DecibelNoisyThreshold);
        Assert.True(settings.ShowDecibelMeter);
        Assert.True(settings.ShowBellTime);
        Assert.True(settings.ShowNoisyCounter);
        Assert.True(settings.SkipFirst3Min);
        Assert.Equal(3, settings.SkipFirstMinutes);
        Assert.Equal(1.0, settings.NoisySustainSeconds);
        Assert.Equal(5.0, settings.FallWindowSeconds);
        Assert.Equal(0.2, settings.SamplingIntervalSeconds);
        Assert.Equal(180, settings.ClockFontSize);
        Assert.Equal(20, settings.CountFontSize);
        Assert.Equal(50.0, settings.ClockPositionPercent);
        Assert.Equal(80.0, settings.VolumePositionPercent);
        Assert.Equal(PluginSettings.DefaultHitokotoApiUrl, settings.HitokotoApiUrl);
        Assert.Equal(" \u00B7 ", settings.HitokotoSeparator);
        Assert.Equal(48, settings.HitokotoMaxLength);
        Assert.Equal(10, settings.HitokotoRefreshMinutes);
        Assert.Equal(PluginSettings.DefaultAnimationSpeed, settings.AnimationSpeed);
        Assert.Equal("#000000", settings.BackgroundColor);
        Assert.Equal("#ffffff", settings.FontColor);
        Assert.Equal("\u5927\u5C4F\u65F6\u949F", settings.WindowTitle);
        Assert.Equal(ClockTheme.VariantDark, settings.AppliedPaletteVariant);
        Assert.True(settings.BackgroundSectionExpanded);
        Assert.Equal((int)BackgroundKind.CurrentScreen, settings.BackgroundKind);
        Assert.Equal(1.24, settings.CurrentScreenZoom);
        Assert.Equal(1.15, settings.WallpaperZoom);
        Assert.Equal(24, settings.WallpaperBlurRadius);
        Assert.Empty(settings.Presets);
        Assert.Empty(settings.ComponentLayouts);
        Assert.Empty(settings.TextInstances);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("windowTitle = [")]
    [InlineData("not toml")]
    [InlineData("42")]
    [InlineData("[]")]
    public void RestoreReturnsNullForUnusableToml(string? toml)
    {
        Assert.Null(PresetStore.Restore(toml));
    }

    [Fact]
    public void RestoreKeepsDefaultsForMissingFieldsAndIgnoresUnknownFields()
    {
        const string toml = """
            decibelNoisyThreshold = 0.09
            showDecibelMeter = false
            windowTitle = "custom"
            unknownFutureField = 123
            """;

        var settings = PresetStore.Restore(toml);

        Assert.NotNull(settings);
        Assert.Equal(0.09, settings.DecibelNoisyThreshold);
        Assert.Equal(0.005, settings.DecibelQuietThreshold);
        Assert.False(settings.ShowDecibelMeter);
        Assert.Equal("custom", settings.WindowTitle);
    }

    [Fact]
    public void CaptureOmitsPresetsAndUsesCamelCase()
    {
        var settings = new PluginSettings
        {
            WindowTitle = "captured",
            ShowDecibelMeter = false,
        };
        settings.Presets.Add(new SettingsPreset { Name = "nested", Content = "" });

        var toml = PresetStore.Capture(settings);
        var root = Toml.ToModel(toml);

        Assert.False(root.ContainsKey("presets"));
        Assert.False(root.ContainsKey("Presets"));
        Assert.Equal("captured", root["windowTitle"]);
        Assert.Equal(false, root["showDecibelMeter"]);
    }

    [Fact]
    public void CaptureExportImportRoundTripsSettingsWithoutPresets()
    {
        var source = new PluginSettings
        {
            WindowTitle = "captured",
            DecibelNoisyThreshold = 0.09,
            ShowDecibelMeter = false,
        };
        source.Presets.Add(new SettingsPreset { Name = "nested", Content = "" });
        var captured = PresetStore.Capture(source);
        var exported = PresetStore.ExportDocument(new SettingsPreset
        {
            Name = "  lesson preset  ",
            Content = captured,
            CreatedAt = "2026-12-31T12:34:56",
        });

        var root = Toml.ToModel(exported);
        Assert.Equal("LargeScreenClockRevived.Preset", root["format"]);
        Assert.Equal(1L, root["version"]);
        Assert.Equal("lesson preset", root["name"]);
        Assert.Equal("2026-12-31T12:34:56", root["createdAt"]);
        var settings = Assert.IsType<TomlTable>(root["settings"]);
        Assert.Equal("captured", settings["windowTitle"]);
        Assert.False(settings.ContainsKey("presets"));

        var imported = PresetStore.Import(exported, "fallback");
        var preset = Assert.Single(imported);

        Assert.Equal("lesson preset", preset.Name);
        Assert.Equal("2026-12-31T12:34:56", preset.CreatedAt);

        var restored = PresetStore.Restore(preset.Content);
        Assert.NotNull(restored);
        Assert.Equal("captured", restored.WindowTitle);
        Assert.Equal(0.09, restored.DecibelNoisyThreshold);
        Assert.False(restored.ShowDecibelMeter);
        Assert.Empty(restored.Presets);
    }

    [Fact]
    public void ExportUsesDefaultsForBlankMetadataAndMalformedSettings()
    {
        var exported = PresetStore.ExportDocument(new SettingsPreset
        {
            Name = "   ",
            Content = "windowTitle = [",
            CreatedAt = "   ",
        });

        var root = Toml.ToModel(exported);
        var createdAt = root["createdAt"] as string ?? "";

        Assert.Equal("\u9884\u8BBE", root["name"]);
        Assert.NotEmpty(createdAt);
        Assert.True(DateTime.TryParseExact(
            createdAt,
            "s",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out _));
        var settings = Assert.IsType<TomlTable>(root["settings"]);
        Assert.Empty(settings);
    }
}
