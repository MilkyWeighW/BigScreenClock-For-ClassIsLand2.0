using System.Diagnostics;
using ClassIsland.Core.Abstractions.Services;
using Microsoft.Extensions.DependencyInjection;

namespace LargeScreenClockRevived.Services;

public static class CiTimeService
{

    private static readonly long CacheTicks = Math.Max(1, Stopwatch.Frequency * 15 / 1000);

    private static readonly object Gate = new();

    private static IServiceProvider? _provider;
    private static IExactTimeService? _exactTime;
    private static bool _resolved;
    private static bool _reportedError;
    private static long _cachedAt;
    private static DateTime _cachedNow;

    public static void Attach(IServiceProvider? provider)
    {
        lock (Gate)
        {
            _provider = provider;
            _exactTime = null;
            _resolved = false;
            _reportedError = false;
        }
    }

    public static void Invalidate()
    {
        lock (Gate)
        {
            _exactTime = null;
            _resolved = false;
            _cachedAt = 0;
        }
    }

    public static DateTime Now
    {
        get
        {
            lock (Gate)
            {
                var stamp = Stopwatch.GetTimestamp();
                if (_cachedAt != 0 && stamp - _cachedAt < CacheTicks) return _cachedNow;

                _cachedNow = ReadNow();
                _cachedAt = stamp;
                return _cachedNow;
            }
        }
    }

    private static DateTime ReadNow()
    {
        try
        {
            if (!_resolved)
            {
                _resolved = true;
                _exactTime = _provider?.GetService<IExactTimeService>();
            }

            if (_exactTime is not null) return _exactTime.GetCurrentLocalDateTime();
        }
        catch (Exception ex)
        {

            _exactTime = null;
            if (!_reportedError)
            {
                _reportedError = true;
                Debug.WriteLine($"[CiTimeService] 读取 CI 时间失败，回退本机时间：{ex.Message}");
            }
        }

        return DateTime.Now;
    }
}
