using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public static class HitokotoService
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(10);

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private static System.Timers.Timer? _timer;
    private static int _fetching;
    private static int _generation;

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

        try
        {
            using var response = await Client.GetAsync(ResolveApiUrl()).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var text = ReadQuote(body);
            if (string.IsNullOrWhiteSpace(text) || generation != Volatile.Read(ref _generation)) return;

            Fetched?.Invoke(null, text.Trim());
        }
        catch
        {
        }
        finally
        {
            if (generation == Volatile.Read(ref _generation))
                Interlocked.Exchange(ref _fetching, 0);
        }
    }

    private static string? ReadQuote(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return ReadQuote(document.RootElement);
        }
        catch
        {
            var text = body.Trim();
            return text.Length is > 0 and <= 200 && !text.Contains('<') ? text : null;
        }
    }

    private static string? ReadQuote(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.String) return root.GetString();
        if (root.ValueKind != JsonValueKind.Object) return null;

        foreach (var name in new[] { "hitokoto", "text", "content" })
        {
            if (root.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.String)
                return node.GetString();
        }

        if (!root.TryGetProperty("data", out var data)) return null;
        if (data.ValueKind == JsonValueKind.String) return data.GetString();
        if (data.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in new[] { "hitokoto", "text", "content" })
        {
            if (data.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.String)
                return node.GetString();
        }
        return null;
    }
}
