using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.NoiseDetection;
using NAudio.Wave;

namespace LargeScreenClockRevived.Services;

/// <summary>持续事件已触发（后台音频线程引发，调用方需自行调度到 UI 线程）。</summary>
public sealed class NoiseEventRaisedEventArgs : EventArgs
{
    public NoiseLevel Level { get; }

    public NoiseEventRaisedEventArgs(NoiseLevel level)
    {
        Level = level;
    }
}

/// <summary>
/// 麦克风音量检测服务。使用 NAudio 采集音频，走 V2 检测管线：
/// 原始 RMS/峰值 → EMA 平滑 → 迟滞分级 → 持续判定 → 显示等级 + 持续事件。
/// 检测逻辑全部在音频采样线程执行，不依赖任何 UI Timer。
/// </summary>
public class DecibelMeterService : INotifyPropertyChanged, IDisposable
{
    private readonly PluginSettings _settings;
    private readonly NoiseEventDetector _detector = new();
    private WaveInEvent? _waveIn;
    private DateTime _lastDataReceived;
    private System.Timers.Timer? _watchdogTimer;
    /// <summary>「应当正在监听」的意图标记：StartMonitoring/StopMonitoring 维护，
    /// 不受设备自身 RecordingStopped 影响。系统睡眠唤醒后设备失效时，看门狗据此才能重启
    /// （此前看门狗只看 _isMonitoring，而设备失效会把它置 false，于是永远不再重启）。</summary>
    private bool _shouldMonitor;
    /// <summary>看门狗重启互斥标记（0=空闲，1=已排队/正在重启）。定时器周期重叠时用它
    /// 拦住重复 Post，避免同一轮数据中断被排出一串「停+启」把设备反复重建。</summary>
    private int _restarting;
    /// <summary>监控代次：每次 <see cref="StopMonitoring"/> 自增。已经排进 UI 队列的看门狗重启
    /// 一旦发现代次变了就放弃执行，保证「用户关掉监控之后，绝不因为一个迟到的排队动作把麦克风又打开」。</summary>
    private int _monitorGeneration;
    private string _noiseLevelText = "等待检测...";
    private double _noiseLevelProgress;

    /// <summary>上一次已经发给界面的进度（音频线程写、音频线程读）：没变就不排 UI 调度。</summary>
    private double _lastPostedProgress = double.NaN;
    private bool _isMonitoring;
    private string _statusMessage = "";
    private NoiseLevel? _currentSegmentLevel;
    private NoiseLevel? _lastSegmentLevel;

    // 调试日志
    private StreamWriter? _logWriter;
    private string? _logPath;
    private int _logLines;
    /// <summary>本文件第一行/最后一行的时刻，用于「记录跨度不足 N 分钟就删」的判定。</summary>
    private DateTime? _logFirstSample;
    private DateTime? _logLastSample;
    /// <summary>单个日志文件的硬上限（KB），超了就滚动新文件，防止一次开一晚上写出个巨无霸。
    /// 「按大小」的保留线比它高时以保留线为准，否则滚出来的文件会被当成不达标当场删掉。</summary>
    private const int LogRollSizeKb = 2048;

    private int LogRollThresholdKb =>
        _settings.LogKeepByDuration ? LogRollSizeKb : Math.Max(LogRollSizeKb, _settings.LogKeepMinKb);

    public DecibelMeterService(PluginSettings settings)
    {
        _settings = settings;
    }

    /// <summary>持续事件（一般/吵闹）已触发。Level 取值 Normal 或 Noisy。</summary>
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
            // 采样每 200ms 一次：值没变就别发通知，否则 VM 每秒要多做五次「启动动画」判断。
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

