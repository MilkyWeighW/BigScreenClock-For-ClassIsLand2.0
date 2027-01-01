namespace LargeScreenClockRevived.Services;

public interface ICiSettingsProvider
{
    Task<string?> ReadRawSettingsJsonAsync(CancellationToken cancellationToken = default);

    Task<string?> ReadProfileJsonAsync(string? selectedProfile, CancellationToken cancellationToken = default);

    Task<string?> ReadMainWindowFontAsync(CancellationToken cancellationToken = default);
}
