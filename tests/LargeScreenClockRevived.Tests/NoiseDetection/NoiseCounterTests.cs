using LargeScreenClockRevived.NoiseDetection;
using Xunit;

namespace LargeScreenClockRevived.Tests.NoiseDetection;

public sealed class NoiseCounterTests
{
    [Theory]
    [InlineData(NoiseLevel.Quiet, CountDecision.None, 0, 0)]
    [InlineData(NoiseLevel.Good, CountDecision.None, 0, 0)]
    [InlineData(NoiseLevel.Normal, CountDecision.CountNormal, 1, 0)]
    [InlineData(NoiseLevel.Noisy, CountDecision.CountNoisy, 0, 1)]
    public void OnEventCountsOnlyNormalAndNoisyLevels(
        NoiseLevel level,
        CountDecision expectedDecision,
        int expectedNormal,
        int expectedNoisy)
    {
        var counter = new NoiseCounter();

        var decision = counter.OnEvent(level, isProtected: false);

        Assert.Equal(expectedDecision, decision);
        Assert.Equal(expectedNormal, counter.NormalCount);
        Assert.Equal(expectedNoisy, counter.NoisyCount);
    }

    [Fact]
    public void BreakAndProtectedFlagsSkipCounting()
    {
        var counter = new NoiseCounter();
        counter.SetBreak(true);

        Assert.Equal(CountDecision.None, counter.OnEvent(NoiseLevel.Normal, isProtected: false));
        Assert.Equal(CountDecision.None, counter.OnEvent(NoiseLevel.Noisy, isProtected: false));

        counter.SetBreak(false);
        Assert.Equal(CountDecision.None, counter.OnEvent(NoiseLevel.Normal, isProtected: true));
        Assert.Equal(CountDecision.None, counter.OnEvent(NoiseLevel.Noisy, isProtected: true));
        Assert.Equal(0, counter.NormalCount);
        Assert.Equal(0, counter.NoisyCount);

        Assert.Equal(CountDecision.CountNormal, counter.OnEvent(NoiseLevel.Normal, isProtected: false));
        Assert.Equal(CountDecision.CountNoisy, counter.OnEvent(NoiseLevel.Noisy, isProtected: false));
        Assert.Equal(1, counter.NormalCount);
        Assert.Equal(1, counter.NoisyCount);
    }

    [Fact]
    public void StartNewClassResetsBothCounters()
    {
        var counter = new NoiseCounter();
        counter.OnEvent(NoiseLevel.Normal, isProtected: false);
        counter.OnEvent(NoiseLevel.Noisy, isProtected: false);

        counter.StartNewClass();

        Assert.Equal(0, counter.NormalCount);
        Assert.Equal(0, counter.NoisyCount);
        Assert.Equal(CountDecision.CountNoisy, counter.OnEvent(NoiseLevel.Noisy, isProtected: false));
        Assert.Equal(1, counter.NoisyCount);
    }
}