    /// <summary>
    /// 当前段起算后的实时归属（一般/吵闹），供「正在记录」提示显示；无段/未起算为 null。
    /// </summary>
    public NoiseLevel? CurrentSegmentLevel
    {
        get => _currentSegmentLevel;
        private set { _currentSegmentLevel = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 开始监听。优先用系统默认输入设备（WinMM 的 WAVE_MAPPER = -1），失败再按枚举顺序逐台尝试。
    /// </summary>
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
            int count = WaveInEvent.DeviceCount;
            if (count == 0)
            {
                NoiseLevelText = "未检测到麦克风";
                return;
            }

            // 默认设备是 WinMM 的 WAVE_MAPPER = -1，不是 0：0 只是「枚举到的第一台」。
            // 默认麦克风是 USB 耳麦时，-1 和 0 往往不是同一个设备，以前固定取 0 会录错来源。
            // 打开失败再按枚举顺序逐台试（设备休眠失效后看门狗重启时用得上）。
            // 缓冲时长 = 采样间隔：块越大采样越稀，越省性能、越不拖日志与大屏时钟。
            var bufferMs = (int)Math.Clamp(_settings.SamplingIntervalSeconds * 1000, 100, 1000);
            var candidates = new List<int> { -1 };
            candidates.AddRange(Enumerable.Range(0, count));
            foreach (var idx in candidates)
            {
                WaveInEvent? wi = null;
                try
                {
                    wi = new WaveInEvent
                    {
                        DeviceNumber = idx,
                        WaveFormat = new WaveFormat(44100, 16, 1),
                        BufferMilliseconds = bufferMs
                    };
                    wi.DataAvailable += OnDataAvailable;
                    wi.RecordingStopped += OnRecordingStopped;
                    wi.StartRecording();
                    _waveIn = wi;
                    // 走属性而不是字段：界面靠 IsMonitoring 的通知才把「等待检测...」
                    // 换成实时档位文字（刚进大屏时钟一直显示等待检测就是漏了这个通知）
                    IsMonitoring = true;
                    _lastDataReceived = DateTime.Now;
                    return;
                }
                catch
                {
                    // 这台打不开就试下一台，但**这一台的实例必须放掉**：只 catch 不清理的话，
                    // 失败路径上开出去的设备句柄与缓冲会一直挂着；看门狗每 5 秒重启一轮，
                    // 设备被人占着的时候就会一轮攒一个，越攒越多。
                    try { wi?.StopRecording(); } catch { }
                    try { wi?.Dispose(); } catch { }
                }
            }

            NoiseLevelText = "无法打开任何麦克风";
        }
        catch (Exception ex)
        {
            IsMonitoring = false;
            NoiseLevelText = $"麦克风错误: {ex.Message}";
        }
    }

