using System.IO.Compression;
using System.Text;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using Tomlyn;
using Tomlyn.Model;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class PresetArchiveTests
{
    private static string CreateTempDirectory(string prefix)
    {
        var directory = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    [Fact]
    public void ExportWritesPresetArchiveWithReferencedFilesToPresetsFolder()
    {
        var config = CreateTempDirectory("lscr-preset-export-");
        try
        {
            File.WriteAllBytes(Path.Combine(config, "sticker-a.png"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(config, "background-a.png"), new byte[] { 5, 6, 7 });

            var settings = new PluginSettings { WindowTitle = "preset window" };
            settings.AddImageInstance("sticker-a.png").Name = "班徽";
            settings.BackgroundImageFile = "background-a.png";
            var preset = new SettingsPreset
            {
                Name = "测试预设",
                Content = PresetStore.Capture(settings),
                CreatedAt = "2026-05-06T07:08:09",
            };

            var path = PresetArchive.Export(config, preset);

            Assert.Equal(Path.Combine(config, "presets", "测试预设.zip"), path);
            Assert.True(File.Exists(path));

            using var archive = ZipFile.OpenRead(path);
            var names = archive.Entries.Select(entry => entry.FullName).ToList();
            Assert.Contains("preset.toml", names);
            Assert.Contains("files/sticker-a.png", names);
            Assert.Contains("files/background-a.png", names);

            var documentEntry = archive.GetEntry("preset.toml")!;
            string document;
            using (var reader = new StreamReader(documentEntry.Open(), Encoding.UTF8))
                document = reader.ReadToEnd();

            var root = Toml.ToModel(document);
            Assert.Equal("LargeScreenClockRevived.Preset", root["format"]);
            Assert.Equal("测试预设", root["name"]);
            Assert.Equal("2026-05-06T07:08:09", root["createdAt"]);
            var settingsTable = Assert.IsType<TomlTable>(root["settings"]);
            Assert.Equal("preset window", settingsTable["windowTitle"]);

            var sticker = archive.GetEntry("files/sticker-a.png")!;
            using var stream = sticker.Open();
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, ReadAll(stream));
        }
        finally
        {
            Directory.Delete(config, recursive: true);
        }
    }

    [Fact]
    public void ImportExtractsReferencedFilesAndRestoresSettings()
    {
        var sourceConfig = CreateTempDirectory("lscr-preset-source-");
        var targetConfig = CreateTempDirectory("lscr-preset-target-");
        try
        {
            File.WriteAllBytes(Path.Combine(sourceConfig, "sticker-a.png"), new byte[] { 9, 8, 7 });
            var settings = new PluginSettings { WindowTitle = "imported window" };
            settings.AddImageInstance("sticker-a.png").Name = "班徽";
            settings.AddTextInstance().Name = "欢迎语";
            var preset = new SettingsPreset
            {
                Name = "Portable",
                Content = PresetStore.Capture(settings),
                CreatedAt = "2026-05-06T07:08:09",
            };
            var archivePath = PresetArchive.Export(sourceConfig, preset);

            var imported = Assert.Single(PresetArchive.Import(archivePath, targetConfig));

            Assert.Equal("Portable", imported.Name);
            Assert.True(File.Exists(Path.Combine(targetConfig, "sticker-a.png")));
            Assert.Equal(new byte[] { 9, 8, 7 }, File.ReadAllBytes(Path.Combine(targetConfig, "sticker-a.png")));

            var restored = PresetStore.Restore(imported.Content);
            Assert.NotNull(restored);
            Assert.Equal("imported window", restored.WindowTitle);
            var image = Assert.Single(restored.ImageInstances);
            Assert.Equal("sticker-a.png", image.File);
            Assert.Equal("班徽", image.Name);
            Assert.Equal("欢迎语", Assert.Single(restored.TextInstances).Name);
        }
        finally
        {
            Directory.Delete(sourceConfig, recursive: true);
            Directory.Delete(targetConfig, recursive: true);
        }
    }

    [Fact]
    public void ImportRenamesConflictingFilesAndRewritesReferences()
    {
        var sourceConfig = CreateTempDirectory("lscr-preset-source-");
        var targetConfig = CreateTempDirectory("lscr-preset-target-");
        try
        {
            File.WriteAllBytes(Path.Combine(sourceConfig, "sticker-a.png"), new byte[] { 1, 1, 1 });
            File.WriteAllBytes(Path.Combine(targetConfig, "sticker-a.png"), new byte[] { 2, 2, 2, 2 });

            var settings = new PluginSettings { WindowTitle = "conflict" };
            settings.AddImageInstance("sticker-a.png");
            var archivePath = PresetArchive.Export(sourceConfig, new SettingsPreset
            {
                Name = "Conflict",
                Content = PresetStore.Capture(settings),
            });

            var imported = Assert.Single(PresetArchive.Import(archivePath, targetConfig));

            var restored = PresetStore.Restore(imported.Content)!;
            var image = Assert.Single(restored.ImageInstances);
            Assert.NotEqual("sticker-a.png", image.File);
            Assert.True(File.Exists(Path.Combine(targetConfig, image.File)));
            Assert.Equal(new byte[] { 1, 1, 1 }, File.ReadAllBytes(Path.Combine(targetConfig, image.File)));
            Assert.Equal(new byte[] { 2, 2, 2, 2 }, File.ReadAllBytes(Path.Combine(targetConfig, "sticker-a.png")));
        }
        finally
        {
            Directory.Delete(sourceConfig, recursive: true);
            Directory.Delete(targetConfig, recursive: true);
        }
    }

    [Fact]
    public void ImportReturnsEmptyForMissingOrUnrelatedArchive()
    {
        var config = CreateTempDirectory("lscr-preset-empty-");
        try
        {
            Assert.Empty(PresetArchive.Import(Path.Combine(config, "missing.zip"), config));

            var unrelated = Path.Combine(config, "other.zip");
            using (var archive = ZipFile.Open(unrelated, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("readme.txt");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("nothing");
            }

            Assert.Empty(PresetArchive.Import(unrelated, config));
        }
        finally
        {
            Directory.Delete(config, recursive: true);
        }
    }
}
