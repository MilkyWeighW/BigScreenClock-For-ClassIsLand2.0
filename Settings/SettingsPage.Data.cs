

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using System.Windows.Input;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace LargeScreenClockRevived.Settings;

public partial class SettingsPage
{

    private readonly Dictionary<string, string> _courseDisplayToId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _courseDisplayToName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _courseIdToDisplay = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _courseNameToDisplay = new(StringComparer.Ordinal);

    private void LoadAllCourseNames()
    {
        _allCourseNames.Clear();
        _courseDisplayToId.Clear();
        _courseDisplayToName.Clear();
        _courseIdToDisplay.Clear();
        _courseNameToDisplay.Clear();
        try
        {
            var dataDir = CiDataDir;
            var settingsPath = Path.Combine(dataDir, "Settings.json");
            var profileFileName = "7.json";
            if (File.Exists(settingsPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
                if (doc.RootElement.TryGetProperty("SelectedProfile", out var sp))
                    profileFileName = sp.GetString() ?? "7.json";
            }
            var profilePath = Path.Combine(dataDir, "Profiles", profileFileName);
            if (!File.Exists(profilePath)) return;
            using var profileDoc = JsonDocument.Parse(File.ReadAllText(profilePath));
            if (!profileDoc.RootElement.TryGetProperty("Subjects", out var subjectsEl)) return;

            var entries = new List<(string Id, string Name, string Teacher)>();
            foreach (var subject in subjectsEl.EnumerateObject())
            {
                if (!subject.Value.TryGetProperty("Name", out var ne)) continue;
                var name = ne.GetString();
                if (string.IsNullOrWhiteSpace(name)) continue;
                var teacher = subject.Value.TryGetProperty("TeacherName", out var te)
                    ? te.GetString() ?? ""
                    : "";
                entries.Add((subject.Name, name!, teacher));
            }

            var nameCount = entries.GroupBy(e => e.Name).ToDictionary(g => g.Key, g => g.Count());
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in entries)
            {
                var display = e.Name;
                if (nameCount[e.Name] > 1)
                {
                    display = string.IsNullOrWhiteSpace(e.Teacher)
                        ? $"{e.Name}（{e.Id[..Math.Min(8, e.Id.Length)]}）"
                        : $"{e.Name}（{e.Teacher}）";
                }

                var unique = display;
                var suffix = 2;
                while (!used.Add(unique)) unique = $"{display}#{suffix++}";

                _allCourseNames.Add(unique);
                _courseDisplayToId[unique] = e.Id;
                _courseDisplayToName[unique] = e.Name;
                _courseIdToDisplay[e.Id] = unique;
                _courseNameToDisplay.TryAdd(e.Name, unique);
            }
        }
        catch { }
    }

    private void RestoreSelectedCourses()
    {
        SelectedCourses.Clear();
        for (var i = 0; i < _settings.TargetCourseNames.Count; i++)
        {
            var name = _settings.TargetCourseNames[i];
            var id = i < _settings.TargetCourseIds.Count ? _settings.TargetCourseIds[i] : "";

            string? initial = null;
            if (!string.IsNullOrWhiteSpace(id) && _courseIdToDisplay.TryGetValue(id, out var byId))
                initial = byId;
            else if (_courseNameToDisplay.TryGetValue(name, out var byName))
                initial = byName;
            else if (!string.IsNullOrWhiteSpace(name))
                initial = name;

            SelectedCourses.Add(new CourseSelectionItem(_allCourseNames, initial, this));
        }
        if (SelectedCourses.Count == 0)
            SelectedCourses.Add(new CourseSelectionItem(_allCourseNames, null, this));
    }

