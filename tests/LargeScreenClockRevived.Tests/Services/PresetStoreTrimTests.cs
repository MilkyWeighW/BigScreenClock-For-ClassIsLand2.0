using System.Text.Json;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class PresetStoreTrimTests
{
    [Fact]
    public void TrimInflatedPresetsRemovesInvalidItemsAndStripsNestedPresets()
    {
        var normal = new SettingsPreset
        {
            Name = "normal",
            Json = "{\"windowTitle\":\"ok\"}",
        };
        var blank = new SettingsPreset { Name = "blank", Json = "   " };
        var nested = new SettingsPreset
        {
            Name = "nested",
            Json = "{\"windowTitle\":\"nested\",\"presets\":[{\"name\":\"nested\"}]}",
        };
        var malformedWithMarker = new SettingsPreset
        {
            Name = "malformed",
            Json = "{\"presets\": [",
        };
        var oversized = new SettingsPreset
        {
            Name = "oversized",
            Json = "{\"windowTitle\":\"" + new string('x', 100) + "\"}",
        };
        var settings = new PluginSettings();
        settings.Presets.Add(normal);
        settings.Presets.Add(blank);
        settings.Presets.Add(nested);
        settings.Presets.Add(malformedWithMarker);
        settings.Presets.Add(oversized);

        var touched = PresetStore.TrimInflatedPresets(settings, maxBytes: 64);

        Assert.Equal(4, touched);
        Assert.Equal(2, settings.Presets.Count);
        Assert.Same(normal, settings.Presets[0]);
        Assert.Same(nested, settings.Presets[1]);
        Assert.DoesNotContain("\n", nested.Json);
        using var document = JsonDocument.Parse(nested.Json);
        Assert.Equal("nested", document.RootElement.GetProperty("windowTitle").GetString());
        Assert.False(document.RootElement.TryGetProperty("presets", out _));
    }

    [Fact]
    public void TrimInflatedPresetsLeavesSmallCleanPresetUntouched()
    {
        var preset = new SettingsPreset
        {
            Name = "normal",
            Json = "{\"windowTitle\":\"ok\"}",
        };
        var settings = new PluginSettings();
        settings.Presets.Add(preset);

        var touched = PresetStore.TrimInflatedPresets(settings);

        Assert.Equal(0, touched);
        Assert.Same(preset, Assert.Single(settings.Presets));
        Assert.Equal("{\"windowTitle\":\"ok\"}", preset.Json);
    }
}
