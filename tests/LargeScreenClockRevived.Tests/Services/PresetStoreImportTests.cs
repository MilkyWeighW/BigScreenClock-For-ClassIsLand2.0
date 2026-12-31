using System.Text.Json;
using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class PresetStoreImportTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("[]")]
    public void ImportReturnsEmptyForUnusableInput(string? json)
    {
        Assert.Empty(PresetStore.Import(json));
    }

    [Fact]
    public void ImportRawSettingsUsesFallbackAndStripsNestedPresets()
    {
        const string json = """
            {
              "windowTitle": "raw",
              "presets": {"stale": true},
              "Presets": {"stale": true}
            }
            """;

        var preset = Assert.Single(PresetStore.Import(json, "  fallback name  "));

        Assert.Equal("fallback name", preset.Name);
        Assert.NotEmpty(preset.CreatedAt);
        Assert.DoesNotContain("\n", preset.Json);
        using var document = JsonDocument.Parse(preset.Json);
        var root = document.RootElement;
        Assert.Equal("raw", root.GetProperty("windowTitle").GetString());
        Assert.False(root.TryGetProperty("presets", out _));
        Assert.False(root.TryGetProperty("Presets", out _));
    }

    [Fact]
    public void ImportFallbackNameDefaultsAndTruncatesToSixtyCharacters()
    {
        var defaultName = Assert.Single(PresetStore.Import("{\"windowTitle\":\"a\"}", "   "));
        Assert.Equal("\u5BFC\u5165\u9884\u8BBE", defaultName.Name);

        var longName = new string('x', 70);
        var truncated = Assert.Single(PresetStore.Import("{\"windowTitle\":\"b\"}", "  " + longName + "  "));
        Assert.Equal(new string('x', 60), truncated.Name);
    }

    [Fact]
    public void ImportTrimsLeadingByteOrderMark()
    {
        var preset = Assert.Single(PresetStore.Import("\uFEFF{\"windowTitle\":\"bom\"}", "bom"));

        Assert.Equal("bom", preset.Name);
        using var document = JsonDocument.Parse(preset.Json);
        Assert.Equal("bom", document.RootElement.GetProperty("windowTitle").GetString());
    }

    [Fact]
    public void ImportArrayNumbersFallbackNamesAndSkipsInvalidItems()
    {
        const string json = """
            [
              {"settings": {"windowTitle": "first"}},
              {"settings": {"windowTitle": "second"}},
              {"name": "broken", "settings": []}
            ]
            """;

        var imported = PresetStore.Import(json, "class");

        Assert.Equal(2, imported.Count);
        Assert.Equal("class 1", imported[0].Name);
        Assert.Equal("class 2", imported[1].Name);
    }

    [Fact]
    public void ImportWrapperArrayNumbersFallbackNames()
    {
        const string json = """
            {
              "format": "LargeScreenClockRevived.Preset",
              "presets": [
                {"settings": {"windowTitle": "first"}},
                {"settings": {"windowTitle": "second"}}
              ]
            }
            """;

        var imported = PresetStore.Import(json, "batch");

        Assert.Equal(2, imported.Count);
        Assert.Equal("batch 1", imported[0].Name);
        Assert.Equal("batch 2", imported[1].Name);
    }

    [Fact]
    public void ImportReadsLegacyJsonStringAndDropsPresets()
    {
        const string json = """
            {
              "name": "legacy",
              "createdAt": "2025-01-02T03:04:05",
              "json": "{\"windowTitle\":\"legacy title\",\"presets\":[1]}"
            }
            """;

        var preset = Assert.Single(PresetStore.Import(json));

        Assert.Equal("legacy", preset.Name);
        Assert.Equal("2025-01-02T03:04:05", preset.CreatedAt);
        using var document = JsonDocument.Parse(preset.Json);
        Assert.Equal("legacy title", document.RootElement.GetProperty("windowTitle").GetString());
        Assert.False(document.RootElement.TryGetProperty("presets", out _));
    }

    [Fact]
    public void ImportReadsNestedPresetObject()
    {
        const string json = """
            {
              "preset": {
                "name": "nested",
                "settings": {"windowTitle": "nested title"}
              }
            }
            """;

        var preset = Assert.Single(PresetStore.Import(json, "outer"));

        Assert.Equal("nested", preset.Name);
        using var document = JsonDocument.Parse(preset.Json);
        Assert.Equal("nested title", document.RootElement.GetProperty("windowTitle").GetString());
    }

    [Fact]
    public void ImportParsesSettingsWhenItIsAJsonString()
    {
        const string json = """
            {
              "name": "string settings",
              "settings": "{\"windowTitle\":\"string title\"}"
            }
            """;

        var preset = Assert.Single(PresetStore.Import(json));

        Assert.Equal("string settings", preset.Name);
        using var document = JsonDocument.Parse(preset.Json);
        Assert.Equal("string title", document.RootElement.GetProperty("windowTitle").GetString());
    }

    [Fact]
    public void ImportPreservesExplicitNameAndCreatedAtFromExportWrapper()
    {
        const string json = """
            {
              "format": "LargeScreenClockRevived.Preset",
              "version": 1,
              "name": "  named  ",
              "createdAt": "2026-01-02T03:04:05",
              "settings": {"windowTitle": "wrapped"}
            }
            """;

        var preset = Assert.Single(PresetStore.Import(json, "fallback"));

        Assert.Equal("named", preset.Name);
        Assert.Equal("2026-01-02T03:04:05", preset.CreatedAt);
        using var document = JsonDocument.Parse(preset.Json);
        Assert.Equal("wrapped", document.RootElement.GetProperty("windowTitle").GetString());
    }
}
