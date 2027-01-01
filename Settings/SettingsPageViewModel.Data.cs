using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Settings;

public sealed partial class SettingsPageViewModel
{
    public AsyncCommand RefreshCamerasCommand { get; private set; } = null!;
    public AsyncCommand RefreshMicrophonesCommand { get; private set; } = null!;
    public AsyncCommand TestClockCommand { get; private set; } = null!;
    public AsyncCommand OpenLogFolderCommand { get; private set; } = null!;
    public AsyncCommand RefreshHitokotoCommand { get; private set; } = null!;

    public ObservableCollection<CameraDeviceItem> CameraDevices { get; } = new();

    private string _cameraHint = "";

    public string CameraHint
    {
        get => _cameraHint;
        private set
        {
            if (string.Equals(_cameraHint, value, StringComparison.Ordinal)) return;
            _cameraHint = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasCameraHint));
        }
    }

    public bool HasCameraHint => _cameraHint.Length > 0;

    private async Task LoadCameraDevicesAsync()
    {
        var service = _cameraService;
        var devices = await Task.Run(() => service.EnumerateDevices());
        ApplyCameraDevices(service, devices);
    }

    private void ApplyCameraDevices(CameraActivityService service, List<CameraDevice> devices)
    {
        CameraDevices.Clear();
        if (devices.Count == 0)
        {
            CameraHint = "未找到摄像头";
            return;
        }

        if (!_settings.CameraListFilled)
        {
            Commit(s =>
            {
                s.MonitoredCameras.Clear();
                foreach (var d in devices)
                    s.MonitoredCameras.Add(new MonitoredCamera(d.Name, d.SymbolicLink).ToSettingValue());
                s.CameraListFilled = true;
            });
        }

        var displayNames = CameraDeviceNaming.DisplayNames(devices);
        for (var i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            CameraDevices.Add(new CameraDeviceItem(
                d,
                displayNames[i],
                IsMonitored(d.Name, d.SymbolicLink),
                OnCameraSelectionChanged));
        }

        CameraHint = service.LastError ?? "";
    }

    private void OnCameraSelectionChanged(CameraDeviceItem _) => SaveCameraSelection();

    private bool IsMonitored(string name, string link)
            => _settings.MonitoredCameras
                .Select(MonitoredCamera.Parse)
                .Any(m => m.Matches(name, link));

    private void SaveCameraSelection()
    {
        Commit(s =>
        {
            s.MonitoredCameras.Clear();
            foreach (var d in CameraDevices.Where(d => d.IsSelected))
                s.MonitoredCameras.Add(d.SettingValue);
            s.CameraListFilled = true;
        });
    }

    private const double ThresholdMin = 0.001;
    private const double ThresholdMax = 1.0;

    public double GoodThresholdSliderMin => Math.Log10(_settings.DecibelQuietThreshold);
    public double NormalThresholdSliderMin => Math.Log10(_settings.DecibelGoodThreshold);
    public double NoisyThresholdSliderMin => Math.Log10(_settings.DecibelNormalThreshold);

    public double DecibelQuietThresholdIndex
    {
        get => Math.Log10(_settings.DecibelQuietThreshold);
        set
        {
            var next = Math.Clamp(Math.Pow(10, value), ThresholdMin, ThresholdMax);
            CommitThresholds(s => s.DecibelQuietThreshold = next);
        }
    }

    public double DecibelGoodThresholdIndex
    {
        get => Math.Log10(_settings.DecibelGoodThreshold);
        set
        {
            var next = Math.Clamp(Math.Pow(10, value), ThresholdMin, ThresholdMax);
            CommitThresholds(s => s.DecibelGoodThreshold = next);
        }
    }

    public double DecibelNormalThresholdIndex
    {
        get => Math.Log10(_settings.DecibelNormalThreshold);
        set
        {
            var next = Math.Clamp(Math.Pow(10, value), ThresholdMin, ThresholdMax);
            CommitThresholds(s => s.DecibelNormalThreshold = next);
        }
    }

    public double DecibelNoisyThresholdIndex
    {
        get => Math.Log10(_settings.DecibelNoisyThreshold);
        set
        {
            var next = Math.Clamp(Math.Pow(10, value), ThresholdMin, ThresholdMax);
            CommitThresholds(s => s.DecibelNoisyThreshold = next);
        }
    }

    public string DecibelQuietThresholdText
    {
        get => _settings.DecibelQuietThreshold.ToString("F4", CultureInfo.InvariantCulture);
        set => SetThreshold(value, (s, v) => s.DecibelQuietThreshold = v);
    }

    public string DecibelGoodThresholdText
    {
        get => _settings.DecibelGoodThreshold.ToString("F4", CultureInfo.InvariantCulture);
        set => SetThreshold(value, (s, v) => s.DecibelGoodThreshold = v);
    }

    public string DecibelNormalThresholdText
    {
        get => _settings.DecibelNormalThreshold.ToString("F4", CultureInfo.InvariantCulture);
        set => SetThreshold(value, (s, v) => s.DecibelNormalThreshold = v);
    }

    public string DecibelNoisyThresholdText
    {
        get => _settings.DecibelNoisyThreshold.ToString("F4", CultureInfo.InvariantCulture);
        set => SetThreshold(value, (s, v) => s.DecibelNoisyThreshold = v);
    }

    private void SetThreshold(string? value, Action<PluginSettings, double> apply)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && !double.TryParse(value, out parsed))
            return;

        var clamped = Math.Clamp(parsed, ThresholdMin, ThresholdMax);
        CommitThresholds(s => apply(s, clamped));
    }

    private void CommitThresholds(Action<PluginSettings> apply)
    {
        Commit(s =>
        {
            apply(s);
            s.DecibelGoodThreshold = Math.Max(s.DecibelGoodThreshold, s.DecibelQuietThreshold);
            s.DecibelNormalThreshold = Math.Max(s.DecibelNormalThreshold, s.DecibelGoodThreshold);
            s.DecibelNoisyThreshold = Math.Max(s.DecibelNoisyThreshold, s.DecibelNormalThreshold);
        });
        NotifyThresholdsChanged();
    }

    private void NotifyThresholdsChanged()
    {
        OnPropertyChanged(nameof(DecibelQuietThresholdText));
        OnPropertyChanged(nameof(DecibelGoodThresholdText));
        OnPropertyChanged(nameof(DecibelNormalThresholdText));
        OnPropertyChanged(nameof(DecibelNoisyThresholdText));
        OnPropertyChanged(nameof(DecibelQuietThresholdIndex));
        OnPropertyChanged(nameof(DecibelGoodThresholdIndex));
        OnPropertyChanged(nameof(DecibelNormalThresholdIndex));
        OnPropertyChanged(nameof(DecibelNoisyThresholdIndex));
        OnPropertyChanged(nameof(GoodThresholdSliderMin));
        OnPropertyChanged(nameof(NormalThresholdSliderMin));
        OnPropertyChanged(nameof(NoisyThresholdSliderMin));
    }

    public double NoisySustainSeconds
    {
        get => _settings.NoisySustainSeconds;
        set
        {
            if (Math.Abs(_settings.NoisySustainSeconds - value) < 0.001) return;
            Commit(s => s.NoisySustainSeconds = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(NoisySustainSecondsText));
        }
    }

    public string NoisySustainSecondsText => $"{_settings.NoisySustainSeconds:0.#} 秒";

    public double FallWindowSeconds
    {
        get => _settings.FallWindowSeconds;
        set
        {
            if (Math.Abs(_settings.FallWindowSeconds - value) < 0.001) return;
            Commit(s => s.FallWindowSeconds = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(FallWindowSecondsText));
        }
    }

    public string FallWindowSecondsText => $"{_settings.FallWindowSeconds:0.#} 秒";

    public double SamplingIntervalSeconds
    {
        get => _settings.SamplingIntervalSeconds;
        set
        {
            if (Math.Abs(_settings.SamplingIntervalSeconds - value) < 0.0001) return;
            Commit(s => s.SamplingIntervalSeconds = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SamplingIntervalSecondsText));
        }
    }

    public string SamplingIntervalSecondsText => $"{_settings.SamplingIntervalSeconds:0.##} 秒";

    public bool SkipFirst3Min
    {
        get => _settings.SkipFirst3Min;
        set
        {
            if (_settings.SkipFirst3Min == value) return;
            Commit(s => s.SkipFirst3Min = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SkipFirstMinutes));
        }
    }

    public int SkipFirstMinutes
    {
        get => _settings.SkipFirstMinutes;
        set
        {
            if (_settings.SkipFirstMinutes == value) return;
            Commit(s => s.SkipFirstMinutes = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SkipFirstMinutesText));
        }
    }

    public string SkipFirstMinutesText => $"{_settings.SkipFirstMinutes} 分钟";

    public bool EnableNoiseDebugLog
    {
        get => _settings.EnableNoiseDebugLog;
        set
        {
            if (_settings.EnableNoiseDebugLog == value) return;
            Commit(s => s.EnableNoiseDebugLog = value);
            OnPropertyChanged();
        }
    }

    public int LogRetentionDays
    {
        get => _settings.LogRetentionDays;
        set
        {
            if (_settings.LogRetentionDays == value) return;
            Commit(s => s.LogRetentionDays = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(LogRetentionDaysText));
        }
    }

    public string LogRetentionDaysText => $"{_settings.LogRetentionDays} 天";

    public bool LogKeepByDuration
    {
        get => _settings.LogKeepByDuration;
        set
        {
            if (!value || _settings.LogKeepByDuration) return;
            Commit(s => s.LogKeepByDuration = true);
            NotifyLogKeepChanged();
        }
    }

    public bool LogKeepBySize
    {
        get => !_settings.LogKeepByDuration;
        set
        {
            if (!value || !_settings.LogKeepByDuration) return;
            Commit(s => s.LogKeepByDuration = false);
            NotifyLogKeepChanged();
        }
    }

    private void NotifyLogKeepChanged()
    {
        OnPropertyChanged(nameof(LogKeepByDuration));
        OnPropertyChanged(nameof(LogKeepBySize));
        OnPropertyChanged(nameof(LogKeepLabel));
        OnPropertyChanged(nameof(LogKeepValue));
        OnPropertyChanged(nameof(LogKeepMinimum));
        OnPropertyChanged(nameof(LogKeepMaximum));
        OnPropertyChanged(nameof(LogKeepTick));
        OnPropertyChanged(nameof(LogKeepValueText));
    }

    public double LogKeepValue
    {
        get => _settings.LogKeepByDuration ? _settings.LogKeepMinutes : _settings.LogKeepMinKb;
        set
        {
            if (_settings.LogKeepByDuration)
            {
                if (_settings.LogKeepMinutes == (int)value) return;
                Commit(s => s.LogKeepMinutes = (int)value);
            }
            else
            {
                if (_settings.LogKeepMinKb == (int)value) return;
                Commit(s => s.LogKeepMinKb = (int)value);
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(LogKeepValueText));
        }
    }

    public string LogKeepLabel => _settings.LogKeepByDuration ? "不足（分钟）" : "小于（KB）";
    public double LogKeepMinimum => _settings.LogKeepByDuration ? 1 : 10;
    public double LogKeepMaximum => _settings.LogKeepByDuration ? 120 : 3072;
    public double LogKeepTick => _settings.LogKeepByDuration ? 1 : 16;
    public string LogKeepValueText => _settings.LogKeepByDuration
        ? $"{_settings.LogKeepMinutes} 分钟" : $"{_settings.LogKeepMinKb} KB";

    private void OpenLogFolder()
    {
        if (string.IsNullOrEmpty(_configFolder)) return;
        Directory.CreateDirectory(_configFolder);
        Process.Start(new ProcessStartInfo
        {
            FileName = _configFolder,
            UseShellExecute = true,
        });
    }
}

public sealed class CameraDeviceItem : INotifyPropertyChanged
{
    private readonly Action<CameraDeviceItem> _onChanged;
    private readonly CameraDevice _device;
    private bool _isSelected;

    public CameraDeviceItem(
        CameraDevice device,
        string displayName,
        bool isSelected,
        Action<CameraDeviceItem> onChanged)
    {
        _device = device;
        _onChanged = onChanged;
        Name = displayName;
        PathTip = device.SymbolicLink.Length == 0 ? device.Name : device.SymbolicLink;
        _isSelected = isSelected;
    }

    public string Name { get; }

    public string PathTip { get; }

    internal string SettingValue => new MonitoredCamera(_device.Name, _device.SymbolicLink).ToSettingValue();

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            _onChanged(this);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
