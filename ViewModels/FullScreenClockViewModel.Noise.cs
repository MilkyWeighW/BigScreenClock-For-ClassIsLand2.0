// =============================================================================
// FullScreenClockViewModel（partial）— 噪音统计、音量条、计数片段与「正在记录」
// 职责：分贝服务的属性/事件转发、计数冷却与保护期判定、音量条五档动画与文字高亮、
// 左下角计数片段（课程名/一般/吵闹/保护提示）与「正在记录」提示的增量刷新。
// 本类按职责拆成 6 个 partial 文件（同一 namespace，均声明 partial class + INotifyPropertyChanged）：
//   FullScreenClockViewModel.cs                   核心：字段、构造、基础属性、设置变更、主题与外观
//   FullScreenClockViewModel.Lifecycle.cs         窗口生命周期、定时器与每秒刷新循环
//   FullScreenClockViewModel.Course.cs            课表加载、课程定位与打铃时间
//   FullScreenClockViewModel.Noise.cs             噪音统计、音量条、计数片段与「正在记录」
//   FullScreenClockViewModel.Reminders.cs         提醒面板、天气/预警数据、地震提醒
//   FullScreenClockViewModel.ReminderLayout.cs    提醒首行合并布局与颜文字副标题
// 成员只是原样搬移（未改逻辑/可见性/命名），每个字段/成员只在一处声明。
// =============================================================================

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Timers;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using ClassIsland.Core;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Icons;
using ClassIsland.Core.Models.Components;
using ClassIsland.Shared.Enums;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.NoiseDetection;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.Views;
using Microsoft.Extensions.DependencyInjection;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel : INotifyPropertyChanged
{
    /// <summary>
    /// 分贝属性变更：仅转发显示属性给全屏界面绑定。计数由持续事件驱动（NoiseEventRaised）。
    /// </summary>
    private void OnDecibelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        switch (args.PropertyName)
        {
            case nameof(DecibelMeterService.NoiseLevelProgress):
                // 采样得到新的目标进度 → 交给动画平滑逼近（文字/高亮由动画帧在跨档位时刷新）
                _targetProgress = _decibelService.NoiseLevelProgress;
                StartProgressAnimation();
                break;
            case nameof(DecibelMeterService.IsMonitoring):
            case nameof(DecibelMeterService.NoiseLevelText):
                // 监测开关 / 错误提示文字变化 → 直接刷新右侧文字（如「未检测到麦克风」「等待检测…」）
                OnPropertyChanged(nameof(NoiseLevelText));
                OnPropertyChanged(nameof(NoiseLevelFillBrush));
                OnPropertyChanged(nameof(NoiseLevelTextBrush));
                // 没在监测时五档分段条整条等宽全灰（「未开始」形态），开关一拨就要重算
                UpdateVolumeSegments();
                break;
            case nameof(DecibelMeterService.CurrentSegmentLevel):
                UpdateRecording();
                break;
        }
    }

    /// <summary>
    /// 持续事件（一般/吵闹）→ 计数。事件在音频线程引发，这里调度到 UI 线程。
    /// 事件等级已由探测器按段内一般/吵闹占比判定，计数层只应用 冷却/保护 规则。
    /// </summary>
    private void OnNoiseEventRaised(object? sender, NoiseEventRaisedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var decision = _counter.OnEvent(e.Level, IsInProtection());
            if (decision != CountDecision.None)
                UpdateNoisyDisplay();
        });
    }

    /// <summary>
    /// 是否处于「上课初期保护」窗口。起点优先用课表里当前课的实际开始时间：
    /// 大屏可能在上课中途才打开，CI 的时段事件没重发过，_classStartTime 会停在 default 或上一节课，
    /// 拿它算就会把保护窗口从打开大屏那一刻重新开始（用户反馈的 bug）。
    /// 课表查不到时退回 CI 事件给过的开始时间；两者都没有就不保护（没有依据就别凭空压着不计数）。
    /// </summary>
    private bool IsInProtection()
    {
        if (!_settings.SkipFirst3Min) return false;
        // 起点优先级：CI 课程服务给的当前时间点 → 课表里当前的课 → CI 事件给过的开始时间。
        // 都不要「打开大屏的时刻」这种兜底——那正是旧版保护期从打开时刻重算的 bug。
        var start = LookupCiClassStart()
                    ?? LookupCurrentClassStart()
                    ?? (_classStartTime == default ? (DateTime?)null : _classStartTime);
        if (start is null) return false;
        return (NowVirtual - start.Value).TotalSeconds < _settings.SkipFirstMinutes * 60;
    }

    /// <summary>音量条当前显示的进度（0-100）：由动画向采样得到的目标进度平滑逼近，绑到进度条 Value。</summary>
    public double AnimatedProgress
    {
        get => _animatedProgress;
        private set { _animatedProgress = value; OnPropertyChanged(); }
    }
    private double _animatedProgress;
    private double _targetProgress;
    private DispatcherTimer? _progressAnimTimer;

    /// <summary>统一档位索引（0-4）：轨道位置、五档高亮、右侧状态文字全部由 AnimatedProgress 反推，条和字永远同源。</summary>
    private int CurrentSlot => LevelSlotCalculator.SlotFromProgress(AnimatedProgress);

    /// <summary>右侧状态文字：正常监测时按当前档位查表（与条同源）；无麦克风/出错时显示 Service 的提示文字。</summary>
    public string NoiseLevelText => _decibelService.IsMonitoring ? SlotNames[CurrentSlot] : _decibelService.NoiseLevelText;

    /// <summary>右侧状态文字的颜色：按当前档位取「已达到」色（随主题换），与下方五档文字同源。</summary>
    // 1.5.0：档位文字也走主题色（亮度随档位提升），与音量条、计数一致。
    public IBrush NoiseLevelTextBrush => VolumeAccentBrushForStage(CurrentSlot + 1);

    /// <summary>音量条五档文字集合（安静/良好/一般/吵闹/嘈杂）。</summary>
    public ObservableCollection<NoiseLevelSlotItem> NoiseLevelSlots => _noiseLevelSlots;

    /// <summary>音量条轨道填充色：随当前档位可变（绿→黄→红），取缓存的画刷实例。</summary>
    public IBrush NoiseLevelFillBrush => SlotBrushes[CurrentSlot];

    /// <summary>音量条轨道底色 / 课程进度带 track 底色（随主题翻转，与进度带共用同一画刷实例）。</summary>
    public IBrush NoiseLevelTrackBrush => Chrome.VolumeTrack;

    /// <summary>档位变化时：刷新当前档位文字高亮 + 轨道填充色 + 右侧状态文字（全部同一档位源）。</summary>
    private void UpdateNoiseLevelSlots()
    {
        var slot = CurrentSlot;
        for (var i = 0; i < _noiseLevelSlots.Count; i++)
            _noiseLevelSlots[i].IsCurrent = i == slot;
        OnPropertyChanged(nameof(NoiseLevelText));
        OnPropertyChanged(nameof(NoiseLevelFillBrush));
        OnPropertyChanged(nameof(NoiseLevelTextBrush));
        UpdateVolumeSegments();
    }

    /// <summary>收到新的采样目标进度：启动（或保持）动画，让条平滑逼近目标。</summary>
    private void StartProgressAnimation()
    {
        if (_progressAnimTimer == null)
        {
            _progressAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _progressAnimTimer.Tick += OnProgressAnimTick;
        }
        if (!_progressAnimTimer.IsEnabled)
            _progressAnimTimer.Start();
    }

    /// <summary>
    /// 动画帧：把 AnimatedProgress 向目标指数逼近（无过冲），条在两个采样点之间平滑滑动；
    /// 只在跨过档位边界时刷新文字/高亮/填充色，其余帧只动进度条。
    /// </summary>
    private void OnProgressAnimTick(object? sender, EventArgs e)
    {
        var prevSlot = CurrentSlot;
        var delta = _targetProgress - AnimatedProgress;
        if (Math.Abs(delta) < 0.2)
        {
            AnimatedProgress = _targetProgress;
            _progressAnimTimer!.Stop();
        }
        else
        {
            AnimatedProgress += delta * 0.5;   // 指数平滑，视觉上匀速滑动
        }
        if (CurrentSlot != prevSlot)
            UpdateNoiseLevelSlots();
    }

    /// <summary>
    /// 计数区域的分段显示：课程名/一般（黄）/吵闹（红）/保护提示。
    /// </summary>
    public ObservableCollection<NoisyDisplaySegment> NoisyDisplaySegments { get; } = new();

    // ===== 「正在记录」提示（段起算后实时显示，一般黄 / 吵闹红） =====

    private bool _isRecordingVisible;
    private string _recordingText = "";
    private IBrush _recordingForeground = CountNormalBrush;

    /// <summary>当前主题下的「正在记录」提示色（换主题时由 <see cref="RefreshSemanticColors"/> 重算）。</summary>
    private void RefreshRecordingColor()
    {
        if (!IsRecordingVisible) return;
        RecordingForeground = RecordingText.Contains("吵闹") ? CountNoisy : CountNormal;
    }

    /// <summary>是否显示「正在记录」提示（有段且已起算、上课中）。</summary>
    public bool IsRecordingVisible
    {
        get => _isRecordingVisible;
        set
        {
            if (_isRecordingVisible == value) return;
            _isRecordingVisible = value;
            OnPropertyChanged();
            NotifyRecordingPlacement();
            // 「正在记录」出现/消失会改变计数行的宽度与含义：计数片段重算
            UpdateNoisyDisplay();
        }
    }

    /// <summary>
    /// 「正在记录」提示的位置：平时在音量条标题行的正中间（左边「教室音量」、右边当前档位，
    /// 中间正好空着）；音量条被关掉时回退到左下角计数行。两处共用一个 <see cref="RecordingText"/>，
    /// 可见性互补 —— Avalonia 的绑定做不了 AND 与取反，所以在 VM 里算好。
    ///
    /// 为什么占「标题行」而不是另起一行：它一出现/消失，那一整行（连玻璃）的尺寸都会变，
    /// 得重烘一块玻璃，看着就是「没有过渡、直接闪一下」。塞进本来就空着的中间，
    /// 出现/消失一个像素都不挪，一次都不用重烘。
    ///
    /// 为什么不留在计数行：它原本和计数片段共处一个「只缩不放大」的 Viewbox，
    /// 计数一变长就把整行连它一起缩小（字号忽大忽小）。挪出来以后两边互不相干。
    /// </summary>
    public bool RecordingInMeterTitle => IsRecordingVisible && ShowDecibelMeter;

    /// <summary>见 <see cref="RecordingInMeterTitle"/>：音量条关掉时「正在记录」回到计数行。</summary>
    public bool RecordingInCounter => IsRecordingVisible && !ShowDecibelMeter;

    private void NotifyRecordingPlacement()
    {
        OnPropertyChanged(nameof(RecordingInMeterTitle));
        OnPropertyChanged(nameof(RecordingInCounter));
    }

    /// <summary>「正在记录：一般」/「正在记录：吵闹」。</summary>
    public string RecordingText
    {
        get => _recordingText;
        set { _recordingText = value; OnPropertyChanged(); }
    }

    /// <summary>提示颜色：一般=黄，吵闹=红。</summary>
    public IBrush RecordingForeground
    {
        get => _recordingForeground;
        set { _recordingForeground = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 根据检测器的实时段归属刷新「正在记录」提示。
    /// 仅在计数可见、上课时段、且不在上课初期保护期内显示；段起算前/段结束后隐藏。
    /// （保护期内本来就不计数，再挂个「正在记录」会误导同学）
    /// </summary>
    private void UpdateRecording()
    {
        var seg = _decibelService.CurrentSegmentLevel;
        bool show = seg.HasValue && _settings.ShowNoisyCounter
            && !_isInBreak && !string.IsNullOrEmpty(_currentClassName)
            && !IsInProtection();
        IsRecordingVisible = show;
        if (!show) return;
        var noisy = seg == NoiseLevel.Noisy;
        RecordingText = noisy ? "正在记录：吵闹" : "正在记录：一般";
        RecordingForeground = noisy ? CountNoisy : CountNormal;
    }

    /// <summary>左下角计数与「正在记录」提示的字号（设置项）。</summary>
    public int CountFontSize
    {
        get => _countFontSize;
        set { _countFontSize = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 构建计数区域分段（课程名/一般黄/吵闹红/保护提示）。
    /// 只在上课期间显示；课间/非上课时段内部仍可记录，但显示隐藏。
    /// </summary>
    private List<NoisyDisplaySegment> BuildNoisySegments()
    {
        var list = new List<NoisyDisplaySegment>();
        if (!_settings.ShowNoisyCounter) return list;

        // 课间或非上课（无当前课程）时段：隐藏计数显示
        if (_isInBreak) return list;
        if (string.IsNullOrEmpty(_currentClassName)) return list;

        // 课程名不是「数据」而是标签，用主题正文色（白/黑）。
        // 着色只留给一般/吵闹的计数，否则一整行都是荧光黄，浅底上整行读不出来。
        // 课程信息正显示着时就不再重复写一遍课名：正中那行已经写着「当前课程为 X」，
        // 左边再来一遍既啰嗦，又把大半列宽占掉（课程信息一长，计数就被列宽裁掉）。
        if (!ShowCourseInfo)
            list.Add(new NoisyDisplaySegment { Text = _currentClassName, Foreground = Chrome.TextPrimary });
        AddNoisyCountSegments(list);
        return list;
    }

    /// <summary>追加一般/吵闹计数段（计数为 0 时按设置显示保护提示或「暂未记录」）。</summary>
    private void AddNoisyCountSegments(List<NoisyDisplaySegment> list)
    {
        if (_counter.NormalCount > 0 || _counter.NoisyCount > 0)
        {
            if (_counter.NormalCount > 0)
                list.Add(new NoisyDisplaySegment { Text = $"  一般 {_counter.NormalCount} 次", Foreground = CountNormal, Kind = 1 });
            if (_counter.NoisyCount > 0)
                list.Add(new NoisyDisplaySegment { Text = $"  吵闹 {_counter.NoisyCount} 次", Foreground = CountNoisy, Kind = 2 });
        }
        else if (_settings.SkipFirst3Min)
        {
            // 保护期起点与 IsInProtection 同源：按当前课的实际开始时间算。
            // 大屏在上课中途打开时不能从打开时刻重新计时；课表查不到（不在上课）就退回 CI 事件值。
            var start = LookupCurrentClassStart()
                        ?? (_classStartTime == default ? (DateTime?)null : _classStartTime);
            var limit = Math.Max(0, _settings.SkipFirstMinutes * 60);
            var elapsed = start is null ? int.MaxValue : (int)(NowVirtual - start.Value).TotalSeconds;
            // 夹到 [0, limit]：用户手动调过时间、或课表开始时间落在「未来」时 elapsed 会是负数，
            // 不夹的话倒计时会算出 111:23 这种离谱数字（还会把计数行撑宽、被 Viewbox 缩成小字）。
            var remaining = start is null ? 0 : Math.Clamp(limit - elapsed, 0, limit);
            if (remaining > 0)
                list.Add(new NoisyDisplaySegment
                {
                    Text = $"上课初期保护中（{remaining / 60}:{remaining % 60:D2} 后开始记录）",
                    Icon = IconGlyph.Of(LucideIconKind.Hourglass),
                    Foreground = Chrome.TextPrimary,
                });
            // 保护期结束又还没有任何记录：计数行就留空。
            // 「暂未记录到吵闹」改成鼠标靠近时才出现的一行小字（见 ShowNoiseIdleHint），
            // 不能再常驻在这里——它既占宽（把课程名挤到列外），又和右边的「正在记录」自相矛盾。
        }
    }

    /// <summary>计数片段签名用的可复用缓冲（每秒拼一次，避免 LINQ + 多次字符串分配）。</summary>
    private readonly System.Text.StringBuilder _noisySignatureBuilder = new();

    private void UpdateNoisyDisplay()
    {
        var segments = BuildNoisySegments();
        // 签名只用来判断「内容有没有变」。以前是按画刷引用比较颜色类别，而计数色每次都是
        // 新建的 SolidColorBrush，引用永远不相等 → 类别恒为「其它」，颜色变了却判不出。
        // 现在由片段自带 Kind（普通文字 / 一般计数 / 吵闹计数），与画刷实例无关。
        var builder = _noisySignatureBuilder;
        builder.Clear();
        foreach (var segment in segments)
            builder.Append(segment.Text).Append(':').Append(segment.Icon).Append(':').Append(segment.Kind).Append('|');

        var signature = builder.ToString();
        if (signature == _noisyDisplaySignature) return;

        _noisyDisplaySignature = signature;

        // 增量同步：复用现有片段只改文字/颜色/图标，不清空重建。
        // 清空重建会把鼠标下的 TextBlock 整链移除重建、触发 PointerExited/Entered 循环，
        // 导致上课初期保护期间每秒刷新时记录规则 Popup 一秒闪一次。
        for (var i = 0; i < NoisyDisplaySegments.Count && i < segments.Count; i++)
        {
            NoisyDisplaySegments[i].Text = segments[i].Text;
            NoisyDisplaySegments[i].Icon = segments[i].Icon;
            NoisyDisplaySegments[i].Foreground = segments[i].Foreground;
            NoisyDisplaySegments[i].Kind = segments[i].Kind;
        }
        while (NoisyDisplaySegments.Count < segments.Count)
            NoisyDisplaySegments.Add(segments[NoisyDisplaySegments.Count]);
        while (NoisyDisplaySegments.Count > segments.Count)
            NoisyDisplaySegments.RemoveAt(NoisyDisplaySegments.Count - 1);
    }

    // ===== 音量细线（安静/良好/一般/吵闹/嘈杂 五段） =====

    /// <summary>分段数 = 五档，与 <see cref="NoiseLevelDisplay.SlotNames"/> 一一对应。</summary>
    private const int VolumeSegmentCount = 5;

    /// <summary>
    /// 未到档位的段只画极淡的灰（#3b3b5c 的 20% 透明度，即 #333b3b5c）：
    /// 整条看起来像一根细线，而不是有底色的轨道；真正有颜色的只有已到/当前档位。
    /// </summary>
    private static readonly IBrush VolumeSegmentPendingBrush = new SolidColorBrush(Color.Parse("#333b3b5c"));

    private ObservableCollection<VolumeSegmentItem>? _volumeSegments;

    /// <summary>
    /// 音量细线的 5 个数据段（安静/良好/一般/吵闹/嘈杂）。
    /// 视图按这份集合生成 Border（段内无文字）；宽度权重 / 底色由 <see cref="UpdateVolumeSegments"/> 原地更新，
    /// 绑定 + Transitions 负责平滑过渡。懒初始化：静态字段的初始化顺序跨 partial 文件不保证，
    /// 放到第一次取用时创建，确保 <see cref="SlotNames"/> 已就绪。
    /// </summary>
    public ObservableCollection<VolumeSegmentItem> VolumeSegments
    {
        get
        {
            if (_volumeSegments is null)
            {
                _volumeSegments = BuildVolumeSegments();
                UpdateVolumeSegments();
            }
            return _volumeSegments;
        }
    }

    private static ObservableCollection<VolumeSegmentItem> BuildVolumeSegments()
    {
        var segments = new ObservableCollection<VolumeSegmentItem>();
        for (var i = 0; i < VolumeSegmentCount; i++)
        {
            segments.Add(new VolumeSegmentItem
            {
                CornerRadius = VolumeSegmentCornerRadius(i, VolumeSegmentCount),
            });
        }
        return segments;
    }


    /// <summary>
    /// 音量条填充色：主题色按当前档位提亮 —— **声音越大越亮**（1.4.3.0）。
    /// 与进度条共用 <see cref="ClockThemeApplier.ResolveProgressColor"/>，跟随 CI 强调色时一起变。
    /// stage 0（未监测）不画填充，调用方直接给轨道色。
    /// </summary>
    private IBrush VolumeAccentBrushForStage(int stage)
    {
        var accent = Color.Parse(ClockThemeApplier.ResolveProgressColor(_settings));
        var amount = Math.Clamp(0.15 + 0.10 * stage, 0, 0.75);
        var bright = Color.FromArgb(
            255,
            (byte)Math.Round(accent.R + (255 - accent.R) * amount),
            (byte)Math.Round(accent.G + (255 - accent.G) * amount),
            (byte)Math.Round(accent.B + (255 - accent.B) * amount));
        return new SolidColorBrush(bright);
    }

    /// <summary>音量条轨道色：主题色压暗 + 半透明，没到的那几段用它。</summary>
    private IBrush VolumeAccentTrackBrush
    {
        get
        {
            var accent = Color.Parse(ClockThemeApplier.ResolveProgressColor(_settings));
            var track = Color.FromArgb(
                90,
                (byte)Math.Round(accent.R * 0.55),
                (byte)Math.Round(accent.G * 0.55),
                (byte)Math.Round(accent.B * 0.55));
            return new SolidColorBrush(track);
        }
    }

    /// <summary>
    /// 把当前档位同步到 5 段（与右侧状态文字同一个档位源 CurrentSlot）：
    /// 已到（含当前）档位的段上该档位色并略微加宽（见 <see cref="VolumeSegmentWeight"/>），
    /// 没到的段只画极淡灰；没在监测时 stage = 0，整条等宽极淡（对应「未开始」形态）；
    /// 五档全部达到（stage = 5）时也等宽。
    /// </summary>
    private void UpdateVolumeSegments()
    {
        var segments = VolumeSegments;
        var stage = _decibelService.IsMonitoring ? CurrentSlot + 1 : 0;
        // 1.4.3.0：音量条只用主题色，靠**亮度**区分音量：
        // 声音越大（档位越高）填充越亮；轨道是同一主题色的压暗版。不再按五档各用一色。
        var fill = VolumeAccentBrushForStage(stage);
        var track = VolumeAccentTrackBrush;
        for (var i = 0; i < segments.Count; i++)
        {
            segments[i].Weight = VolumeSegmentWeight(i, stage, segments.Count);
            segments[i].Fill = i < stage ? fill : track;
        }
    }

    /// <summary>
    /// 段宽权重（等价 CSS flex-grow）。细线只有 7px 高，若照搬参考样式里「已到段 3/s」那套，
    /// 最静一档就会占掉 3/4 线长，看着不像「一根线」；这里收敛成：
    /// 未到段统一 1 份，已到段每段 1 + 1/s 份 → 彩色线长占比 = (s+1)/(T+1)，
    /// 随档位单调增长（T=5 时约 33% / 50% / 67% / 83% / 100%）。
    /// stage = 0（未监测）或 stage = T（全部达到）时全部等宽。
    /// </summary>
    private static double VolumeSegmentWeight(int index, int stage, int total)
    {
        if (stage <= 0 || stage >= total) return 1.0;
        return index < stage ? 1.0 + 1.0 / stage : 1.0;
    }

    /// <summary>
    /// 细线只在最外两段上圆角：首段圆左边、末段圆右边，中间段平接（等价 overflow:hidden 的胶囊）。
    /// 半径 3.5 = 线高 7 的一半，见 ClockSurface.axaml 里那条 7px 的 Grid。
    /// </summary>
    private static CornerRadius VolumeSegmentCornerRadius(int index, int count)
    {
        const double radius = 3.5;
        if (count <= 1) return new CornerRadius(radius);
        if (index == 0) return new CornerRadius(radius, 0, 0, radius);
        if (index == count - 1) return new CornerRadius(0, radius, radius, 0);
        return default;
    }
}

/// <summary>
/// 音量细线的一段：宽度权重、底色、圆角（段内没有文字）。
/// 视图侧绑定到 <see cref="Views.VolumeSegmentBorder"/>，属性变化由 Transitions 平滑过渡。
/// </summary>
public sealed class VolumeSegmentItem : INotifyPropertyChanged
{
    private double _weight = 1.0;
    private IBrush _fill = Brushes.Transparent;
    private CornerRadius _cornerRadius;

    /// <summary>段宽权重（等价 CSS flex-grow）：面板按各段权重分配总宽。</summary>
    public double Weight
    {
        get => _weight;
        set => Set(ref _weight, value);
    }

    /// <summary>段底色：已到档位用该档位色，未到只画极淡灰。</summary>
    public IBrush Fill
    {
        get => _fill;
        set => Set(ref _fill, value);
    }

    /// <summary>段的圆角（首段圆左、末段圆右，中间平接）。</summary>
    public CornerRadius CornerRadius
    {
        get => _cornerRadius;
        set => Set(ref _cornerRadius, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>
/// 计数区域的单个显示片段（带颜色，用于一般/吵闹不同色）。
/// 实现 INotifyPropertyChanged：UpdateNoisyDisplay 增量同步时只更新已存在项的文字/颜色，
/// 不清空重建列表（重建会触发鼠标下元素的 PointerExited/Entered 循环）。
/// </summary>
public class NoisyDisplaySegment : INotifyPropertyChanged
{
    /// <summary>片段类型：0 = 普通文字，1 = 一般计数，2 = 吵闹计数（只参与去重签名，不参与绘制）。</summary>
    public int Kind { get; set; }

    private string _text = "";
    public string Text
    {
        get => _text;
        set { if (_text != value) { _text = value; OnPropertyChanged(nameof(Text)); } }
    }

    // 兜底值：实际每个片段都由 VM 按主题显式给色（见 BuildNoisySegments）。
    // 这里以前是写死的荧光黄 #ffff44，浅底主题下漏改一处就是一整行看不见。
    private IBrush _foreground = Brushes.White;

    public IBrush Foreground
    {
        get => _foreground;
        set { if (!ReferenceEquals(_foreground, value)) { _foreground = value; OnPropertyChanged(nameof(Foreground)); } }
    }

    /// <summary>图标矢量字形（空 = 该片段不带图标，如「一般 2 次」纯文字）。</summary>
    private string _icon = "";
    public string Icon
    {
        get => _icon;
        set
        {
            if (_icon == value) return;
            _icon = value;
            OnPropertyChanged(nameof(Icon));
            OnPropertyChanged(nameof(HasIcon));
        }
    }

    public bool HasIcon => !string.IsNullOrEmpty(_icon);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
