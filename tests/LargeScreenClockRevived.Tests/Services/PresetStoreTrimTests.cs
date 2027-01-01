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
            Content = "windowTitle = \"ok\"",
        };
        var blank = new SettingsPreset { Name = "blank", Content = "   " };
        var nested = new SettingsPreset
        {
            Name = "nested",
            Content = "windowTitle = \"nested\"\n\n[[presets]]\nname = \"nested\"\n",
        };
        var malformed = new SettingsPreset
        {
            Name = "malformed",
            Content = "windowTitle = [",
        };
        var oversized = new SettingsPreset
        {
            Name = "oversized",
            Content = "windowTitle = \"" + new string('x', 100) + "\"",
        };
        var settings = new PluginSettings();
        settings.Presets.Add(normal);
        settings.Presets.Add(blank);
        settings.Presets.Add(nested);
        settings.Presets.Add(malformed);
        settings.Presets.Add(oversized);

        var touched = PresetStore.TrimInflatedPresets(settings, maxBytes: 64);

        Assert.Equal(4, touched);
        Assert.Equal(2, settings.Presets.Count);
        Assert.Same(normal, settings.Presets[0]);
        Assert.Same(nested, settings.Presets[1]);
        Assert.DoesNotContain("[[presets]]", nested.Content);
        var restored = PresetStore.Restore(nested.Content);
        Assert.NotNull(restored);
        Assert.Equal("nested", restored.WindowTitle);
    }

    [Fact]
    public void TrimInflatedPresetsLeavesSmallCleanPresetUntouched()
    {
        var preset = new SettingsPreset
        {
            Name = "normal",
            Content = "windowTitle = \"ok\"",
        };
        var settings = new PluginSettings();
        settings.Presets.Add(preset);

        var touched = PresetStore.TrimInflatedPresets(settings);

        Assert.Equal(0, touched);
        Assert.Same(preset, Assert.Single(settings.Presets));
        Assert.Equal("windowTitle = \"ok\"", preset.Content);
    }
}
