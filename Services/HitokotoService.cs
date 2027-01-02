using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

/// <summary>一条一言：正文与来源。</summary>
public sealed record HitokotoQuote(string Text, string From);

public static class HitokotoService
{
    private const int DefaultRefreshMinutes = 10;

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private static readonly object CacheGate = new();
    private static HitokotoQuote? _cachedQuote;

    private static System.Timers.Timer? _timer;
    private static int _fetching;
    private static int _generation;
    private static readonly object CtsGate = new();
    private static CancellationTokenSource? _currentCts;

    public static event EventHandler<HitokotoQuote>? Fetched;

    /// <summary>最近一次成功获取并缓存的一言（不会因退出大屏而清空）。</summary>
    public static HitokotoQuote? CachedQuote
    {
        get
        {
            lock (CacheGate) return _cachedQuote;
        }
    }

    public static string ResolveApiUrl()
    {
        var raw = Plugin.Settings?.HitokotoApiUrl?.Trim();
        if (string.IsNullOrWhiteSpace(raw)) return PluginSettings.DefaultHitokotoApiUrl;
        return Uri.TryCreate(raw, UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? raw
            : PluginSettings.DefaultHitokotoApiUrl;
    }

    private static int RefreshMinutes
        => Math.Clamp(Plugin.Settings?.HitokotoRefreshMinutes ?? DefaultRefreshMinutes, 1, 120);

    public static void Start()
    {
        if (_timer is not null)
        {
            EmitCached();
            return;
        }

        StartTimer();
        if (!TryEmitCached())
            _ = FetchAsync();
    }

    public static void Stop()
    {
        CancelCurrentFetch();

        var timer = _timer;
        _timer = null;
        try { timer?.Stop(); } catch { /* 定时器可能已被并发释放，停止失败不影响退出大屏 */ }
        try { timer?.Dispose(); } catch { /* 重复 Dispose 会抛异常，但定时器已不再使用，资源最终由 GC 回收 */ }
    }

    public static void Restart()
    {
        var running = _timer is not null;
        Stop();
        if (!running) return;

        StartTimer();
        _ = FetchAsync();
    }

    /// <summary>刷新间隔变更时只重排定时器，不清空也不立即重新请求缓存。</summary>
    public static void RestartTimer()
    {
        if (_timer is null) return;
        try
        {
            _timer.Stop();
            _timer.Interval = TimeSpan.FromMinutes(RefreshMinutes).TotalMilliseconds;
            _timer.Start();
        }
        catch
        {
            /* 定时器可能刚好被 Stop 释放导致重排失败，下次间隔变更或重启大屏时会再次重排 */
        }
    }

    /// <summary>设置页手动刷新：忽略当前缓存立即请求一条新的一言。</summary>
    public static Task RefreshNowAsync()
    {
        var running = _timer is not null;
        CancelCurrentFetch();
        if (running) RestartTimer();
        return FetchAsync();
    }

    private static void StartTimer()
    {
        var timer = new System.Timers.Timer(TimeSpan.FromMinutes(RefreshMinutes).TotalMilliseconds)
        {
            AutoReset = true,
        };
        timer.Elapsed += (_, _) => _ = FetchAsync();
        _timer = timer;
        timer.Start();
    }

    private static void CancelCurrentFetch()
    {
        Interlocked.Increment(ref _generation);
        Interlocked.Exchange(ref _fetching, 0);

        lock (CtsGate)
        {
            try { _currentCts?.Cancel(); } catch { /* CTS 可能已被并发释放，取消失败无害：请求代数已递增，旧请求结果会被丢弃 */ }
        }
    }

    private static bool TryEmitCached()
    {
        HitokotoQuote? cached;
        lock (CacheGate) cached = _cachedQuote;
        if (cached is not { } quote) return false;

        Fetched?.Invoke(null, quote);
        return true;
    }

    private static void EmitCached() => _ = TryEmitCached();

    private static void Publish(HitokotoQuote quote, int generation)
    {
        if (generation != Volatile.Read(ref _generation)) return;

        lock (CacheGate) _cachedQuote = quote;
        Fetched?.Invoke(null, quote);
    }

    private static async Task FetchAsync()
    {
        if (Interlocked.Exchange(ref _fetching, 1) != 0) return;
        var generation = Volatile.Read(ref _generation);
        using var cts = new CancellationTokenSource();
        lock (CtsGate) _currentCts = cts;
        var token = cts.Token;

        try
        {
            using var response = await Client.GetAsync(ResolveApiUrl(), token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            if (ReadQuote(body) is { } quote && !string.IsNullOrWhiteSpace(quote.Text))
                Publish(quote, generation);
        }
        catch (OperationCanceledException)
        {
            /* 请求被 Stop/RefreshNowAsync 取消属预期行为，保留旧缓存继续显示，下次定时刷新会重新获取 */
        }
        catch
        {
            /* 网络或解析失败时继续沿用旧缓存，定时器到点会自动重试 */
        }
        finally
        {
            lock (CtsGate)
            {
                if (ReferenceEquals(_currentCts, cts)) _currentCts = null;
            }
            if (generation == Volatile.Read(ref _generation))
                Interlocked.Exchange(ref _fetching, 0);
        }
    }

    private static HitokotoQuote? ReadQuote(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return ReadQuote(document.RootElement);
        }
        catch
        {
            var text = body.Trim();
            return text.Length is > 0 and <= 200 && !text.Contains('<')
                ? new HitokotoQuote(text, "")
                : null;
        }
    }

    private static HitokotoQuote? ReadQuote(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.String)
            return new HitokotoQuote((root.GetString() ?? "").Trim(), "");
        if (root.ValueKind != JsonValueKind.Object) return null;

        if (TryReadText(root, out var text, out var source))
            return new HitokotoQuote(text.Trim(), source.Trim());

        if (!root.TryGetProperty("data", out var data)) return null;
        if (data.ValueKind == JsonValueKind.String)
            return new HitokotoQuote((data.GetString() ?? "").Trim(), "");
        if (data.ValueKind == JsonValueKind.Object && TryReadText(data, out text, out source))
            return new HitokotoQuote(text.Trim(), source.Trim());
        return null;
    }

    private static bool TryReadText(JsonElement root, out string text, out string source)
    {
        text = "";
        source = "";
        foreach (var name in new[] { "hitokoto", "text", "content" })
        {
            if (root.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.String)
            {
                text = node.GetString() ?? "";
                if (root.TryGetProperty("from", out var from) && from.ValueKind == JsonValueKind.String)
                    source = from.GetString() ?? "";
                return true;
            }
        }
        return false;
    }
}
