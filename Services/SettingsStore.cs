using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public static class SettingsStore
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static PluginSettings? Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<PluginSettings>(json, ReadOptions); }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsStore] 解析设置 JSON 失败：{ex.Message}");
            return null;
        }
    }

    public static byte[] Serialize(PluginSettings settings)
        => JsonSerializer.SerializeToUtf8Bytes(settings, WriteOptions);

    public static void WriteAtomic(string path, ReadOnlyMemory<byte> content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var stream = new FileStream(
                       tempPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       4096,
                       FileOptions.WriteThrough))
            {
                stream.Write(content.Span);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
                File.Replace(tempPath, path, null);
            else
                File.Move(tempPath, path);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch (Exception cleanupError)
            {
                Debug.WriteLine($"[SettingsStore] 清理临时设置文件失败：{cleanupError.Message}");
            }

            throw;
        }
    }

    public static Task WriteAtomicAsync(
        string path,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken = default)
        => Task.Run(() => WriteAtomic(path, content), cancellationToken);
}