    /// <summary>
    /// 看门狗：只要还处于「应当监听」状态，一旦超过 5 秒没收到音频数据就整条链路重启。
    /// 睡眠唤醒后设备句柄失效是典型场景——此时必须重建 WaveInEvent，光对老实例
    /// StartRecording 是救不回来的；重启失败（设备还没醒）就下一个周期继续试，直到有数据为止。
    /// </summary>
    private void StartWatchdog()
    {
        _watchdogTimer?.Dispose();
        _watchdogTimer = new System.Timers.Timer(5000);
        _watchdogTimer.Elapsed += (_, _) =>
        {
            if (!_shouldMonitor) return;
            if (_isMonitoring && (DateTime.Now - _lastDataReceived).TotalSeconds <= 5) return;

            // 已经有一轮重启在排队/正在跑：不重复排队。否则每 5 秒的周期会在设备迟迟
            // 起不来时叠出一串「停+启」，既白费设备句柄又可能和新设备互相踩。
            if (Interlocked.Exchange(ref _restarting, 1) != 0) return;

            // 记下当前代次：排队期间只要 StopMonitoring 过，代次就对不上，排队动作直接作废。
            var generation = Volatile.Read(ref _monitorGeneration);

            System.Diagnostics.Debug.WriteLine("[DecibelMeter] 看门狗检测到数据中断，重启音频");
            try
            {
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        // Post 之后、执行之前用户可能已经关掉监控：关了就绝不复活。
                        if (!_shouldMonitor || generation != Volatile.Read(ref _monitorGeneration)) return;

                        StopMonitoringInternal();

                        // 停旧设备期间又关掉监控（或又重开了一轮）：不再拉起，避免留下没人管的监听。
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
                // 派发失败（如 Dispatcher 已关闭）也要把名额还回去，否则后续再也排不进重启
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
        // 先抬代次再置意图：已经排进 UI 队列的看门狗重启会看到代次不符而放弃，不会把监听重新拉起来
        Interlocked.Increment(ref _monitorGeneration);
        _shouldMonitor = false;
        StopWatchdog();
        StopMonitoringInternal();

        // 日志文件的 Flush/Dispose 与保留规则判断（可能删文件）也在磁盘上做：放后台，
        // 别让退出淡出等它（_logGate 会保证与日志泵互斥）。
        _ = Task.Run(() => CloseLogWriter());
    }

    private void StopMonitoringInternal()
    {
        // 先把引用摘掉再停：这样本实例异步回来的 RecordingStopped 会被当成「过期事件」忽略掉
        // （见 OnRecordingStopped 的判断），不会把紧接着新建的那次监听状态带坏。
        var wi = _waveIn;
        _waveIn = null;

        // 属性通知可能发生在 UI 线程，也可能在插件收尾的非 UI 线程：按线程决定同步还是 Post。
        if (Dispatcher.UIThread.CheckAccess()) IsMonitoring = false;
        else Dispatcher.UIThread.Post(() => IsMonitoring = false);

        if (wi == null) return;

        // StopRecording/Dispose 会等 WinMM 的音频回调线程退出，可能阻塞几十到几百毫秒。
        // 退出大屏时这一段正好压在淡出动画上，用户感知就是「点退出卡一下」。
        // 引用已经摘掉、状态此刻就是「未在监听」，设备停止与释放交给线程池。
        _ = Task.Run(() =>
        {
            try { wi.StopRecording(); } catch { }
            try { wi.DataAvailable -= OnDataAvailable; } catch { }
            try { wi.RecordingStopped -= OnRecordingStopped; } catch { }
            try { wi.Dispose(); } catch { }
        });
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        // 只认当前这个实例：重启时旧设备的 RecordingStopped 是异步回来的，
        // 晚到时会把新设备的监听状态误置成「未在监听」，看门狗又据此不再重启——
        // 这正是「睡眠唤醒后音量条短暂恢复一下再彻底哑掉」的原因。
        if (!ReferenceEquals(sender, _waveIn)) return;

        _isMonitoring = false;   // 字段直写：看门狗在别的线程上立刻要读它
        // 音频线程不能直接发通知（绑定会在非 UI 线程上刷新），Post 回 UI 线程再发
        Dispatcher.UIThread.Post(() => IsMonitoring = false);
        if (e.Exception != null)
        {
            Dispatcher.UIThread.Post(() => StatusMessage = $"录音异常: {e.Exception.Message}");
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        // 已经停止（退出 / 最小化 / 看门狗重启中）：旧设备的迟到回调直接丢弃，
        // 别在退出淡出期间继续往 UI 线程推进度通知。
        if (!_shouldMonitor) return;

        _lastDataReceived = DateTime.Now;
        if (e.BytesRecorded == 0) return;

        try
        {
            int samples = e.BytesRecorded / 2;
            double sum = 0;
            double peak = 0;

            for (int i = 0; i < e.BytesRecorded; i += 2)
            {
                short sample16 = (short)(e.Buffer[i] | (e.Buffer[i + 1] << 8));
                double abs = Math.Abs(sample16 / 32768.0);
                sum += abs * abs;
                if (abs > peak) peak = abs;
            }

            double rawRms = Math.Sqrt(sum / samples);

            // 从设置实时同步检测器配置
            _detector.QuietThreshold = _settings.DecibelQuietThreshold;
            _detector.GoodThreshold = _settings.DecibelGoodThreshold;
            _detector.NormalThreshold = _settings.DecibelNormalThreshold;
            _detector.NoisyThreshold = _settings.DecibelNoisyThreshold;
            _detector.SustainSeconds = _settings.NoisySustainSeconds;
            _detector.FallWindowSeconds = _settings.FallWindowSeconds;

            // 按真实音频块时长传 dt（samples / 采样率），不假定固定 100ms，
            // 这样「持续判定时长」在现实时间上是准的
            double dtSeconds = _waveIn?.WaveFormat is { SampleRate: > 0 } wf
                ? samples / (double)wf.SampleRate
                : 0.1;
            var result = _detector.Process(rawRms, dtSeconds);

            // 显示：进度按 NoiseLevelDisplay 从检测器分级算出（与记录判定同源）。
            // 采样频率已由缓冲时长控制（默认每秒 5 次），每次采样直接把目标进度发给界面，
            // 条在两个采样点之间的滑动由 VM 的动画补平滑（这里不再节流，避免条看着一顿一顿）。
            var progress = NoiseLevelDisplay.ProgressOf(result.Level, result.SmoothedRms,
                _settings.DecibelGoodThreshold, _settings.DecibelNormalThreshold, _settings.DecibelNoisyThreshold);
            // 值没变就不排 UI 调度：静音或稳定噪声环境下，每秒 5 次空 Post 也会让绑定反复失效。
            // 注意首帧：_lastPostedProgress 初值是 NaN，而 NaN 参与的任何比较都是 false——
            // 只写 Math.Abs(...) > 0.01 会把第一次（也就永远没有第二次赋值）挡掉，进度条从此不动。
            if (double.IsNaN(_lastPostedProgress) || Math.Abs(progress - _lastPostedProgress) > 0.01)
            {
                _lastPostedProgress = progress;
                Dispatcher.UIThread.Post(() => NoiseLevelProgress = progress);
            }

            // 计数：段结束结算事件（事件等级已由探测器按段内占比判定）
            if (result.EventFired && result.EventLevel.HasValue)
            {
                NoiseEventRaised?.Invoke(this,
                    new NoiseEventRaisedEventArgs(result.EventLevel.Value));
            }

            // 「正在记录」实时状态：段归属变化（起算/切换/结束）时通知 UI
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

    // ===== 调试日志（开发工具，设置项开关） =====

    // 音频回调线程在写日志，UI 线程（停监测 / 拨开关 / 看门狗）在关日志，同一支 StreamWriter
    // 两头一起碰就是「写一半被 Dispose」。所有碰 _logWriter 的地方都走这把锁。
    private readonly object _logGate = new();

    /// <summary>日志行队列：音频回调线程只入队，真正的写盘交给后台泵（见 PumpLogQueueAsync）。</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _logQueue = new();

    /// <summary>后台泵是否在跑（0/1）。音频线程用 Interlocked 抢占，避免每块音频都排一个新任务。</summary>
    private int _logPumpBusy;

    /// <summary>日志行的内存队列上限：磁盘长期写不动时丢新行，别让内存无限涨。</summary>
    private const int LogQueueCapacity = 8 * 1024;

    private void EnsureLogWriter()
    {
        lock (_logGate) EnsureLogWriterLocked();
    }

    /// <summary>已持有 <see cref="_logGate"/> 时用这个。</summary>
    private void EnsureLogWriterLocked()
    {
        if (_logWriter != null) return;
        if (!_settings.EnableNoiseDebugLog) return;
        try
        {
            var dir = Plugin.ConfigFolder;
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);

            // 清理过期日志：删除超过保留天数（默认 3 天）的旧 NoiseDebugLog-*.csv，防止开了忘关堆积
            try
            {
                var cutoff = DateTime.Now.AddDays(-_settings.LogRetentionDays);
                foreach (var old in Directory.EnumerateFiles(dir, "NoiseDebugLog-*.csv"))
                {
                    try { if (File.GetLastWriteTime(old) < cutoff) File.Delete(old); } catch { }
                }
            }
            catch { }

            // 每次开始监测 = 一个新文件，命名规则与 ClassIsland 自身日志一致：
            // 开始记录的 年-月-日-时-分-秒（同秒冲突时追加 -1/-2…）。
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

    /// <summary>
    /// 文件开头记下这一轮用的各项参数。日志是隔几天才回看的，
    /// 没有这段就得回头猜当时阈值填的是多少，数据没法比对。
    /// </summary>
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

    /// <summary>关闭当前日志文件。judge = true 时按保留规则决定去留（见 TryDeleteUnqualifiedLog）。</summary>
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

    /// <summary>
    /// 保留规则：按设置里的「记录时长」或「文件大小」判断这份记录够不够格。
    /// 不够格（开着开关进出大屏时钟顺手录了几秒）就删掉，省得日志目录堆满废数据。
    /// 一行数据都没采到的文件不删——那往往是麦克风本身出了问题，留着有线索价值。
    /// </summary>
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
        // 音频回调线程只做「组一行 + 入队」：以前这里持锁写文件、每 20 行 Flush，
        // 还用 FileInfo.Length 查文件大小；磁盘一慢就拖住采样，音量条与持续判定都跟着抖。
        if (!_settings.EnableNoiseDebugLog)
        {
            // 开关中途关掉：把已经开着的文件结算掉（不必等下一轮监测）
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

        // 队列封顶：磁盘长期写不动时丢新行，别让内存无限涨。
        while (_logQueue.Count > LogQueueCapacity && _logQueue.TryDequeue(out _))
        {
        }

        if (Interlocked.Exchange(ref _logPumpBusy, 1) == 0)
            _ = Task.Run(PumpLogQueueAsync);
    }

    /// <summary>
    /// 日志泵：在线程池上把队列里的行写进文件。
    /// 建目录/删旧日志/查文件大小这些磁盘操作全在这里做，不再出现在音频回调线程上。
    /// </summary>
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

                // 入队与「队列已空」之间可能刚好来了新行：再确认一次，避免丢行。
                if (_logQueue.IsEmpty) return;
                await Task.Delay(10).ConfigureAwait(false);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _logPumpBusy, 0);

            // 收尾时恰好有新行入队：再拉一次泵。
            if (!_logQueue.IsEmpty && Interlocked.Exchange(ref _logPumpBusy, 1) == 0)
                _ = Task.Run(PumpLogQueueAsync);
        }
    }

    /// <summary>到了单文件硬上限就换新文件（换掉的这一份同样过保留规则）。调用方需持有 _logGate。</summary>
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
            // 查询大小失败：保持当前文件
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
