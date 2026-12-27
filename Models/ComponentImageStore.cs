using System.IO;

namespace LargeScreenClockRevived.Models;

public static class ComponentImageStore
{

    private const string BaseName = "component-image";

    public static string? ResolvePath(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;

        var folder = Plugin.ConfigFolder;
        if (string.IsNullOrWhiteSpace(folder)) return null;

        var path = Path.Combine(folder, fileName);
        return File.Exists(path) ? path : null;
    }

    public static void Replace(string sourcePath, PluginSettings settings)
    {
        var folder = Plugin.ConfigFolder;
        if (string.IsNullOrWhiteSpace(folder)) throw new InvalidOperationException("插件配置目录不可用");

        Directory.CreateDirectory(folder);

        if (ImageHeader.ReadSize(sourcePath) is null)
        {
            throw new InvalidOperationException(
                "仅支持 PNG / JPEG / BMP / GIF / WebP。");
        }

        var name = BaseName + "-" + DateTime.Now.ToString("yyyyMMddHHmmssfff")
                   + Path.GetExtension(sourcePath).ToLowerInvariant();
        var target = Path.Combine(folder, name);
        var temp = target + ".tmp";

        try
        {
            File.Copy(sourcePath, temp, overwrite: true);
            if (File.Exists(target)) File.Delete(target);
            File.Move(temp, target);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }

        settings.CustomImageFile = name;
        RemoveExisting(exceptName: name);
    }

    public static void Clear(PluginSettings settings)
    {
        RemoveExisting();
        settings.CustomImageFile = "";
    }

    private static void RemoveExisting(string? exceptName = null)
    {
        var folder = Plugin.ConfigFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;

        foreach (var file in Directory.GetFiles(folder, BaseName + "*"))
        {
            var name = Path.GetFileName(file);
            if (!name.StartsWith(BaseName + ".", StringComparison.OrdinalIgnoreCase) &&
                !name.StartsWith(BaseName + "-", StringComparison.OrdinalIgnoreCase)) continue;

            if (name.StartsWith(BaseName + "-sticker-", StringComparison.OrdinalIgnoreCase)) continue;

            if (exceptName is not null && string.Equals(name, exceptName, StringComparison.OrdinalIgnoreCase))
                continue;

            try { File.Delete(file); }
            catch { }
        }
    }

    public static void ReplaceForInstance(string sourcePath, ImageInstance instance, PluginSettings settings)
    {
        ArgumentNullException.ThrowIfNull(instance);

        var name = ImportForInstance(sourcePath);
        var previous = instance.File;
        instance.File = name;
        CleanupReplacedFile(previous, instance, settings);
    }

    public static string ImportForInstance(string sourcePath)
    {
        var folder = Plugin.ConfigFolder;
        if (string.IsNullOrWhiteSpace(folder)) throw new InvalidOperationException("插件配置目录不可用");

        Directory.CreateDirectory(folder);

        if (ImageHeader.ReadSize(sourcePath) is null)
        {
            throw new InvalidOperationException(
                "仅支持 PNG / JPEG / BMP / GIF / WebP。");
        }

        var name = BaseName + "-sticker-" + DateTime.Now.ToString("yyyyMMddHHmmssfff")
                           + Path.GetExtension(sourcePath).ToLowerInvariant();
        var target = Path.Combine(folder, name);
        var temp = target + ".tmp";

        try
        {
            File.Copy(sourcePath, temp, overwrite: true);
            if (File.Exists(target)) File.Delete(target);
            File.Move(temp, target);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }

        return name;
    }

    public static void CleanupReplacedFile(string? previous, ImageInstance instance, PluginSettings settings)
    {
        if (string.IsNullOrWhiteSpace(previous)) return;
        if (string.Equals(previous, instance.File, StringComparison.OrdinalIgnoreCase)) return;

        try
        {
            if (!AnyInstanceUses(settings, previous, except: instance)) DeleteFile(previous);
        }
        catch
        {

        }
    }

    public static void ClearForInstance(ImageInstance instance, PluginSettings settings)
    {
        ArgumentNullException.ThrowIfNull(instance);

        var previous = instance.File;
        instance.File = "";

        if (!string.IsNullOrWhiteSpace(previous) && !AnyInstanceUses(settings, previous, except: instance))
            DeleteFile(previous);
    }

    public static void DeleteFile(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return;

        var folder = Plugin.ConfigFolder;
        if (string.IsNullOrWhiteSpace(folder)) return;

        try { File.Delete(Path.Combine(folder, fileName)); }
        catch { }
    }

    public static void PruneUnusedInstanceFiles(PluginSettings settings)
    {
        var folder = Plugin.ConfigFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var instance in settings.ImageInstances)
        {
            if (!string.IsNullOrWhiteSpace(instance.File)) used.Add(instance.File);
        }

        foreach (var file in Directory.GetFiles(folder, BaseName + "-sticker-*"))
        {
            var name = Path.GetFileName(file);
            if (used.Contains(name)) continue;
            try { File.Delete(file); }
            catch { }
        }
    }

    private static bool AnyInstanceUses(PluginSettings settings, string fileName, ImageInstance except)
    {
        foreach (var instance in settings.ImageInstances)
        {
            if (ReferenceEquals(instance, except)) continue;
            if (string.Equals(instance.File, fileName, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
