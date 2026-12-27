using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.NoiseDetection;

namespace LargeScreenClockRevived.Services;

public sealed class NoiseEventRaisedEventArgs : EventArgs
{
    public NoiseLevel Level { get; }

    public NoiseEventRaisedEventArgs(NoiseLevel level)
    {
        Level = level;
    }
}

public class DecibelMeterService : INotifyPropertyChanged, IDisposable
{
    private readonly PluginSettings _settings;
    private readonly NoiseEventDetector _detector = new();
    private WaveInCapture? _waveIn;
    private DateTime _lastDataReceived;
    private System.Timers.Timer? _watchdogTimer;

    private bool _shouldMonitor;

    private int _restarting;

    private int _monitorGeneration;
    private string _noiseLevelText = "等待检测...";
    private double _noiseLevelProgress;

    private double _lastPostedProgress = double.NaN;
    private bool _isMonitoring;
    private string _statusMessage = "";
    private NoiseLevel? _currentSegmentLevel;
    private NoiseLevel? _lastSegmentLevel;

    private StreamWriter? _logWriter;
    private string? _logPath;
    private int _logLines;

    private DateTime? _logFirstSample;
    private DateTime? _logLastSample;

    private const int LogRollSizeKb = 2048;

    private int LogRollThresholdKb =>
        _settings.LogKeepByDuration ? LogRollSizeKb : Math.Max(LogRollSizeKb, _settings.LogKeepMinKb);

    public DecibelMeterService(PluginSettings settings)
    {
        _settings = settings;
        if (WaveInCapture.DeviceCount == 0) _noiseLevelText = "×";
    }

    public event EventHandler<NoiseEventRaisedEventArgs>? NoiseEventRaised;

    public string NoiseLevelText
    {
        get => _noiseLevelText;
        private set { _noiseLevelText = value; OnPropertyChanged(); }
    }

    public double NoiseLevelProgress
    {
        get => _noiseLevelProgress;
        private set
        {

            if (Math.Abs(_noiseLevelProgress - value) < 1e-6) return;
            _noiseLevelProgress = value;
            OnPropertyChanged();
        }
    }

    public bool IsMonitoring
    {
        get => _isMonitoring;
        private set { _isMonitoring = value; OnPropertyChanged(); }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set { _statusMessage = value; OnPropertyChanged(); }
    }

    public NoiseLevel? CurrentSegmentLevel
    {
        get => _currentSegmentLevel;
        private set { _currentSegmentLevel = value; OnPropertyChanged(); }
    }

    public void StartMonitoring()
    {
        if (_isMonitoring) return;
        _shouldMonitor = true;
        _detector.Reset();
        _lastSegmentLevel = null;
        CurrentSegmentLevel = null;
        EnsureLogWriter();
        StartMonitoringInternal();
        StartWatchdog();
    }

    private void StartMonitoringInternal()
    {
        try
        {
            int count = WaveInCapture.DeviceCount;
            if (count == 0)
            {
                IsMonitoring = false;
                StatusMessage = "未检测到麦克风";
                NoiseLevelText = "×";
                return;
            }

            var bufferMs = (int)Math.Clamp(_settings.SamplingIntervalSeconds * 1000, 100, 1000);
            var candidates = new List<int> { -1 };
            candidates.AddRange(Enumerable.Range(0, count));
            foreach (var idx in candidates)
            {
                WaveInCapture? wi = null;
                try
                {
                    wi = new WaveInCapture();
                    _waveIn = wi;
                    var deviceId = idx < 0 ? uint.MaxValue : (uint)idx;
                    wi.Start(deviceId, bufferMs, OnDataAvailable, ex => OnRecordingStopped(wi, ex));

                    NoiseLevelText = "等待检测...";
                    IsMonitoring = true;
                    _lastDataReceived = DateTime.Now;
                    return;
                }
                catch
                {
                    if (ReferenceEquals(_waveIn, wi)) _waveIn = null;
                    try { wi?.Dispose(); } catch { }
                }
            }

            IsMonitoring = false;
            StatusMessage = "无法打开任何麦克风";
            NoiseLevelText = "×";
        }
        catch (Exception ex)
        {
            IsMonitoring = false;
            StatusMessage = $"麦克风错误: {ex.Message}";
            NoiseLevelText = "×";
        }
    }

