namespace LargeScreenClockRevived.Settings;

public sealed partial class SettingsPageViewModel
{
    public AsyncCommand ResetAllSettingsCommand { get; private set; } = null!;

    private Task ResetAllSettingsAsync()
    {
        if (!_settingsService.TryReset(out _)) return Task.CompletedTask;

        ReloadComponentItemsFromSettings();
        _ = LoadCameraDevicesAsync();
        OnPropertyChanged(string.Empty);
        NotifyAllColorsChanged();
        Preview.RefreshNow();
        return Task.CompletedTask;
    }
}
