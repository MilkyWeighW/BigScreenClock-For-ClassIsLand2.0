using Avalonia.Threading;

namespace LargeScreenClockRevived.Services;

public sealed class NoiseLevelAnimator : IDisposable
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(33);
    private readonly DispatcherTimer _timer;
    private double _current;
    private double _target;
    private bool _disposed;

    public NoiseLevelAnimator()
    {
        _timer = new DispatcherTimer { Interval = TickInterval };
        _timer.Tick += OnTick;
    }

    public event Action<double>? ProgressChanged;

    public double Current => _current;

    public void SetTarget(double target)
    {
        if (_disposed) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetTarget(target));
            return;
        }

        _target = target;
        if (!_timer.IsEnabled) _timer.Start();
    }

    public void SnapTo(double value)
    {
        if (_disposed) return;
        _current = value;
        _target = value;
        ProgressChanged?.Invoke(_current);
    }

    public void Stop()
    {
        if (_timer.IsEnabled) _timer.Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var delta = _target - _current;
        if (Math.Abs(delta) < 0.2)
        {
            _current = _target;
            _timer.Stop();
        }
        else
        {
            _current += delta * 0.5;
        }

        ProgressChanged?.Invoke(_current);
    }
}
