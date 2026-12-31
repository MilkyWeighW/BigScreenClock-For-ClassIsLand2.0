using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Settings;

public partial class SettingsPage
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

            _settings.MicrophoneDeviceName = name;
            _settings.MicrophoneDeviceId = value.Id;
            OnPropertyChanged(nameof(SelectedMicrophoneOption));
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
        if (_decibelService is null) return;
        _decibelService.PropertyChanged -= OnDecibelPropertyChanged;
        _decibelService.PropertyChanged += OnDecibelPropertyChanged;
    }

    private void UnsubscribeMicrophoneEvents()
    {
        if (_decibelService is null) return;
        _decibelService.PropertyChanged -= OnDecibelPropertyChanged;
    }

    private void OnDecibelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(DecibelMeterService.ActiveDeviceName)
            or nameof(DecibelMeterService.IsMonitoring)))
            return;

        Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(MicrophoneLabel)));
    }

    private void RefreshMicrophones_Click(object? sender, RoutedEventArgs e)
    {
        RefreshMicrophoneOptions();
    }
}

public sealed class MicrophoneOption
{
    public int Id { get; }
    public string Name { get; }

    public MicrophoneOption(int id, string name)
    {
        Id = id;
        Name = name;
    }

    public override string ToString() => Name;
}
