using LargeScreenClockRevived.NoiseDetection;
using Xunit;

namespace LargeScreenClockRevived.Tests.NoiseDetection;

public sealed class NoiseLevelDisplayTests
{
    [Fact]
    public void SlotNamesMatchDisplayLabels()
    {
        Assert.Equal(
            new[]
            {
                "\u5B89\u9759",
                "\u826F\u597D",
                "\u4E00\u822C",
                "\u5435\u95F9",
                "\u5608\u6742",
            },
            NoiseLevelDisplay.SlotNames);
        Assert.Equal(1.3, NoiseLevelDisplay.VeryNoisyFactor);
    }

    [Theory]
    [InlineData(NoiseLevel.Quiet, 100.0, 0)]
    [InlineData(NoiseLevel.Good, 100.0, 1)]
    [InlineData(NoiseLevel.Normal, 100.0, 2)]
    [InlineData(NoiseLevel.Noisy, 0.99, 3)]
    [InlineData(NoiseLevel.Noisy, 1.0, 3)]
    [InlineData(NoiseLevel.Noisy, 1.3, 4)]
    [InlineData(NoiseLevel.Noisy, 2.0, 4)]
    public void SlotOfMapsLevelsAndVeryNoisyThreshold(
        NoiseLevel level,
        double smooth,
        int expectedSlot)
    {
        Assert.Equal(expectedSlot, NoiseLevelDisplay.SlotOf(level, smooth, noisyThreshold: 1.0));
    }

    [Theory]
    [InlineData(NoiseLevel.Quiet, -1.0, 0.0)]
    [InlineData(NoiseLevel.Quiet, 0.0, 0.0)]
    [InlineData(NoiseLevel.Quiet, 0.5, 10.0)]
    [InlineData(NoiseLevel.Quiet, 1.0, 20.0)]
    [InlineData(NoiseLevel.Quiet, 2.0, 20.0)]
    [InlineData(NoiseLevel.Good, 0.0, 20.0)]
    [InlineData(NoiseLevel.Good, 1.0, 20.0)]
    [InlineData(NoiseLevel.Good, 1.5, 30.0)]
    [InlineData(NoiseLevel.Good, 2.0, 40.0)]
    [InlineData(NoiseLevel.Good, 3.0, 40.0)]
    [InlineData(NoiseLevel.Normal, 1.0, 40.0)]
    [InlineData(NoiseLevel.Normal, 2.0, 40.0)]
    [InlineData(NoiseLevel.Normal, 3.0, 50.0)]
    [InlineData(NoiseLevel.Normal, 4.0, 60.0)]
    [InlineData(NoiseLevel.Normal, 5.0, 60.0)]
    [InlineData(NoiseLevel.Noisy, 3.0, 60.0)]
    [InlineData(NoiseLevel.Noisy, 4.0, 60.0)]
    [InlineData(NoiseLevel.Noisy, 4.6, 70.0)]
    [InlineData(NoiseLevel.Noisy, 5.2, 80.0)]
    [InlineData(NoiseLevel.Noisy, 6.76, 90.0)]
    [InlineData(NoiseLevel.Noisy, 8.32, 100.0)]
    [InlineData(NoiseLevel.Noisy, 9.0, 100.0)]
    public void ProgressOfMapsBandsLinearlyAndClamps(
        NoiseLevel level,
        double smooth,
        double expectedProgress)
    {
        var progress = NoiseLevelDisplay.ProgressOf(
            level,
            smooth,
            goodThreshold: 1.0,
            normalThreshold: 2.0,
            noisyThreshold: 4.0);

        Assert.Equal(expectedProgress, progress, 12);
    }

    [Fact]
    public void ProgressOfReturnsLowerEdgeWhenBandIsEmpty()
    {
        Assert.Equal(0.0, NoiseLevelDisplay.ProgressOf(NoiseLevel.Quiet, 0.5, 0.0, 2.0, 4.0));
        Assert.Equal(20.0, NoiseLevelDisplay.ProgressOf(NoiseLevel.Good, 0.5, 1.0, 1.0, 4.0));
        Assert.Equal(40.0, NoiseLevelDisplay.ProgressOf(NoiseLevel.Normal, 2.5, 1.0, 2.0, 2.0));
    }
}
