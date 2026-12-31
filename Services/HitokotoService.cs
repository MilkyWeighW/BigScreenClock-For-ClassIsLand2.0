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

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(10);
    private const int MaxFetchAttempts = 4;

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private static System.Timers.Timer? _timer;
    private static int _fetching;
    private static int _generation;
    private static readonly object CtsGate = new();
    private static CancellationTokenSource? _currentCts;

    public static event EventHandler<string>? Fetched;

    public static string ResolveApiUrl()
    {
        var raw = Plugin.Settings?.HitokotoApiUrl?.Trim();
        if (string.IsNullOrWhiteSpace(raw)) return PluginSettings.DefaultHitokotoApiUrl;
        return Uri.TryCreate(raw, UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? raw
            : PluginSettings.DefaultHitokotoApiUrl;
    }

    public static void Start()
    {
        if (_timer is not null) return;

        _timer = new System.Timers.Timer(RefreshInterval.TotalMilliseconds) { AutoReset = true };
        _timer.Elapsed += (_, _) => _ = FetchAsync();
        _timer.Start();

        _ = FetchAsync();
    }

    public static void Stop()
    {
        Interlocked.Increment(ref _generation);
        Interlocked.Exchange(ref _fetching, 0);

        lock (CtsGate)
        {
            try { _currentCts?.Cancel(); } catch { }
        }

        _timer?.Stop();
        _timer?.Dispose();
        _timer = null;
    }

    public static void Restart()
    {
        var running = _timer is not null;
        Stop();
        if (running) Start();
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
                    if (generation == Volatile.Read(ref _generation))
                        Fetched?.Invoke(null, formatted);
                    return;
                }

                await Task.Delay(120, token).ConfigureAwait(false);
            }

            if (fallback is { } last && generation == Volatile.Read(ref _generation))
                Fetched?.Invoke(null, FormatQuote(last));
        }
        catch (OperationCanceledException)
        {
            if (fallback is { } last && generation == Volatile.Read(ref _generation))
                Fetched?.Invoke(null, FormatQuote(last));
        }
        catch
        {
            if (fallback is { } last && generation == Volatile.Read(ref _generation))
                Fetched?.Invoke(null, FormatQuote(last));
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
