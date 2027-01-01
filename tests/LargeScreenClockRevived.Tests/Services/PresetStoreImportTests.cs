using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class PresetStoreImportTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("windowTitle = [")]
    [InlineData("not toml")]
    [InlineData("42")]
    [InlineData("[]")]
    public void ImportReturnsEmptyForUnusableInput(string? toml)
    {
        Assert.Empty(PresetStore.Import(toml));
    }

    [Fact]
    public void ImportRawSettingsUsesFallbackAndKeepsOnlySettings()
    {
        const string toml = """
            windowTitle = "raw"
            showDecibelMeter = false
            """;

        var preset = Assert.Single(PresetStore.Import(toml, "  fallback name  "));

        Assert.Equal("fallback name", preset.Name);
        Assert.NotEmpty(preset.CreatedAt);
        var restored = PresetStore.Restore(preset.Content);
        Assert.NotNull(restored);
        Assert.Equal("raw", restored.WindowTitle);
        Assert.False(restored.ShowDecibelMeter);
        Assert.Empty(restored.Presets);
    }

    [Fact]
    public void ImportFallbackNameDefaultsAndTruncatesToSixtyCharacters()
    {
        var defaultName = Assert.Single(PresetStore.Import("windowTitle = \"a\"", "   "));
        Assert.Equal("\u5BFC\u5165\u9884\u8BBE", defaultName.Name);

        var longName = new string('x', 70);
        var truncated = Assert.Single(PresetStore.Import("windowTitle = \"b\"", "  " + longName + "  "));
        Assert.Equal(new string('x', 60), truncated.Name);
    }

    [Fact]
    public void ImportTrimsLeadingByteOrderMark()
    {
        var preset = Assert.Single(PresetStore.Import("\uFEFFwindowTitle = \"bom\"", "bom"));

        Assert.Equal("bom", preset.Name);
        Assert.Equal("bom", PresetStore.Restore(preset.Content)!.WindowTitle);
    }

    [Fact]
    public void ImportPresetsArrayNumbersFallbackNamesAndSkipsInvalidItems()
    {
        const string toml = """
            [[presets]]
            [presets.settings]
            windowTitle = "first"

            [[presets]]
            [presets.settings]
            windowTitle = "second"

            [[presets]]
            name = 123
            """;

        var imported = PresetStore.Import(toml, "class");

        Assert.Equal(2, imported.Count);
        Assert.Equal("class 1", imported[0].Name);
        Assert.Equal("class 2", imported[1].Name);
        Assert.Equal("first", PresetStore.Restore(imported[0].Content)!.WindowTitle);
        Assert.Equal("second", PresetStore.Restore(imported[1].Content)!.WindowTitle);
    }

    [Fact]
    public void ImportPreservesExplicitNameAndCreatedAtFromExportWrapper()
    {
        const string toml = """
            format = "LargeScreenClockRevived.Preset"
            version = 1
            name = "  named  "
            createdAt = "2026-01-02T03:04:05"

            [settings]
            windowTitle = "wrapped"
            """;

        var preset = Assert.Single(PresetStore.Import(toml, "fallback"));

        Assert.Equal("named", preset.Name);
        Assert.Equal("2026-01-02T03:04:05", preset.CreatedAt);
        Assert.Equal("wrapped", PresetStore.Restore(preset.Content)!.WindowTitle);
    }

    [Fact]
    public void ImportReadsNestedPresetObject()
    {
        const string toml = """
            [preset]
            name = "nested"

            [preset.settings]
            windowTitle = "nested title"
            """;

        var preset = Assert.Single(PresetStore.Import(toml, "outer"));

        Assert.Equal("nested", preset.Name);
        Assert.Equal("nested title", PresetStore.Restore(preset.Content)!.WindowTitle);
    }

    [Fact]
    public void ImportParsesSettingsWhenItIsATomlString()
    {
        const string toml = """
            name = "string settings"
            settings = "windowTitle = \"string title\""
            """;

        var preset = Assert.Single(PresetStore.Import(toml));

        Assert.Equal("string settings", preset.Name);
        Assert.Equal("string title", PresetStore.Restore(preset.Content)!.WindowTitle);
    }
}
