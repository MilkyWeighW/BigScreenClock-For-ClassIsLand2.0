using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using ClassIsland.Shared.Helpers;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public static class SettingsStore
{

    private const int CoalesceDelayMs = 10;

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

    private static readonly SemaphoreSlim SaveGate = new(1, 1);

    private static readonly object StateGate = new();

    private static string? _pendingPath;
    private static PluginSettings? _pendingSettings;
    private static long _pendingVersion;

    public static PluginSettings? LoadSync(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    var settings = JsonSerializer.Deserialize<PluginSettings>(json, ReadOptions);
                    if (settings is not null) return settings;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsStore] 按新格式读取设置失败，回退 ConfigureFileHelper：{ex.Message}");
        }

        try
        {
            return ConfigureFileHelper.LoadConfig<PluginSettings>(path);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsStore] 回退读取设置失败：{ex.Message}");
            return null;
        }
    }

    public static async Task<PluginSettings?> LoadAsync(string path)
    {
        try
        {

            await Task.Delay(CoalesceDelayMs).ConfigureAwait(false);
            return await Task.Run(() => LoadSync(path)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsStore] 读取设置失败：{ex.Message}");
            return null;
        }
    }

    public static async Task SaveAsync(string path, PluginSettings settings)
    {
        lock (StateGate)
        {
            _pendingPath = path;
            _pendingSettings = settings;
            _pendingVersion++;
        }

        await SaveGate.WaitAsync().ConfigureAwait(false);

        try
        {
            var failedRounds = 0;
            while (true)
            {
                await Task.Delay(CoalesceDelayMs).ConfigureAwait(false);

                string? targetPath;
                PluginSettings? targetSettings;
                long version;
                lock (StateGate)
                {
                    targetPath = _pendingPath;
                    targetSettings = _pendingSettings;
                    version = _pendingVersion;
                }

                if (targetPath is null || targetSettings is null) return;

                var retryLater = false;
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        await Task.Run(() => WriteNow(targetPath, targetSettings)).ConfigureAwait(false);
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (attempt >= 2)
                        {
                            Debug.WriteLine($"[SettingsStore] 保存设置失败（本轮已重试）：{ex.Message}");
                            retryLater = true;
                            break;
                        }

                        await Task.Delay(CoalesceDelayMs).ConfigureAwait(false);
                    }
                }

                if (retryLater)
                {
                    if (++failedRounds >= 5)
                    {
                        Debug.WriteLine("[SettingsStore] 连续多轮保存失败，放弃本次写盘（下次设置变更会再触发）");
                        return;
                    }

                    await Task.Delay(200).ConfigureAwait(false);
                    continue;
                }

                lock (StateGate)
                {

                    if (version == _pendingVersion) return;
                }
            }
        }
        finally
        {
            SaveGate.Release();
        }
    }

    public static bool SaveNow(string path, PluginSettings settings)
    {

        var acquired = false;
        try
        {
            acquired = SaveGate.Wait(TimeSpan.FromSeconds(2));
            if (!acquired)
            {
                Debug.WriteLine("[SettingsStore] 同步保存等待写盘锁超时，跳过本次退出前刷盘");
                return false;
            }

            WriteNow(path, settings);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsStore] 同步保存设置失败：{ex.Message}");
            return false;
        }
        finally
        {
            if (acquired) SaveGate.Release();
        }
    }

    private static void WriteNow(string path, PluginSettings settings)
    {
        var dir = Path.GetDirectoryName(path);
        if (dir != null) Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(settings, WriteOptions);

        var tempPath = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(false));

            if (File.Exists(path))
                File.Replace(tempPath, path, null);
            else
                File.Move(tempPath, path);
        }
        catch
        {

            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }
}
