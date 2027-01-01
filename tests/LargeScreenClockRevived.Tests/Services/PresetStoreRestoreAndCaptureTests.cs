using System.Globalization;
using System.Text.Json;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class PresetStoreRestoreAndCaptureTests
{
    [Fact]
    public void RestoreEmptyJsonUsesProductionDefaults()
    {
        var settings = PresetStore.Restore("{}");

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
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("42")]
    public void RestoreReturnsNullForUnusableJson(string? json)
    {
        Assert.Null(PresetStore.Restore(json));
    }

    [Fact]
    public void RestoreIsCaseInsensitiveAndKeepsDefaultsForMissingFields()
    {
        const string json = """
            {
              "DECIBELNOISYTHRESHOLD": 0.09,
              "showDecibelMeter": false,
              "windowTitle": "custom",
              "unknownFutureField": 123
            }
            """;

        var settings = PresetStore.Restore(json);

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
        settings.Presets.Add(new SettingsPreset { Name = "nested", Json = "{}" });

        var json = PresetStore.Capture(settings);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.False(root.TryGetProperty("presets", out _));
        Assert.False(root.TryGetProperty("Presets", out _));
        Assert.Equal("captured", root.GetProperty("windowTitle").GetString());
        Assert.False(root.GetProperty("showDecibelMeter").GetBoolean());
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
        source.Presets.Add(new SettingsPreset { Name = "nested", Json = "{}" });
        var captured = PresetStore.Capture(source);
        var exported = PresetStore.Export(new SettingsPreset
        {
            Name = "  lesson preset  ",
            Json = captured,
            CreatedAt = "2026-12-31T12:34:56",
        });

        using (var document = JsonDocument.Parse(exported))
        {
            var root = document.RootElement;
            Assert.Equal("LargeScreenClockRevived.Preset", root.GetProperty("format").GetString());
            Assert.Equal(1, root.GetProperty("version").GetInt32());
            Assert.Equal("lesson preset", root.GetProperty("name").GetString());
            Assert.Equal("2026-12-31T12:34:56", root.GetProperty("createdAt").GetString());
            var settings = root.GetProperty("settings");
            Assert.Equal("captured", settings.GetProperty("windowTitle").GetString());
            Assert.False(settings.TryGetProperty("presets", out _));
        }

        var imported = PresetStore.Import(exported, "fallback");
        var preset = Assert.Single(imported);

        Assert.Equal("lesson preset", preset.Name);
        Assert.Equal("2026-12-31T12:34:56", preset.CreatedAt);

        var restored = PresetStore.Restore(preset.Json);
        Assert.NotNull(restored);
        Assert.Equal("captured", restored.WindowTitle);
        Assert.Equal(0.09, restored.DecibelNoisyThreshold);
        Assert.False(restored.ShowDecibelMeter);
        Assert.Empty(restored.Presets);
    }

    [Fact]
    public void ExportUsesDefaultsForBlankMetadataAndMalformedSettings()
    {
        var exported = PresetStore.Export(new SettingsPreset
        {
            Name = "   ",
            Json = "{broken",
            CreatedAt = "   ",
        });

        using var document = JsonDocument.Parse(exported);
        var root = document.RootElement;
        var createdAt = root.GetProperty("createdAt").GetString() ?? "";

        Assert.Equal("\u9884\u8BBE", root.GetProperty("name").GetString());
        Assert.NotEmpty(createdAt);
        Assert.True(DateTime.TryParseExact(
            createdAt,
            "s",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out _));
        Assert.Equal(JsonValueKind.Object, root.GetProperty("settings").ValueKind);
        Assert.Empty(root.GetProperty("settings").EnumerateObject());
    }
}
