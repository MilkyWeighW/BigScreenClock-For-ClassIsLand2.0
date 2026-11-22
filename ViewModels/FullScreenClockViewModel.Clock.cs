// =============================================================================
// FullScreenClockViewModel（partial）— 时钟拆分后的分段读数与毫秒 ticker
// 职责：
//   * 把 RefreshAll 每秒算出的整串时间（CurrentTime，"HH:mm:ss"）拆成 时/分/秒 三段；
//   * 用一个 33ms 的 DispatcherTimer 单独刷新毫秒（两位，百分秒），
//     并且只在「窗口真的显示着 + 毫秒组件启用」时跑 —— 大屏收起、最小化、关掉毫秒都立刻停，
//     不给 UI 线程留一个空转的定时器（反复开关大屏也不攒委托/计时器）。
// 为什么拆到这个 partial：核心文件只管字段/构造/外观，时间刷新循环在 Lifecycle；
// 毫秒这条独立的高频链路单独一处更清楚，也方便将来整体换成按帧驱动。
// =============================================================================

using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel
{
    /// <summary>毫秒刷新间隔：约 30fps。显示两位（百分秒）时看着够顺，又不给 UI 线程添负担。</summary>
    private static readonly TimeSpan MillisecondTickInterval = TimeSpan.FromMilliseconds(33);

    /// <summary>毫秒显示两位（百分秒 00~99）。</summary>
    private const int MillisecondDigits = 2;

    private DispatcherTimer? _millisecondTicker;

    private string _hourText = "00";
    private string _minuteText = "00";
    private string _secondText = "00";
    private string _millisecondText = "00";

    /// <summary>时钟「时」段（两位，如 "21"）。</summary>
    public string HourText
    {
        get => _hourText;
        set => SetProperty(ref _hourText, value);
    }

    /// <summary>时钟「分」段（两位，如 "03"）。</summary>
    public string MinuteText
    {
        get => _minuteText;
        set => SetProperty(ref _minuteText, value);
    }

    /// <summary>时钟「秒」段（两位，如 "07"）。</summary>
    public string SecondText
    {
        get => _secondText;
        set => SetProperty(ref _secondText, value);
    }

    /// <summary>时钟「毫秒」段（两位百分秒，如 "07"）；由 33ms ticker 刷新。</summary>
    public string MillisecondText
    {
        get => _millisecondText;
        set => SetProperty(ref _millisecondText, value);
    }

    /// <summary>
    /// 把整串时间拆成时/分/秒。CurrentTime 全插件只有 Lifecycle 的每秒刷新一处写入（"HH:mm:ss"），
    /// 这里按冒号切分而不是解析成 DateTime：不依赖区域格式，也不会在格式意外时抛异常。
    /// </summary>
    private void UpdateClockParts(string clockText)
    {
        var parts = clockText.Split(':');
        if (parts.Length >= 2)
        {
            HourText = parts[0];
            MinuteText = parts[1];
        }
        if (parts.Length >= 3) SecondText = parts[2];

        // 走到这里说明秒已经跳了：顺便核一次毫秒 ticker 该不该跑
        // （从任务栏点回窗口不会有属性通知，靠这条每秒一次的兜底恢复计时）。
        EnsureMillisecondTicker();
    }

    // ===== 毫秒 ticker =====

    /// <summary>
    /// 在核心构造函数里挂一次：窗口显隐（IsWindowVisible）与组件布局变化都能让 ticker 启停。
    /// 设置对象与 VM 都是长命单例，这两个订阅与进程同寿，不存在泄漏（ticker 本身停止时不再计时）。
    /// </summary>
    private void HookClockTicker()
    {
        PropertyChanged -= OnSelfPropertyChangedForClockTicker;
        PropertyChanged += OnSelfPropertyChangedForClockTicker;

        _settings.PropertyChanged -= OnSettingsPropertyChangedForClockTicker;
        _settings.PropertyChanged += OnSettingsPropertyChangedForClockTicker;

        EnsureMillisecondTicker();
    }

    private void OnSelfPropertyChangedForClockTicker(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsWindowVisible)) EnsureMillisecondTicker();
    }

    private void OnSettingsPropertyChangedForClockTicker(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // 组件的启用/显隐改动会被 PluginSettings 冒泡成一次 ComponentLayouts 通知
        if (e.PropertyName is nameof(PluginSettings.ComponentLayouts)) EnsureMillisecondTicker();
    }

    /// <summary>现在该不该跑毫秒 ticker：窗口真的显示着（不是最小化/收起）且「毫秒」组件启用。</summary>
    private bool NeedsMillisecondTicker
        => IsWindowVisible
           && _window is { IsVisible: true, WindowState: not WindowState.Minimized }
           && IsMillisecondComponentEnabled;

    /// <summary>
    /// 「毫秒」组件是否启用。用 TryGetValue 而不是 GetComponentLayout：后者在缺项时会补一份默认布局，
    /// 而这里每次布局变化都会问一遍，不该有副作用（启动时 EnsureComponentLayouts 已经补齐）。
    /// </summary>
    private bool IsMillisecondComponentEnabled
        => _settings.ComponentLayouts.TryGetValue("clockMs", out var layout)
           && layout is not null
           && layout.Enabled;

    /// <summary>按当前状态启停：需要就跑、不需要就停。窗口显隐、组件启停、每秒刷新都会调它。</summary>
    private void EnsureMillisecondTicker()
    {
        if (NeedsMillisecondTicker) StartMillisecondTicker();
        else StopMillisecondTicker();
    }

    /// <summary>
    /// 启动毫秒 ticker（幂等）。由 <see cref="EnsureMillisecondTicker"/> 在满足条件时调用；
    /// 也公开出来，方便生命周期部分在「窗口刚显示」时显式拉一下。
    /// </summary>
    public void StartMillisecondTicker()
    {
        if (!NeedsMillisecondTicker) return;

        if (_millisecondTicker is null)
        {
            _millisecondTicker = new DispatcherTimer { Interval = MillisecondTickInterval };
            _millisecondTicker.Tick += OnMillisecondTick;
        }

        if (!_millisecondTicker.IsEnabled) _millisecondTicker.Start();
        UpdateMillisecondText();   // 立刻显示当前毫秒，不用等第一个 Tick
    }

    /// <summary>停掉毫秒 ticker（幂等；停止后不再产生 Tick，也不持有额外资源）。</summary>
    public void StopMillisecondTicker()
    {
        if (_millisecondTicker is { IsEnabled: true }) _millisecondTicker.Stop();
    }

    private void OnMillisecondTick(object? sender, EventArgs e)
    {
        // 兜底：窗口被收起/最小化、或者毫秒组件被关掉时，下一拍就停，不等外部再来通知
        if (!NeedsMillisecondTicker)
        {
            StopMillisecondTicker();
            return;
        }

        UpdateMillisecondText();
    }

    private void UpdateMillisecondText()
    {
        // 读同一个统一时间源（CI 虚拟时间，含时间偏移），与秒/课程/打铃保持同一条时间轴。
        var millisecond = NowVirtual.Millisecond;
        MillisecondText = (millisecond / 10).ToString(
            new string('0', MillisecondDigits), CultureInfo.InvariantCulture);
    }
}