    private void StartWatchdog()
    {
        _watchdogTimer?.Dispose();
        _watchdogTimer = new System.Timers.Timer(5000);
        _watchdogTimer.Elapsed += (_, _) =>
        {
            if (!_shouldMonitor) return;
            if (_isMonitoring && (DateTime.Now - _lastDataReceived).TotalSeconds <= 5) return;

            if (Interlocked.Exchange(ref _restarting, 1) != 0) return;

            var generation = Volatile.Read(ref _monitorGeneration);

            System.Diagnostics.Debug.WriteLine("[DecibelMeter] 看门狗检测到数据中断，重启音频");
            try
            {
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {

                        if (!_shouldMonitor || generation != Volatile.Read(ref _monitorGeneration)) return;

                        StopMonitoringInternal();

                        if (!_shouldMonitor || generation != Volatile.Read(ref _monitorGeneration)) return;

                        StartMonitoringInternal();
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _restarting, 0);
                    }
                });
            }
            catch
            {

                Interlocked.Exchange(ref _restarting, 0);
            }
        };
        _watchdogTimer.Start();
    }

    private void StopWatchdog()
    {
        _watchdogTimer?.Stop();
        _watchdogTimer?.Dispose();
        _watchdogTimer = null;
    }

    public void StopMonitoring()
    {

        Interlocked.Increment(ref _monitorGeneration);
        _shouldMonitor = false;
        StopWatchdog();
        StopMonitoringInternal();

        _ = Task.Run(() => CloseLogWriter());
    }

    private void StopMonitoringInternal()
    {

        var wi = _waveIn;
        _waveIn = null;

        if (Dispatcher.UIThread.CheckAccess()) IsMonitoring = false;
        else Dispatcher.UIThread.Post(() => IsMonitoring = false);

        if (wi == null) return;

        _ = Task.Run(() =>
        {
            try { wi.Dispose(); } catch { }
        });
    }

    private void OnRecordingStopped(WaveInCapture capture, Exception? exception)
    {
        if (!ReferenceEquals(capture, _waveIn)) return;

        _isMonitoring = false;

        Dispatcher.UIThread.Post(() => IsMonitoring = false);
        if (exception != null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                StatusMessage = $"录音异常: {exception.Message}";
                NoiseLevelText = "×";
            });
        }
    }

    private void OnDataAvailable(byte[] buffer, int bytesRecorded)
    {
        if (!_shouldMonitor) return;

        _lastDataReceived = DateTime.Now;
        if (bytesRecorded == 0) return;

        try
        {
            int samples = bytesRecorded / 2;
            double sum = 0;
            double peak = 0;

            for (int i = 0; i < bytesRecorded; i += 2)
            {
                short sample16 = (short)(buffer[i] | (buffer[i + 1] << 8));
                double abs = Math.Abs(sample16 / 32768.0);
                sum += abs * abs;
                if (abs > peak) peak = abs;
            }

            double rawRms = Math.Sqrt(sum / samples);

            _detector.QuietThreshold = _settings.DecibelQuietThreshold;
            _detector.GoodThreshold = _settings.DecibelGoodThreshold;
            _detector.NormalThreshold = _settings.DecibelNormalThreshold;
            _detector.NoisyThreshold = _settings.DecibelNoisyThreshold;
            _detector.SustainSeconds = _settings.NoisySustainSeconds;
            _detector.FallWindowSeconds = _settings.FallWindowSeconds;

            double dtSeconds = samples / (double)WaveInCapture.SampleRate;
            var result = _detector.Process(rawRms, dtSeconds);

            var progress = NoiseLevelDisplay.ProgressOf(result.Level, result.SmoothedRms,
                            _settings.DecibelGoodThreshold, _settings.DecibelNormalThreshold, _settings.DecibelNoisyThreshold);

            if (double.IsNaN(_lastPostedProgress) || Math.Abs(progress - _lastPostedProgress) > 0.01)
            {
                _lastPostedProgress = progress;
                Dispatcher.UIThread.Post(() => NoiseLevelProgress = progress);
            }

            if (result.EventFired && result.EventLevel.HasValue)
            {
                NoiseEventRaised?.Invoke(this,
                    new NoiseEventRaisedEventArgs(result.EventLevel.Value));
            }

            if (result.SegmentLevel != _lastSegmentLevel)
            {
                _lastSegmentLevel = result.SegmentLevel;
                var level = result.SegmentLevel;
                Dispatcher.UIThread.Post(() => CurrentSegmentLevel = level);
            }

            WriteDebugLog(rawRms, peak, result);
        }
        catch { }
    }

    private readonly object _logGate = new();

    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _logQueue = new();

    private int _logPumpBusy;

    private const int LogQueueCapacity = 8 * 1024;

    private void EnsureLogWriter()
    {
        lock (_logGate) EnsureLogWriterLocked();
    }

    private void EnsureLogWriterLocked()
    {
        if (_logWriter != null) return;
        if (!_settings.EnableNoiseDebugLog) return;
        try
        {
            var dir = Plugin.ConfigFolder;
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);

            try
            {
                var cutoff = DateTime.Now.AddDays(-_settings.LogRetentionDays);
                foreach (var old in Directory.EnumerateFiles(dir, "NoiseDebugLog-*.csv"))
                {
                    try { if (File.GetLastWriteTime(old) < cutoff) File.Delete(old); } catch { }
                }
            }
            catch { }

            var timestamp = DateTime.Now.ToString("y-M-d-HH-mm-ss");
            var path = Path.Combine(dir, $"NoiseDebugLog-{timestamp}.csv");
            for (int i = 1; File.Exists(path); i++)
                path = Path.Combine(dir, $"NoiseDebugLog-{timestamp}-{i}.csv");

            _logPath = path;
            _logWriter = new StreamWriter(path, append: false, System.Text.Encoding.UTF8);
            _logLines = 0;
            _logFirstSample = null;
            _logLastSample = null;
            WriteLogHeaderLocked();
        }
        catch { }
    }

    private void WriteLogHeader()
    {
        lock (_logGate) WriteLogHeaderLocked();
    }

    private void WriteLogHeaderLocked()
    {
        if (_logWriter == null) return;
        var s = _settings;
        _logWriter.WriteLine($"# 记录开始,{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        _logWriter.WriteLine($"# 阈值 RMS,安静 {s.DecibelQuietThreshold:F4},良好 {s.DecibelGoodThreshold:F4}," +
                             $"一般 {s.DecibelNormalThreshold:F4},吵闹 {s.DecibelNoisyThreshold:F4}");
        _logWriter.WriteLine($"# 起算底线 {s.NoisySustainSeconds:F1}s,回落窗口 {s.FallWindowSeconds:F1}s," +
                             $"采样间隔 {s.SamplingIntervalSeconds:F2}s,保护时长 {s.SkipFirstMinutes}分钟");
        _logWriter.WriteLine("Time,RawRMS,Peak,SmoothRMS,Level,EpisodeLevel,EventState,Fired");
    }

    private void CloseLogWriter(bool judge = true)
    {
        lock (_logGate)
        {
            try { _logWriter?.Flush(); _logWriter?.Dispose(); } catch { }
            _logWriter = null;
            _logQueue.Clear();
            if (judge && _logPath != null) TryDeleteUnqualifiedLog(_logPath);
            _logPath = null;
            _logFirstSample = null;
            _logLastSample = null;
        }
    }

    private void TryDeleteUnqualifiedLog(string path)
    {
        if (_logFirstSample == null) return;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return;

            bool tooShort;
            if (_settings.LogKeepByDuration)
            {
                var span = (_logLastSample ?? _logFirstSample.Value) - _logFirstSample.Value;
                tooShort = span.TotalMinutes < _settings.LogKeepMinutes;
            }
            else
            {
                tooShort = info.Length < _settings.LogKeepMinKb * 1024L;
            }

            if (tooShort) info.Delete();
        }
        catch { }
    }

    private void WriteDebugLog(double rawRms, double peak, SampleResult result)
    {

        if (!_settings.EnableNoiseDebugLog)
        {

            lock (_logGate)
            {
                if (_logWriter is not null) CloseLogWriter();
            }

            return;
        }

        string eventState = !_detector.IsSegmentActive ? "无段"
            : _detector.SegmentLevel.HasValue ? "已起算" : "记录中";
        string episodeLevel = _detector.SegmentLevel?.ToString() ?? "";

        var now = DateTime.Now;
        lock (_logGate)
        {
            _logFirstSample ??= now;
            _logLastSample = now;
        }

        _logQueue.Enqueue(
            $"{now:HH:mm:ss.fff},{rawRms:F4},{peak:F4},{result.SmoothedRms:F4}," +
            $"{result.Level},{episodeLevel},{eventState},{result.EventFired}");

        while (_logQueue.Count > LogQueueCapacity && _logQueue.TryDequeue(out _))
        {
        }

        if (Interlocked.Exchange(ref _logPumpBusy, 1) == 0)
            _ = Task.Run(PumpLogQueueAsync);
    }

    private async Task PumpLogQueueAsync()
    {
        try
        {
            while (true)
            {
                while (_logQueue.TryDequeue(out var line))
                {
                    lock (_logGate)
                    {
                        if (_logWriter is null) EnsureLogWriterLocked();
                        if (_logWriter is null) return;
                        if (!_settings.EnableNoiseDebugLog)
                        {
                            CloseLogWriter();
                            _logQueue.Clear();
                            return;
                        }

                        _logWriter.WriteLine(line);
                        if (++_logLines >= 20)
                        {
                            _logWriter.Flush();
                            _logLines = 0;
                            RollLogIfNeededLocked();
                        }
                    }
                }

                if (_logQueue.IsEmpty) return;
                await Task.Delay(10).ConfigureAwait(false);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _logPumpBusy, 0);

            if (!_logQueue.IsEmpty && Interlocked.Exchange(ref _logPumpBusy, 1) == 0)
                _ = Task.Run(PumpLogQueueAsync);
        }
    }

    private void RollLogIfNeededLocked()
    {
        if (_logPath is null) return;
        try
        {
            if (new FileInfo(_logPath).Length > LogRollThresholdKb * 1024L)
            {
                CloseLogWriter();
                EnsureLogWriterLocked();
            }
        }
        catch
        {

        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public void Dispose()
    {
        StopMonitoring();
        GC.SuppressFinalize(this);
    }
}
