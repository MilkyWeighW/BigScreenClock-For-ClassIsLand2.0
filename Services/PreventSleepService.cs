using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace LargeScreenClockRevived.Services;

public sealed class PreventSleepService : IPreventSleepService
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsDisplayRequired = 0x00000002;
    private const uint EsSystemRequired = 0x00000001;
    private static readonly TimeSpan ReapplyInterval = TimeSpan.FromMinutes(25);

    private DispatcherTimer? _reapplyTimer;
    private bool _active;
    private bool _disposed;

    public void Start()
    {
        if (_disposed) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Start);
            return;
        }

        _active = true;
        Apply();
        if (_reapplyTimer is not null) return;

        _reapplyTimer = new DispatcherTimer { Interval = ReapplyInterval };
        _reapplyTimer.Tick += (_, _) => Apply();
        _reapplyTimer.Start();
    }

    public void Stop()
    {
        if (_disposed) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Stop);
            return;
        }

        _active = false;
        _reapplyTimer?.Stop();
        _reapplyTimer = null;
        SetThreadExecutionState(EsContinuous);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private void Apply()
    {
        if (_active)
            SetThreadExecutionState(EsContinuous | EsDisplayRequired | EsSystemRequired);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);
}
