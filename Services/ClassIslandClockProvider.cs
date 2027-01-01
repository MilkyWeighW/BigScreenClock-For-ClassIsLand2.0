using System.Diagnostics;
using ClassIsland.Core.Abstractions.Services;

namespace LargeScreenClockRevived.Services;

public sealed class ClassIslandClockProvider : IClockProvider
{
    private static readonly long CacheTicks = Math.Max(1, Stopwatch.Frequency * 15 / 1000);

    private readonly object _gate = new();
    private readonly Func<IExactTimeService?> _exactTimeResolver;
    private IExactTimeService? _exactTime;
    private bool _resolved;
    private bool _reportedError;
    private long _cachedAt;
    private DateTime _cachedNow;

    public ClassIslandClockProvider(IServiceProvider serviceProvider)
        : this(() => serviceProvider.GetService(typeof(IExactTimeService)) as IExactTimeService)
    {
    }

    public ClassIslandClockProvider(Func<IExactTimeService?> exactTimeResolver)
    {
        _exactTimeResolver = exactTimeResolver;
    }

    public DateTime GetNow(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var stamp = Stopwatch.GetTimestamp();
            if (_cachedAt != 0 && stamp - _cachedAt < CacheTicks)
                return _cachedNow;

            _cachedNow = ReadNow();
            _cachedAt = stamp;
            return _cachedNow;
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _exactTime = null;
            _resolved = false;
            _cachedAt = 0;
        }
    }

    private DateTime ReadNow()
    {
        try
        {
            if (!_resolved)
            {
                _resolved = true;
                _exactTime = _exactTimeResolver();
            }

            if (_exactTime is not null)
                return _exactTime.GetCurrentLocalDateTime();
        }
        catch (Exception ex)
        {
            _exactTime = null;
            if (!_reportedError)
            {
                _reportedError = true;
                Debug.WriteLine($"[ClassIslandClockProvider] 读取 CI 时间失败，回退本机时间：{ex.Message}");
            }
        }

        return DateTime.Now;
    }
}
