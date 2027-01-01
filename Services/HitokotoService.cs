using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public static class HitokotoService
{
    private readonly record struct Quote(string Text, string Source);

    private const int DefaultRefreshMinutes = 10;
    private const int MaxFetchAttempts = 4;

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private static readonly object CacheGate = new();
    private static Quote? _cachedQuote;

    private static System.Timers.Timer? _timer;
    private static int _fetching;
    private static int _generation;
    private static readonly object CtsGate = new();
    private static CancellationTokenSource? _currentCts;

    public static event EventHandler<string>? Fetched;

    /// <summary>最近一次成功获取并缓存的一言（不会因退出大屏而清空）。</summary>
    public static string? CachedText
    {
        get
        {
            lock (CacheGate)
                return _cachedQuote is { } quote ? FormatQuote(quote) : null;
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
        => Math.Clamp(Plugin.Settings?.HitokotoRefreshMinutes ?? DefaultRefreshMinutes, 1, 1440);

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
        try { timer?.Stop(); } catch { }
        try { timer?.Dispose(); } catch { }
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
            try { _currentCts?.Cancel(); } catch { }
        }
    }

    private static bool TryEmitCached()
    {
        Quote? cached;
        lock (CacheGate) cached = _cachedQuote;
        if (cached is not { } quote) return false;

        Fetched?.Invoke(null, FormatQuote(quote));
        return true;
    }

    private static void EmitCached() => _ = TryEmitCached();

    private static void Publish(Quote quote, int generation)
    {
        if (generation != Volatile.Read(ref _generation)) return;

        lock (CacheGate) _cachedQuote = quote;
        Fetched?.Invoke(null, FormatQuote(quote));
    }

    private static async Task FetchAsync()
    {
        if (Interlocked.Exchange(ref _fetching, 1) != 0) return;
        var generation = Volatile.Read(ref _generation);
        using var cts = new CancellationTokenSource();
        lock (CtsGate) _currentCts = cts;
        var token = cts.Token;
        Quote? fallback = null;

        try
        {
            for (var attempt = 0; attempt < MaxFetchAttempts; attempt++)
            {
                token.ThrowIfCancellationRequested();
                using var response = await Client.GetAsync(ResolveApiUrl(), token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                var quote = ReadQuote(body);
                if (quote is not { } value || string.IsNullOrWhiteSpace(value.Text))
                    continue;

                fallback = value;
                var formatted = FormatQuote(value);
                var settings = Plugin.Settings;
                var shouldRetry = settings is { HitokotoOverflowMode: 1 }
                                  && formatted.Length > settings.HitokotoMaxLength;
                if (!shouldRetry || attempt == MaxFetchAttempts - 1)
                {
                    Publish(value, generation);
                    return;
                }

                await Task.Delay(120, token).ConfigureAwait(false);
            }

            if (fallback is { } last)
                Publish(last, generation);
        }
        catch (OperationCanceledException)
        {
            if (fallback is { } last)
                Publish(last, generation);
        }
        catch
        {
            if (fallback is { } last)
                Publish(last, generation);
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

    private static Quote? ReadQuote(string body)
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
                ? new Quote(text, "")
                : null;
        }
    }

    private static Quote? ReadQuote(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.String)
            return new Quote(root.GetString() ?? "", "");
        if (root.ValueKind != JsonValueKind.Object) return null;

        if (TryReadText(root, out var text, out var source))
            return new Quote(text, source);

        if (!root.TryGetProperty("data", out var data)) return null;
        if (data.ValueKind == JsonValueKind.String)
            return new Quote(data.GetString() ?? "", "");
        if (data.ValueKind == JsonValueKind.Object && TryReadText(data, out text, out source))
            return new Quote(text, source);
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

    private static string FormatQuote(Quote quote)
    {
        var text = quote.Text.Trim();
        var source = quote.Source.Trim();
        if (source.Length == 0) return text;
        var separator = Plugin.Settings?.HitokotoSeparator ?? " \u00B7 ";
        return separator.Length == 0 ? text + source : text + separator + source;
    }
}
