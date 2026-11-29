using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LargeScreenClockRevived.Services;

/// <summary>
/// 一言（1.4.3.0）：从 <c>https://v1.hitokoto.cn/</c> 取一条句子给「一言」组件。
///
/// 节奏是「显示期间启动时请求一次，之后每 10 分钟一次」：
/// 用 <see cref="System.Timers.Timer"/> 而不是 UI 线程的 DispatcherTimer，
/// 请求与解析全在线程池上跑，网络慢也压不住那一秒的整点刷新。
///
/// 失败一律静默：保留上一次成功的内容；一次都没成功过时由 ViewModel 显示「—」，
/// 所以断网、接口改协议都只是「这一行不变」，不会让大屏出现空白或异常。
/// </summary>
public static class HitokotoService
{
    /// <summary>刷新间隔。方案里写死 10 分钟，不做成设置项。</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(10);

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private static System.Timers.Timer? _timer;
    private static int _fetching;
    private static int _generation;

    /// <summary>取到一条新句子（参数是去掉首尾空白的正文）。订阅方自己切到 UI 线程。</summary>
    public static event EventHandler<string>? Fetched;

    /// <summary>开始刷新：已有定时器就什么都不做（重复 Show 不会叠出多条请求链）。</summary>
    public static void Start()
    {
        if (_timer is not null) return;

        _timer = new System.Timers.Timer(RefreshInterval.TotalMilliseconds) { AutoReset = true };
        _timer.Elapsed += (_, _) => _ = FetchAsync();
        _timer.Start();

        _ = FetchAsync();
    }

    /// <summary>停止刷新（大屏隐藏/退出）。在途请求的结果按代数丢弃，不会改到已收起的界面。</summary>
    public static void Stop()
    {
        Interlocked.Increment(ref _generation);

        // 放弃在途请求的占位：上一轮请求可能还卡在网络上（超时 10s），不复位的话
        // 紧接着的 Start 会以为「已有请求在跑」而直接不发，大屏要等下一个 10 分钟才有新句子。
        // 在途请求醒来后仍会按代数丢弃结果，不会改到已收起的界面。
        Interlocked.Exchange(ref _fetching, 0);

        _timer?.Stop();
        _timer?.Dispose();
        _timer = null;
    }

    private static async Task FetchAsync()
    {
        // Interlocked 占位：普通 bool 在跨线程时序下既挡不住并发，也可能把新请求挡在门外。
        if (Interlocked.Exchange(ref _fetching, 1) != 0) return;
        var generation = Volatile.Read(ref _generation);

        try
        {
            using var response = await Client.GetAsync("https://v1.hitokoto.cn/").ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);

            if (!document.RootElement.TryGetProperty("hitokoto", out var node)) return;
            var text = node.GetString();
            if (string.IsNullOrWhiteSpace(text) || generation != Volatile.Read(ref _generation)) return;

            Fetched?.Invoke(null, text.Trim());
        }
        catch
        {
            // 失败保留上一次内容：首次失败时 ViewModel 里还是占位的「—」
        }
        finally
        {
            Interlocked.Exchange(ref _fetching, 0);
        }
    }
}
