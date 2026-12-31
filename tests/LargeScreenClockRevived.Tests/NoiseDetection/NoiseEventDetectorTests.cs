using LargeScreenClockRevived.NoiseDetection;
using Xunit;

namespace LargeScreenClockRevived.Tests.NoiseDetection;

public sealed class NoiseEventDetectorTests
{
    [Fact]
    public void FirstSampleInitializesSmoothingAndReportsLevelChange()
    {
        var detector = new NoiseEventDetector { SmoothAlpha = 0.2 };

        var result = detector.Process(0.02, 0.25);

        Assert.Equal(0.02, result.SmoothedRms, 12);
        Assert.Equal(NoiseLevel.Good, result.Level);
        Assert.True(result.LevelChanged);
        Assert.False(result.EventFired);
        Assert.Null(result.EventLevel);
        Assert.Null(result.SegmentLevel);
        Assert.False(detector.IsSegmentActive);
    }

    [Fact]
    public void SubsequentSampleAppliesDtScaledExponentialSmoothing()
    {
        var detector = new NoiseEventDetector { SmoothAlpha = 0.2 };
        detector.Process(0, 0.1);

        var result = detector.Process(0.1, 0.2);

        Assert.Equal(0.036, result.SmoothedRms, 12);
        Assert.Equal(NoiseLevel.Good, result.Level);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    public void NonPositiveDtFallsBackToDefaultStep(double dtSeconds)
    {
        var detector = new NoiseEventDetector { SmoothAlpha = 0.2 };
        detector.Process(0, 0.1);

        var result = detector.Process(0.1, dtSeconds);

        Assert.Equal(0.02, result.SmoothedRms, 12);
    }

    [Fact]
    public void ThresholdsUseHysteresisWhenLevelDrops()
    {
        var detector = new NoiseEventDetector { SmoothAlpha = 1 };

        Assert.Equal(NoiseLevel.Quiet, detector.Process(0.0).Level);
        Assert.Equal(NoiseLevel.Quiet, detector.Process(0.0149).Level);
        Assert.Equal(NoiseLevel.Good, detector.Process(0.015).Level);
        Assert.Equal(NoiseLevel.Good, detector.Process(0.012).Level);
        Assert.Equal(NoiseLevel.Quiet, detector.Process(0.0119).Level);
        Assert.Equal(NoiseLevel.Normal, detector.Process(0.04).Level);
        Assert.Equal(NoiseLevel.Normal, detector.Process(0.032).Level);
        Assert.Equal(NoiseLevel.Good, detector.Process(0.0319).Level);
        Assert.Equal(NoiseLevel.Noisy, detector.Process(0.08).Level);
        Assert.Equal(NoiseLevel.Noisy, detector.Process(0.064).Level);
        Assert.Equal(NoiseLevel.Normal, detector.Process(0.0639).Level);
        Assert.Equal(NoiseLevel.Normal, detector.Process(0.0399).Level);
        Assert.Equal(NoiseLevel.Good, detector.Process(0.0319).Level);
    }

    [Fact]
    public void UpwardClassificationUsesExactThresholdsWithoutHysteresis()
    {
        var detector = new NoiseEventDetector { SmoothAlpha = 1 };

        Assert.Equal(NoiseLevel.Good, detector.Process(0.0399).Level);

        detector.Reset();
        Assert.Equal(NoiseLevel.Normal, detector.Process(0.0799).Level);

        detector.Reset();
        Assert.Equal(NoiseLevel.Noisy, detector.Process(0.08).Level);
    }

    [Fact]
    public void SustainedNormalNoiseFiresOnceAfterFallWindow()
    {
        var detector = new NoiseEventDetector
        {
            SmoothAlpha = 1,
            SustainSeconds = 1.0,
            FallWindowSeconds = 0.5,
        };

        SampleResult result = new();
        for (var i = 0; i < 4; i++)
            result = detector.Process(0.05, 0.25);

        Assert.Equal(NoiseLevel.Normal, result.SegmentLevel);
        Assert.False(result.EventFired);
        Assert.True(detector.IsSegmentActive);

        for (var i = 0; i < 2; i++)
        {
            result = detector.Process(0, 0.25);
            Assert.False(result.EventFired);
            Assert.Equal(NoiseLevel.Normal, result.SegmentLevel);
            Assert.True(detector.IsSegmentActive);
        }

        result = detector.Process(0, 0.25);

        Assert.True(result.EventFired);
        Assert.Equal<NoiseLevel?>(NoiseLevel.Normal, result.EventLevel);
        Assert.Null(result.SegmentLevel);
        Assert.False(detector.IsSegmentActive);

        result = detector.Process(0, 0.25);
        Assert.False(result.EventFired);
    }

    [Theory]
    [InlineData(0, NoiseLevel.Normal)]
    [InlineData(1, NoiseLevel.Normal)]
    [InlineData(2, NoiseLevel.Noisy)]
    [InlineData(3, NoiseLevel.Noisy)]
    [InlineData(4, NoiseLevel.Noisy)]
    public void SustainedSegmentClassifiesByNoisyRatio(int noisySamples, NoiseLevel expected)
    {
        var detector = new NoiseEventDetector
        {
            SmoothAlpha = 1,
            SustainSeconds = 1.0,
            FallWindowSeconds = 0.5,
            NoisyRatioThreshold = 0.5,
        };

        SampleResult result = new();
        for (var i = 0; i < noisySamples; i++)
            result = detector.Process(0.09, 0.25);
        for (var i = noisySamples; i < 4; i++)
            result = detector.Process(0.05, 0.25);

        Assert.Equal(expected, result.SegmentLevel);
        Assert.False(result.EventFired);

        result = detector.Process(0, 0.25);
        Assert.False(result.EventFired);
        result = detector.Process(0, 0.25);
        Assert.False(result.EventFired);
        result = detector.Process(0, 0.25);

        Assert.True(result.EventFired);
        Assert.Equal<NoiseLevel?>(expected, result.EventLevel);
        Assert.Null(result.SegmentLevel);
        Assert.False(detector.IsSegmentActive);
    }

    [Fact]
    public void SegmentShorterThanSustainNeverFires()
    {
        var detector = new NoiseEventDetector
        {
            SmoothAlpha = 1,
            SustainSeconds = 1.0,
            FallWindowSeconds = 0.5,
        };

        detector.Process(0.05, 0.25);
        detector.Process(0.05, 0.25);
        detector.Process(0, 0.25);
        detector.Process(0, 0.25);
        var result = detector.Process(0, 0.25);

        Assert.False(result.EventFired);
        Assert.Null(result.EventLevel);
        Assert.Null(result.SegmentLevel);
        Assert.False(detector.IsSegmentActive);
    }

    [Fact]
    public void ResetClearsAccumulatedStateAndSmoothing()
    {
        var detector = new NoiseEventDetector
        {
            SmoothAlpha = 0.2,
            SustainSeconds = 0.5,
        };
        detector.Process(0.05, 0.25);
        detector.Process(0.05, 0.25);
        Assert.True(detector.IsSegmentActive);

        detector.Reset();

        Assert.Equal(NoiseLevel.Quiet, detector.Level);
        Assert.Equal(0, detector.SmoothedRms);
        Assert.False(detector.IsSegmentActive);
        Assert.Null(detector.SegmentLevel);

        var result = detector.Process(0.02, 0.25);
        Assert.Equal(0.02, result.SmoothedRms, 12);
        Assert.Equal(NoiseLevel.Good, result.Level);
    }
}