    public void AddCourse_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SelectedCourses.Add(new CourseSelectionItem(_allCourseNames, null, this));
        SaveCourses();
    }

    internal void OnCourseSelectionChanged() => SaveCourses();

    internal void RemoveCourse(CourseSelectionItem item)
    {
        SelectedCourses.Remove(item);
        if (SelectedCourses.Count == 0)
            SelectedCourses.Add(new CourseSelectionItem(_allCourseNames, null, this));
        SaveCourses();
    }

    private void SaveCourses()
    {
        var names = new List<string>();
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in SelectedCourses)
        {
            var display = item.SelectedName;
            if (string.IsNullOrWhiteSpace(display)) continue;

            _courseDisplayToId.TryGetValue(display, out var id);
            _courseDisplayToName.TryGetValue(display, out var name);
            name = string.IsNullOrWhiteSpace(name) ? display : name;
            id ??= "";

            var key = string.IsNullOrWhiteSpace(id) ? "n:" + name : "i:" + id;
            if (!seen.Add(key)) continue;

            names.Add(name);
            ids.Add(id);
        }

        _settings.TargetCourseNames.Clear();
        foreach (var n in names) _settings.TargetCourseNames.Add(n);
        _settings.TargetCourseIds.Clear();
        foreach (var id in ids) _settings.TargetCourseIds.Add(id);
        Plugin.SaveSettings();
    }

    public ObservableCollection<CameraDeviceItem> CameraDevices { get; } = new();

    public string CameraHint
    {
        get => _cameraHint;
        private set
        {
            _cameraHint = value;
            OnPropertyChanged(nameof(CameraHint));
            OnPropertyChanged(nameof(HasCameraHint));
        }
    }

    public bool HasCameraHint => _cameraHint.Length > 0;

    private CameraActivityService? CameraService
    {
        get
        {
            try { return Plugin.ServiceProvider?.GetService<CameraActivityService>(); }
            catch { return null; }
        }
    }

    private async Task LoadCameraDevicesAsync()
    {
        var service = CameraService;
        var devices = await Task.Run(() => service?.EnumerateDevices() ?? new List<CameraDevice>());
        ApplyCameraDevices(service, devices);
    }

    private void ApplyCameraDevices(CameraActivityService? service, List<CameraDevice> devices)
    {
        CameraDevices.Clear();
        if (devices.Count == 0)
        {
            CameraHint = "未找到摄像头";
            return;
        }

        if (!_settings.CameraListFilled)
        {
            _settings.MonitoredCameras.Clear();
            foreach (var d in devices)
                _settings.MonitoredCameras.Add(new MonitoredCamera(d.Name, d.SymbolicLink).ToSettingValue());
            _settings.CameraListFilled = true;
            Plugin.SaveSettings();
        }

        var displayNames = CameraDeviceNaming.DisplayNames(devices);
        for (var i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            CameraDevices.Add(new CameraDeviceItem(d, displayNames[i], IsMonitored(d.Name, d.SymbolicLink), this));
        }

        CameraHint = service?.LastError ?? "";
    }

    private bool IsMonitored(string name, string link)
            => _settings.MonitoredCameras
                .Select(MonitoredCamera.Parse)
                .Any(m => m.Matches(name, link));

    internal void SaveCameraSelection()
    {
        _settings.MonitoredCameras.Clear();
        foreach (var d in CameraDevices.Where(d => d.IsSelected))
            _settings.MonitoredCameras.Add(d.SettingValue);
        _settings.CameraListFilled = true;
        Plugin.SaveSettings();
    }

    public async void RefreshCameras_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => await LoadCameraDevicesAsync();

    public void TestButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try { Plugin.ServiceProvider?.GetRequiredService<FullScreenClockViewModel>().Show(); }
        catch { }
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
            _settings.DecibelQuietThreshold = Math.Clamp(Math.Pow(10, value), ThresholdMin, ThresholdMax);
            ClampThresholds();
            NotifyThresholdsChanged();
        }
    }
    public double DecibelGoodThresholdIndex
    {
        get => Math.Log10(_settings.DecibelGoodThreshold);
        set
        {
            _settings.DecibelGoodThreshold = Math.Clamp(Math.Pow(10, value), ThresholdMin, ThresholdMax);
            ClampThresholds();
            NotifyThresholdsChanged();
        }
    }
    public double DecibelNormalThresholdIndex
    {
        get => Math.Log10(_settings.DecibelNormalThreshold);
        set
        {
            _settings.DecibelNormalThreshold = Math.Clamp(Math.Pow(10, value), ThresholdMin, ThresholdMax);
            ClampThresholds();
            NotifyThresholdsChanged();
        }
    }
    public double DecibelNoisyThresholdIndex
    {
        get => Math.Log10(_settings.DecibelNoisyThreshold);
        set
        {
            _settings.DecibelNoisyThreshold = Math.Clamp(Math.Pow(10, value), ThresholdMin, ThresholdMax);
            ClampThresholds();
            NotifyThresholdsChanged();
        }
    }

    public string DecibelQuietThresholdText
    {
        get => _settings.DecibelQuietThreshold.ToString("F4");
        set { SetThreshold(nameof(DecibelQuietThresholdText), value, v => _settings.DecibelQuietThreshold = v); }
    }
    public string DecibelGoodThresholdText
    {
        get => _settings.DecibelGoodThreshold.ToString("F4");
        set { SetThreshold(nameof(DecibelGoodThresholdText), value, v => _settings.DecibelGoodThreshold = v); }
    }
    public string DecibelNormalThresholdText
    {
        get => _settings.DecibelNormalThreshold.ToString("F4");
        set { SetThreshold(nameof(DecibelNormalThresholdText), value, v => _settings.DecibelNormalThreshold = v); }
    }
    public string DecibelNoisyThresholdText
    {
        get => _settings.DecibelNoisyThreshold.ToString("F4");
        set { SetThreshold(nameof(DecibelNoisyThresholdText), value, v => _settings.DecibelNoisyThreshold = v); }
    }

    private void SetThreshold(string propName, string value, Action<double> setter)
    {
        if (double.TryParse(value, out var v))
        {
            setter(Math.Clamp(v, ThresholdMin, ThresholdMax));
            ClampThresholds();
            NotifyThresholdsChanged();
        }
    }

    private void ClampThresholds()
    {
        _settings.DecibelGoodThreshold = Math.Max(_settings.DecibelGoodThreshold, _settings.DecibelQuietThreshold);
        _settings.DecibelNormalThreshold = Math.Max(_settings.DecibelNormalThreshold, _settings.DecibelGoodThreshold);
        _settings.DecibelNoisyThreshold = Math.Max(_settings.DecibelNoisyThreshold, _settings.DecibelNormalThreshold);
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
            _settings.NoisySustainSeconds = value;
            OnPropertyChanged(nameof(NoisySustainSeconds));
            OnPropertyChanged(nameof(NoisySustainSecondsText));
        }
    }
    public string NoisySustainSecondsText => $"{_settings.NoisySustainSeconds:0.#} 秒";

    public double FallWindowSeconds
    {
        get => _settings.FallWindowSeconds;
        set
        {
            _settings.FallWindowSeconds = value;
            OnPropertyChanged(nameof(FallWindowSeconds));
            OnPropertyChanged(nameof(FallWindowSecondsText));
        }
    }
    public string FallWindowSecondsText => $"{_settings.FallWindowSeconds:0.#} 秒";

    public double SamplingIntervalSeconds
    {
        get => _settings.SamplingIntervalSeconds;
        set
        {
            _settings.SamplingIntervalSeconds = value;
            OnPropertyChanged(nameof(SamplingIntervalSeconds));
            OnPropertyChanged(nameof(SamplingIntervalSecondsText));
        }
    }
    public string SamplingIntervalSecondsText => $"{_settings.SamplingIntervalSeconds:0.##} 秒";

    public bool SkipFirst3Min
    {
        get => _settings.SkipFirst3Min;
        set
        {
            _settings.SkipFirst3Min = value;
            OnPropertyChanged(nameof(SkipFirst3Min));
            OnPropertyChanged(nameof(SkipFirstMinutes));
        }
    }

    public int SkipFirstMinutes
    {
        get => _settings.SkipFirstMinutes;
        set
        {
            _settings.SkipFirstMinutes = value;
            OnPropertyChanged(nameof(SkipFirstMinutes));
            OnPropertyChanged(nameof(SkipFirstMinutesText));
        }
    }
    public string SkipFirstMinutesText => $"{_settings.SkipFirstMinutes} 分钟";

    public bool EnableNoiseDebugLog
    {
        get => _settings.EnableNoiseDebugLog;
        set
        {
            _settings.EnableNoiseDebugLog = value;
            OnPropertyChanged(nameof(EnableNoiseDebugLog));
        }
    }

    public int LogRetentionDays
    {
        get => _settings.LogRetentionDays;
        set
        {
            _settings.LogRetentionDays = value;
            OnPropertyChanged(nameof(LogRetentionDays));
            OnPropertyChanged(nameof(LogRetentionDaysText));
        }
    }
    public string LogRetentionDaysText => $"{_settings.LogRetentionDays} 天";

    public bool LogKeepByDuration
    {
        get => _settings.LogKeepByDuration;
        set
        {
            if (!value) return;
            _settings.LogKeepByDuration = true;
            NotifyLogKeepChanged();
        }
    }

    public bool LogKeepBySize
    {
        get => !_settings.LogKeepByDuration;
        set
        {
            if (!value) return;
            _settings.LogKeepByDuration = false;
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
            if (_settings.LogKeepByDuration) _settings.LogKeepMinutes = (int)value;
            else _settings.LogKeepMinKb = (int)value;
            OnPropertyChanged(nameof(LogKeepValue));
            OnPropertyChanged(nameof(LogKeepValueText));
        }
    }

    public string LogKeepLabel => _settings.LogKeepByDuration ? "不足（分钟）" : "小于（KB）";
    public double LogKeepMinimum => _settings.LogKeepByDuration ? 1 : 10;
    public double LogKeepMaximum => _settings.LogKeepByDuration ? 120 : 3072;
    public double LogKeepTick => _settings.LogKeepByDuration ? 1 : 16;
    public string LogKeepValueText => _settings.LogKeepByDuration
        ? $"{_settings.LogKeepMinutes} 分钟" : $"{_settings.LogKeepMinKb} KB";

    public void OpenLogFolder_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var dir = Plugin.ConfigFolder;
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch { }
    }
}

public class CameraDeviceItem : INotifyPropertyChanged
{
    private readonly SettingsPage _parent;
    private readonly CameraDevice _device;
    private bool _isSelected;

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
            _parent.SaveCameraSelection();
        }
    }

    public CameraDeviceItem(CameraDevice device, string displayName, bool isSelected, SettingsPage parent)
    {
        _device = device;
        Name = displayName;
        PathTip = device.SymbolicLink.Length == 0 ? device.Name : device.SymbolicLink;
        _isSelected = isSelected;
        _parent = parent;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public class CourseSelectionItem : INotifyPropertyChanged
{
    private readonly SettingsPage _parent;
    private string? _selectedName;
    public List<string> AllCourses { get; }
    public ICommand RemoveCommand { get; }

    public string? SelectedName
    {
        get => _selectedName;
        set
        {
            if (_selectedName == value) return;
            _selectedName = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedName)));
            if (!string.IsNullOrWhiteSpace(value)) _parent.OnCourseSelectionChanged();
        }
    }

    public CourseSelectionItem(List<string> allCourses, string? initial, SettingsPage parent)
    {
        _parent = parent; AllCourses = allCourses; _selectedName = initial;
        RemoveCommand = new RelayCommand(() => parent.RemoveCourse(this));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
