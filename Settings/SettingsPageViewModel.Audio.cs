using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Settings;

public sealed partial class SettingsPageViewModel
{
    public ObservableCollection<MicrophoneOption> MicrophoneOptions { get; } = new();

    public MicrophoneOption? SelectedMicrophoneOption
    {
        get
        {
            var name = _settings.MicrophoneDeviceName?.Trim();
            if (!string.IsNullOrEmpty(name))
            {
                var match = MicrophoneOptions.FirstOrDefault(x =>
                                x.Id == _settings.MicrophoneDeviceId && x.Name == name)
                            ?? MicrophoneOptions.FirstOrDefault(x => x.Name == name);
                if (match is not null) return match;
            }

            return MicrophoneOptions.FirstOrDefault(x => x.Id == _settings.MicrophoneDeviceId)
                   ?? MicrophoneOptions.FirstOrDefault();
        }
        set
        {
            if (value is null) return;
            var name = value.Name;
            if (_settings.MicrophoneDeviceId == value.Id
                && string.Equals(_settings.MicrophoneDeviceName, name, StringComparison.Ordinal))
                return;

            Commit(s =>
            {
                s.MicrophoneDeviceName = name;
                s.MicrophoneDeviceId = value.Id;
            });
            OnPropertyChanged();
            OnPropertyChanged(nameof(MicrophoneLabel));
        }
    }

    public string MicrophoneLabel =>
        _decibelService is { IsMonitoring: true } service
        && !string.IsNullOrWhiteSpace(service.ActiveDeviceName)
            ? service.ActiveDeviceName
            : SelectedMicrophoneOption?.Name ?? "系统默认麦克风";

    private void RefreshMicrophoneOptions()
    {
        MicrophoneOptions.Clear();
        foreach (var device in WaveInCapture.EnumerateDevices())
            MicrophoneOptions.Add(new MicrophoneOption(device.Id, device.Name));

        if (MicrophoneOptions.Count == 0)
            MicrophoneOptions.Add(new MicrophoneOption(-1, "系统默认麦克风"));

        OnPropertyChanged(nameof(MicrophoneOptions));
        OnPropertyChanged(nameof(SelectedMicrophoneOption));
        OnPropertyChanged(nameof(MicrophoneLabel));
    }

    private void SubscribeMicrophoneEvents()
    {
        _decibelService.PropertyChanged -= OnDecibelPropertyChanged;
        _decibelService.PropertyChanged += OnDecibelPropertyChanged;
    }

    private void UnsubscribeMicrophoneEvents()
    {
        _decibelService.PropertyChanged -= OnDecibelPropertyChanged;
    }

    private void OnDecibelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(DecibelMeterService.ActiveDeviceName)
            or nameof(DecibelMeterService.IsMonitoring)))
            return;

        if (!_active) return;
        Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(MicrophoneLabel)));
    }
}

public sealed class MicrophoneOption
{
    public MicrophoneOption(int id, string name)
    {
        Id = id;
        Name = name;
    }

    public int Id { get; }
    public string Name { get; }

    public override string ToString() => Name;
}
