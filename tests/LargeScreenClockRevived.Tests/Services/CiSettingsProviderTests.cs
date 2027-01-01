using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class CiSettingsProviderTests
{
    [Fact]
    public async Task ReadsCiSettingsProfileAndFontFromResolvedRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "lscr-ci-" + Guid.NewGuid().ToString("N"));
        var pluginConfig = Path.Combine(root, "Plugins", "com.test.clock", "Config");
        var ciConfig = Path.Combine(root, "Config");
        var profiles = Path.Combine(root, "Profiles");
        Directory.CreateDirectory(pluginConfig);
        Directory.CreateDirectory(ciConfig);
        Directory.CreateDirectory(profiles);

        try
        {
            var settingsJson = """
                {
                  "SelectedProfile": "Class A",
                  "TimeOffsetSeconds": 12,
                  "MainWindowFont": "Consolas, SimSun"
                }
                """;
            const string profileJson = """{ "Name": "Class A" }""";
            await File.WriteAllTextAsync(Path.Combine(ciConfig, "Settings.json"), settingsJson);
            await File.WriteAllTextAsync(Path.Combine(profiles, "Class A.json"), profileJson);

            var provider = new CiSettingsProvider(pluginConfig);

            Assert.Equal(settingsJson, await provider.ReadRawSettingsJsonAsync());
            Assert.Equal(profileJson, await provider.ReadProfileJsonAsync("Class A"));
            Assert.Equal("Consolas, Microsoft YaHei UI, SimHei", await provider.ReadMainWindowFontAsync());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolveRootReturnsNullWithoutPluginConfigFolder()
    {
        Assert.Null(CiDataLocator.ResolveRoot(null));
        Assert.Null(CiDataLocator.ResolveRoot(""));
        Assert.Null(CiDataLocator.ResolveRoot("   "));
    }

    [Fact]
    public void FindProfileFilePrefersDefaultThenNewest()
    {
        var root = Path.Combine(Path.GetTempPath(), "lscr-profile-" + Guid.NewGuid().ToString("N"));
        var profiles = Path.Combine(root, "Profiles");
        Directory.CreateDirectory(profiles);

        try
        {
            File.WriteAllText(Path.Combine(profiles, "Other.json"), "{}");
            File.WriteAllText(Path.Combine(profiles, "Default.json"), "{}");
            File.SetLastWriteTimeUtc(Path.Combine(profiles, "Other.json"), DateTime.UtcNow.AddDays(1));

            Assert.EndsWith("Default.json", CiDataLocator.FindProfileFile(root, null));
            Assert.EndsWith("Other.json", CiDataLocator.FindProfileFile(root, "Other"));
            Assert.EndsWith("Other.json", CiDataLocator.FindProfileFile(root, "Other.json"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
