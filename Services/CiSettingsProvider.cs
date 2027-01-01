using System.Text.Json;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public sealed class CiSettingsProvider : ICiSettingsProvider
{
    private readonly string? _pluginConfigFolder;

    public CiSettingsProvider(string? pluginConfigFolder)
    {
        _pluginConfigFolder = pluginConfigFolder;
    }

    public async Task<string?> ReadRawSettingsJsonAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = CiDataLocator.ResolveRoot(_pluginConfigFolder);
        if (root is null) return null;

        var path = CiDataLocator.FindSettingsFile(root);
        if (path is null) return null;

        return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> ReadProfileJsonAsync(string? selectedProfile, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = CiDataLocator.ResolveRoot(_pluginConfigFolder);
        if (root is null) return null;

        var path = CiDataLocator.FindProfileFile(root, selectedProfile);
        if (path is null) return null;

        return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> ReadMainWindowFontAsync(CancellationToken cancellationToken = default)
    {
        var json = await ReadRawSettingsJsonAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("MainWindowFont", out var font)
                || font.ValueKind != JsonValueKind.String)
                return null;

            return CiMainFont.Build(font.GetString());
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CiSettingsProvider] 解析 CI 字体失败：{ex.Message}");
            return null;
        }
    }
}
