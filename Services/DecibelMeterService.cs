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
    private readonly object _audioGate = new();
    private readonly object _processGate = new();
    private readonly NoiseEventDetector _detector = new();
    private WaveInCapture? _waveIn;
    private DateTime _lastDataReceived;
    private System.Timers.Timer? _watchdogTimer;

    private volatile bool _shouldMonitor;
    private int _captureGeneration;
    private int _restartScheduled;

    private int _restarting;

    private int _monitorGeneration;
    private string _noiseLevelText = "等待检测...";
    private double _noiseLevelProgress;
    private bool _progressSeen;

    private double _lastPostedProgress = double.NaN;
    private bool _isMonitoring;
    private string _statusMessage = "";
    private NoiseLevel? _currentSegmentLevel;
    private NoiseLevel? _lastSegmentLevel;
    private int _activeDeviceId = -1;
    private string _activeDeviceName = "系统默认麦克风";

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
        _settings.PropertyChanged += OnSettingsChanged;
        if (WaveInCapture.DeviceCount == 0) _noiseLevelText = "×";
    }

    public event EventHandler<NoiseEventRaisedEventArgs>? NoiseEventRaised;

    public string NoiseLevelText
    {
        get => _noiseLevelText;
        private set
        {
            if (string.Equals(_noiseLevelText, value, StringComparison.Ordinal)) return;
            _noiseLevelText = value;
            OnPropertyChanged();
        }
    }

    public double NoiseLevelProgress
    {
        get => _noiseLevelProgress;
        private set
        {
            if (_progressSeen && Math.Abs(_noiseLevelProgress - value) < 1e-6) return;
            _progressSeen = true;
            _noiseLevelProgress = value;
            OnPropertyChanged();
        }
    }

    public bool IsMonitoring
    {
        get => _isMonitoring;
        private set
        {
            if (_isMonitoring == value) return;
            _isMonitoring = value;
            OnPropertyChanged();
        }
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

    public int ActiveDeviceId
    {
        get => _activeDeviceId;
        private set
        {
            if (_activeDeviceId == value) return;
            _activeDeviceId = value;
            OnPropertyChanged();
        }
    }

    public string ActiveDeviceName
    {
        get => _activeDeviceName;
        private set
        {
            if (string.Equals(_activeDeviceName, value, StringComparison.Ordinal)) return;
            _activeDeviceName = value;
            OnPropertyChanged();
        }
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

    public void RestartMonitoring()
    {
        if (!_shouldMonitor) return;

        lock (_audioGate)
        {
            Interlocked.Increment(ref _monitorGeneration);
            StopMonitoringInternal();
            StartMonitoringInternal();
        }
    }

    private void StartMonitoringInternal()
    {
        lock (_audioGate)
        {
            StartMonitoringCore();
        }
    }

    private void StartMonitoringCore()
    {
        try
        {
            var count = Math.Max(0, WaveInCapture.DeviceCount);
            var bufferMs = (int)Math.Clamp(_settings.SamplingIntervalSeconds * 1000, 100, 1000);
            var preferred = _settings.MicrophoneDeviceId;
            var preferredName = _settings.MicrophoneDeviceName?.Trim();
            var candidates = new List<int>();
            void AddCandidate(int id)
            {
                if (!candidates.Contains(id)) candidates.Add(id);
            }

            if (!string.IsNullOrWhiteSpace(preferredName))
            {
                if (preferred >= 0 && preferred < count
                    && string.Equals(WaveInCapture.GetDeviceName(preferred), preferredName, StringComparison.Ordinal))
                    AddCandidate(preferred);

                for (var i = 0; i < count; i++)
                    if (string.Equals(WaveInCapture.GetDeviceName(i), preferredName, StringComparison.Ordinal))
                        AddCandidate(i);
            }

            if (preferred >= 0 && preferred < count) AddCandidate(preferred);
            AddCandidate(-1);
            for (var i = 0; i < count; i++) AddCandidate(i);

            foreach (var idx in candidates)
            {
                WaveInCapture? wi = null;
                try
                {
                    var captureGeneration = Interlocked.Increment(ref _captureGeneration);
                    wi = new WaveInCapture();
                    _waveIn = wi;
                    var deviceId = idx < 0 ? uint.MaxValue : (uint)idx;
                    var capture = wi;
                    _lastPostedProgress = double.NaN;
                    _progressSeen = false;
                    NoiseLevelText = "等待检测...";
                    IsMonitoring = true;
                    _lastDataReceived = DateTime.Now;
                    ActiveDeviceId = idx;
                    ActiveDeviceName = WaveInCapture.GetDeviceName(idx);
                    wi.Start(deviceId, bufferMs,
                        (buffer, bytes) =>
                        {
                            OnDataAvailable(capture, buffer, bytes, captureGeneration);
                        },
                        ex => OnRecordingStopped(capture, ex, captureGeneration));
                    return;
                }
                catch
                {
                    if (ReferenceEquals(_waveIn, wi)) _waveIn = null;
                    try { wi?.Dispose(); } catch { /* 打开失败多为设备被占用或已拔出，释放再抛错也只需放弃该候选 */ }
                }
            }

            IsMonitoring = false;
            StatusMessage = "无法打开任何麦克风";
            NoiseLevelText = "×";
            ActiveDeviceId = -1;
            ActiveDeviceName = "无法打开麦克风";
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
        WaveInCapture? wi;
        int generation;

        lock (_audioGate)
        {
            generation = Interlocked.Increment(ref _captureGeneration);
            wi = _waveIn;
            _waveIn = null;

            if (Dispatcher.UIThread.CheckAccess()) IsMonitoring = false;
            else Dispatcher.UIThread.Post(() =>
            {
                if (generation == Volatile.Read(ref _captureGeneration))
                    IsMonitoring = false;
            });
        }

        if (wi == null) return;

        _ = Task.Run(() =>
        {
            try { wi.Dispose(); } catch { /* 停止采集时设备可能已拔出或句柄已释放，Dispose 抛错不影响本次停止 */ }
        });
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginSettings.MicrophoneDeviceId)
            or nameof(PluginSettings.MicrophoneDeviceName))
            ScheduleRestartMonitoring();
    }

    private void ScheduleRestartMonitoring()
    {
        if (!_shouldMonitor) return;
        if (Interlocked.Exchange(ref _restartScheduled, 1) != 0) return;

        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref _restartScheduled, 0);
                RestartMonitoring();
            });
        }
        catch
        {
            Interlocked.Exchange(ref _restartScheduled, 0);
        }
    }

    private void OnRecordingStopped(WaveInCapture capture, Exception? exception, int generation)
    {
        if (!ReferenceEquals(capture, Volatile.Read(ref _waveIn))) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(capture, Volatile.Read(ref _waveIn))
                || generation != Volatile.Read(ref _captureGeneration))
                return;

            IsMonitoring = false;
            if (exception != null)
            {
                StatusMessage = $"录音异常: {exception.Message}";
                NoiseLevelText = "×";
            }
        });
    }

    private void OnDataAvailable(WaveInCapture capture, byte[] buffer, int bytesRecorded, int generation)
    {
        if (!_shouldMonitor) return;

        lock (_processGate)
        {
            if (!_shouldMonitor
                || generation != Volatile.Read(ref _captureGeneration)
                || !ReferenceEquals(capture, Volatile.Read(ref _waveIn)))
                return;

            _lastDataReceived = DateTime.Now;
            if (bytesRecorded == 0) return;

            ProcessAudio(buffer, bytesRecorded);
        }
    }

    private void ProcessAudio(byte[] buffer, int bytesRecorded)
    {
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
        catch
        {
            // 单帧音频解析或事件判定失败只影响当帧展示，下一帧数据会继续正常处理。
        }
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
                    try { if (File.GetLastWriteTime(old) < cutoff) File.Delete(old); } catch { /* 旧日志可能正被查看器占用或已被删除，跳过它继续清理其余日志 */ }
                }
            }
            catch
            {
                // 过期日志清理只是附带维护，枚举或删除失败时新日志仍照常创建。
            }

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
        catch
        {
            // 日志文件创建失败（目录不可写、磁盘满等）只影响调试日志，分贝检测本身继续运行。
        }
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
            try { _logWriter?.Flush(); _logWriter?.Dispose(); } catch { /* 写入器可能已损坏或文件被占用，无论是否抛错都要置空并结束本次记录 */ }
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
        catch
        {
            // 删除不合格日志失败（如文件被占用）只是多保留一份日志，不影响采集。
        }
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
            // 日志滚动失败只影响单文件大小，下次写入达到阈值时会再次尝试滚动。
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public void Dispose()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        StopMonitoring();
        GC.SuppressFinalize(this);
    }
}
