using System.IO.Compression;
using System.Text;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public static class PresetArchive
{
    public const string PresetsFolderName = "presets";
    public const string DocumentEntryName = "preset.toml";
    public const string FilesEntryPrefix = "files/";

    public static string GetPresetsFolder(string configFolder)
        => Path.Combine(configFolder, PresetsFolderName);

    public static string GetExportPath(string configFolder, string? presetName)
    {
        var folder = GetPresetsFolder(configFolder);
        return Path.Combine(folder, SafeFileName(presetName) + ".zip");
    }

    public static IReadOnlyList<string> CollectReferencedFiles(PluginSettings settings)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddFile(files, settings.BackgroundImageFile);
        if (settings.BaseLayer is { } baseLayer)
        {
            AddFile(files, baseLayer.ImageFile);
            AddFile(files, baseLayer.TextureFile);
        }

        foreach (var instance in settings.ImageInstances)
            AddFile(files, instance.File);

        return files.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IReadOnlyList<string> CollectReferencedFiles(SettingsPreset preset)
        => PresetStore.Restore(preset.Content) is { } settings
            ? CollectReferencedFiles(settings)
            : Array.Empty<string>();

    public static string Export(string configFolder, SettingsPreset preset)
    {
        if (string.IsNullOrWhiteSpace(configFolder))
            throw new InvalidOperationException("插件配置目录不可用");

        var folder = GetPresetsFolder(configFolder);
        Directory.CreateDirectory(folder);

        var path = GetExportPath(configFolder, preset.Name);
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Encoding.UTF8))
            {
                WriteText(archive, DocumentEntryName, PresetStore.ExportDocument(preset));

                foreach (var file in CollectReferencedFiles(preset))
                {
                    var source = Path.Combine(configFolder, file);
                    if (!File.Exists(source)) continue;
                    var entry = archive.CreateEntry(FilesEntryPrefix + file, CompressionLevel.Optimal);
                    using var input = File.OpenRead(source);
                    using var output = entry.Open();
                    input.CopyTo(output);
                }
            }

            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
            return path;
        }
        catch
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
                // 临时文件可能仍被占用，清理失败不影响主异常抛出。
            }

            throw;
        }
    }

    public static IReadOnlyList<SettingsPreset> Import(string archivePath, string configFolder)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            return Array.Empty<SettingsPreset>();
        if (string.IsNullOrWhiteSpace(configFolder))
            throw new InvalidOperationException("插件配置目录不可用");

        Directory.CreateDirectory(configFolder);

        using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        var documentEntry = archive.Entries.FirstOrDefault(entry =>
                                 string.Equals(entry.FullName, DocumentEntryName, StringComparison.OrdinalIgnoreCase))
                             ?? archive.Entries.FirstOrDefault(entry =>
                                 string.Equals(Path.GetFileName(entry.FullName), DocumentEntryName,
                                     StringComparison.OrdinalIgnoreCase));
        if (documentEntry is null) return Array.Empty<SettingsPreset>();

        string documentText;
        using (var reader = new StreamReader(documentEntry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            documentText = reader.ReadToEnd();

        var presets = PresetStore.Import(documentText, Path.GetFileNameWithoutExtension(archivePath));
        if (presets.Count == 0) return presets;

        var renameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var normalized = entry.FullName.Replace('\\', '/');
            if (!normalized.StartsWith(FilesEntryPrefix, StringComparison.OrdinalIgnoreCase)) continue;

            var fileName = Path.GetFileName(normalized);
            if (string.IsNullOrWhiteSpace(fileName)) continue;
            var finalName = ExtractEntry(configFolder, fileName, entry);
            if (!string.IsNullOrWhiteSpace(finalName)
                && !string.Equals(finalName, fileName, StringComparison.OrdinalIgnoreCase))
                renameMap[fileName] = finalName;
        }

        if (renameMap.Count > 0)
        {
            foreach (var preset in presets)
                RewriteFileReferences(preset, renameMap);
        }

        return presets;
    }

    private static void RewriteFileReferences(SettingsPreset preset, IReadOnlyDictionary<string, string> renameMap)
    {
        if (PresetStore.Restore(preset.Content) is not { } snapshot) return;
        var changed = false;

        if (!string.IsNullOrWhiteSpace(snapshot.BackgroundImageFile)
            && renameMap.TryGetValue(snapshot.BackgroundImageFile, out var background))
        {
            snapshot.BackgroundImageFile = background;
            changed = true;
        }

        if (snapshot.BaseLayer is { } baseLayer)
        {
            if (!string.IsNullOrWhiteSpace(baseLayer.ImageFile)
                && renameMap.TryGetValue(baseLayer.ImageFile, out var baseImage))
            {
                baseLayer.ImageFile = baseImage;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(baseLayer.TextureFile)
                && renameMap.TryGetValue(baseLayer.TextureFile, out var texture))
            {
                baseLayer.TextureFile = texture;
                changed = true;
            }
        }

        foreach (var instance in snapshot.ImageInstances)
        {
            if (string.IsNullOrWhiteSpace(instance.File)) continue;
            if (!renameMap.TryGetValue(instance.File, out var image)) continue;
            instance.File = image;
            changed = true;
        }

        if (changed)
            preset.Content = SettingsToml.Serialize(snapshot, includePresets: false);
    }

    private static string ExtractEntry(string configFolder, string fileName, ZipArchiveEntry entry)
    {
        var safeName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeName)) return "";

        var target = Path.Combine(configFolder, safeName);
        if (!File.Exists(target))
        {
            CopyEntry(entry, target);
            return safeName;
        }

        var temp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            CopyEntry(entry, temp);
            if (FilesEqual(target, temp))
            {
                File.Delete(temp);
                return safeName;
            }

            var stem = Path.GetFileNameWithoutExtension(safeName);
            var extension = Path.GetExtension(safeName);
            var stamp = DateTime.Now.ToString("yyyyMMddHHmmssfff");
            var unique = stem + "-" + stamp + extension;
            var counter = 1;
            while (File.Exists(Path.Combine(configFolder, unique)))
                unique = stem + "-" + stamp + "-" + counter++ + extension;

            File.Move(temp, Path.Combine(configFolder, unique));
            return unique;
        }
        catch
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
                // 临时文件可能仍被占用，清理失败不影响主异常抛出。
            }

            throw;
        }
    }

    private static void CopyEntry(ZipArchiveEntry entry, string targetPath)
    {
        using var input = entry.Open();
        using var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
            FileOptions.SequentialScan);
        input.CopyTo(output);
    }

    private static bool FilesEqual(string leftPath, string rightPath)
    {
        var left = new FileInfo(leftPath);
        var right = new FileInfo(rightPath);
        if (left.Length != right.Length) return false;

        using var a = File.OpenRead(leftPath);
        using var b = File.OpenRead(rightPath);
        var bufferA = new byte[81920];
        var bufferB = new byte[81920];
        while (true)
        {
            var readA = a.Read(bufferA, 0, bufferA.Length);
            var readB = b.Read(bufferB, 0, bufferB.Length);
            if (readA != readB) return false;
            if (readA == 0) return true;
            if (!bufferA.AsSpan(0, readA).SequenceEqual(bufferB.AsSpan(0, readB))) return false;
        }
    }

    private static void WriteText(ZipArchive archive, string entryName, string text)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var output = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(text);
        output.Write(bytes, 0, bytes.Length);
    }

    private static void AddFile(ISet<string> files, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return;
        var trimmed = fileName.Trim();
        if (!string.Equals(Path.GetFileName(trimmed), trimmed, StringComparison.Ordinal)) return;
        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return;
        files.Add(trimmed);
    }

    private static string SafeFileName(string? name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var text = new string((string.IsNullOrWhiteSpace(name) ? "预设" : name.Trim())
            .Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(text) ? "预设" : text;
    }
}
