using System;

namespace LargeScreenClockRevived.NoiseDetection;

public static class NoiseLevelDisplay
{

    public static readonly string[] SlotNames = { "安静", "良好", "一般", "吵闹", "嘈杂" };

    public const double VeryNoisyFactor = 1.3;

    public static int SlotOf(NoiseLevel level, double smooth, double noisyThreshold)
            => level switch
            {
                NoiseLevel.Quiet => 0,
                NoiseLevel.Good => 1,
                NoiseLevel.Normal => 2,
                _ => smooth >= noisyThreshold * VeryNoisyFactor ? 4 : 3
            };

    public static double ProgressOf(NoiseLevel level, double smooth,
            double goodThreshold, double normalThreshold, double noisyThreshold)
    {
        var veryNoisy = noisyThreshold * VeryNoisyFactor;
        return level switch
        {
            NoiseLevel.Quiet => Band(smooth, 0, goodThreshold, 0, 20),
            NoiseLevel.Good => Band(smooth, goodThreshold, normalThreshold, 20, 40),
            NoiseLevel.Normal => Band(smooth, normalThreshold, noisyThreshold, 40, 60),
            _ => smooth >= veryNoisy
                ? Band(smooth, veryNoisy, veryNoisy * 1.6, 80, 100)
                : Band(smooth, noisyThreshold, veryNoisy, 60, 80)
        };
    }

    private static double Band(double value, double lo, double hi, double outLo, double outHi)
    {
        if (hi <= lo) return outLo;
        var k = Math.Clamp((value - lo) / (hi - lo), 0, 1);
        return outLo + k * (outHi - outLo);
    }
}
