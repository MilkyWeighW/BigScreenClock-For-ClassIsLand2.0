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
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 清理临时副本失败无碍：原异常继续向上抛出，残留的 .tmp 文件不影响导入结果 */ }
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
            /* 旧贴图文件可能仍被渲染占用，清理失败只会在配置目录残留文件，不影响新图的加载显示 */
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
        catch { /* 文件可能已被删除或正被占用，残留文件可由"清理未引用贴图"功能再次处理 */ }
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
            catch
            {
                /* 个别贴图可能正被大屏渲染占用，删除失败留待下次启动时再次清理 */
            }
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
