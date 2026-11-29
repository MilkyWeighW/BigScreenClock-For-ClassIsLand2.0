using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using ClassIsland.Shared.Helpers;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

/// <summary>
/// 设置文件的同步/异步读写。
///
/// 为什么自己序列化（1.4.10）：原来整份交给 <see cref="ConfigureFileHelper"/>，落盘是紧凑的
/// 单行 JSON、字段名还是 PascalCase，用户想手改或排查时一行几百 KB 根本没法看。
/// 现在统一按「缩进 + camelCase + 不写 null」写，读的时候大小写不敏感 —— 1.4.0 及以前
/// ConfigureFileHelper 写出的老配置照样读得回来。
///
/// 为什么要有异步入口：<see cref="PluginSettings"/> 的任何属性变更都会触发保存，而保存原来发生在
/// 调用线程（设置页里就是 UI 线程）上——「序列化整份配置 + 写盘」几十毫秒，拖一下颜色滑块/字号
/// 就能感到卡顿。这里把 IO 挪到线程池，并且先等 10ms 再动手：拖滑块这种连续变更只会落最后一份，
/// 中间那些根本不会开始写。
///
/// 关于启动时的同步加载：<see cref="Plugin.Initialize"/> 那一次必须同步读盘，因为宿主 Initialize
/// 返回前就得拿到 Settings（DI 单例、设置页、组件默认值都直接读它），异步加载会让这些路径读到 null。
/// 启动走 <see cref="LoadSync"/>，会话内的保存仍走 <see cref="SaveAsync"/>。
///
/// 失败策略：一律只写 Debug 日志，绝不抛——保存失败不该把大屏或设置页带崩。
/// </summary>
public static class SettingsStore
{
    /// <summary>落盘前的合并窗口（毫秒）：这段时间内又来了新状态，就直接写新的那份。</summary>
    private const int CoalesceDelayMs = 10;

    /// <summary>
    /// 写盘用的 JSON 规则：缩进 + camelCase + 不写 null。
    ///
    /// 不加任何转换器：转换器可能改变值的语义（比如把颜色/枚举换个写法），配置是跨版本读的，
    /// 语义必须和 <see cref="PluginSettings"/> 里声明的类型严格一致。
    /// <see cref="JavaScriptEncoder"/> 不是转换器，只决定非 ASCII 字符怎么写：不放开的话
    /// 课程名「晚自习」这类中文会被写成 \uXXXX，设置文件又变回不可读了。
    /// 字典键（组件 id / 贴纸 id）不受 PropertyNamingPolicy 影响——只有 DictionaryKeyPolicy
    /// 才会改键，这里故意不设。
    /// </summary>
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    /// <summary>读盘用的 JSON 规则：大小写不敏感，兼容老配置的 PascalCase 字段名。</summary>
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>同一时刻只允许一个写盘循环；后来者只更新「最新状态」然后返回。</summary>
    private static readonly SemaphoreSlim SaveGate = new(1, 1);

    /// <summary>保护「最新要写的那份状态」与版本号（UI 线程写、线程池读）。</summary>
    private static readonly object StateGate = new();

    private static string? _pendingPath;
    private static PluginSettings? _pendingSettings;
    private static long _pendingVersion;

    /// <summary>
    /// 同步读取配置。<see cref="Plugin.Initialize"/> 启动时用它（宿主 Initialize 返回前必须拿到 Settings）。
    ///
    /// 读取顺序：先按本类的 JSON 规则读（新格式，大小写不敏感）；文件不存在 / 内容损坏 / IO 失败
    /// 时回退 <see cref="ConfigureFileHelper.LoadConfig{T}"/>（兜住历史脏数据与未知格式），
    /// 再失败返回 null 交给调用方决定。
    /// </summary>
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

