using System.ComponentModel;
using ClassIsland.Core.Abstractions.Services;
using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class ClassIslandClockProviderTests
{
    [Fact]
    public void UsesExactTimeServiceWhenAvailable()
    {
        var fixedNow = new DateTime(2026, 3, 2, 7, 30, 0);
        var provider = new ClassIslandClockProvider(() => new StubExactTimeService(fixedNow));

        Assert.Equal(fixedNow, provider.GetNow());
        Assert.Equal(fixedNow, provider.GetNow());
    }

    [Fact]
    public void FallsBackToLocalTimeWhenResolverReturnsNull()
    {
        var provider = new ClassIslandClockProvider(() => null);
        var before = DateTime.Now.AddSeconds(-1);
        var actual = provider.GetNow();
        var after = DateTime.Now.AddSeconds(1);

        Assert.InRange(actual, before, after);
    }

    [Fact]
    public void InvalidateAllowsReResolvingTimeSource()
    {
        var calls = 0;
        var fixedNow = new DateTime(2026, 3, 2, 7, 30, 0);
        var provider = new ClassIslandClockProvider(() =>
        {
            calls++;
            return new StubExactTimeService(fixedNow.AddMinutes(calls));
        });

        Assert.Equal(fixedNow.AddMinutes(1), provider.GetNow());
        provider.Invalidate();
        Assert.Equal(fixedNow.AddMinutes(2), provider.GetNow());
    }

    [Fact]
    public void ThrowsWhenCancellationRequested()
    {
        var provider = new ClassIslandClockProvider(() => null);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => provider.GetNow(cts.Token));
    }

    private sealed class StubExactTimeService : IExactTimeService
    {
        private readonly DateTime _now;

        public StubExactTimeService(DateTime now) => _now = now;

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { }
            remove { }
        }

        public event PropertyChangingEventHandler? PropertyChanging
        {
            add { }
            remove { }
        }

        public string SyncStatusMessage { get; set; } = "";

        public DateTime GetCurrentLocalDateTime() => _now;

        public void Sync()
        {
        }
    }
}