    /// <summary>
    /// 异步读取配置，内部就是在线程池上跑 <see cref="LoadSync"/>。
    /// <paramref name="path"/> 不存在/内容损坏/IO 失败时返回 null，由调用方自行回退。
    /// </summary>
    public static async Task<PluginSettings?> LoadAsync(string path)
    {
        try
        {
            // 先让出 10ms：调用方往往紧接着还要读别的文件，没必要两处 IO 抢同一时刻
            await Task.Delay(CoalesceDelayMs).ConfigureAwait(false);
            return await Task.Run(() => LoadSync(path)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsStore] 读取设置失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 异步保存配置。连续调用会被合并：已经有一个写盘循环在跑时，本次只更新「最新状态」，
    /// 循环写完手上的那份发现版本变了就再写一轮，因此永远只落最后一份。
    /// 返回的 Task 在「本次请求的数据一定已被某次写盘覆盖或已有更新请求接手」时完成，不抛异常。
    /// </summary>
    public static async Task SaveAsync(string path, PluginSettings settings)
    {
        lock (StateGate)
        {
            _pendingPath = path;
            _pendingSettings = settings;
            _pendingVersion++;
        }

        // 排队而不是「有写入者就直接放弃」：放弃会让「刚发生的最后一次变更」有机会漏写
        // （写入者已经取完快照、正要收工）。等它写完再跑一轮，确保本次请求的数据一定落盘。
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

                // 序列化跑在线程池上，而设置对象是可变的：UI 线程正好增删集合时会抛
                // "Collection was modified"。这类失败只是一次竞态，不能把这一版改动直接丢掉
                // （以前重试两次失败就 break，等于静默丢数据）。现在失败后重新取最新快照再写；
                // 连续失败多轮（磁盘满/文件被长期占用）才放弃，避免无限重试。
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
                    // 写盘期间没有新请求 → 收工；有新请求 → 再写一轮最新的那份
                    if (version == _pendingVersion) return;
                }
            }
        }
        finally
        {
            SaveGate.Release();
        }
    }

    /// <summary>
    /// 同步落盘。只给「必须立刻可见」的时刻用（例如退出前强制刷一次），常规路径请用 <see cref="SaveAsync"/>。
    /// 失败返回 false 并记日志，不抛。
    /// </summary>
    public static bool SaveNow(string path, PluginSettings settings)
    {
        // 与异步保存共用同一把门：退出时 SaveNow 与在飞的 SaveAsync 撞在同一份 .tmp 上，
        // 会互相 File.Replace / 抛 IOException，最后一次修改就丢了。
        // 等不到锁（后台正在写）就等它写完再写，2 秒等不到才放弃——退出路径不能无限拖住。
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

    /// <summary>
    /// 真正干活的写盘：目录不存在就补建，先写临时文件再原子替换原文件。
    ///
    /// 为什么不直接覆盖：写到一半崩掉/断电，原文件会变成半截 JSON，下次启动整份配置读不出来。
    /// 先写 <c>Settings.json.tmp</c> 再 <see cref="File.Replace(string, string, string?)"/>，
    /// 最坏情况下原文件还是上一份完整配置，临时文件下次写盘时会被覆盖或删掉。
    /// </summary>
    private static void WriteNow(string path, PluginSettings settings)
    {
        var dir = Path.GetDirectoryName(path);
        if (dir != null) Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(settings, WriteOptions);

        // 每次写盘用独立的临时文件：SaveNow 与 SaveAsync 万一同时进来（或上一次进程留下的 .tmp
        // 还没删），也不会互相覆盖/移走对方刚写好的内容。
        var tempPath = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(false));

            if (File.Exists(path))
                File.Replace(tempPath, path, null);   // 原子替换，原文件要么是旧的完整版、要么是新的完整版
            else
                File.Move(tempPath, path);
        }
        catch
        {
            // 写失败时原文件还没动过：把半截临时文件清掉，别在配置目录里留垃圾
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* 删不掉也只是留个 .tmp */ }
            throw;
        }
    }
}
