using System;

namespace LargeScreenClockRevived.NoiseDetection;

public enum CountDecision
{
    None = 0,
    CountNormal = 1,
    CountNoisy = 2
}

public sealed class NoiseCounter
{
    private bool _inBreak;

    public int NormalCount { get; private set; }
    public int NoisyCount { get; private set; }

    public void SetBreak(bool inBreak) => _inBreak = inBreak;

    public void StartNewClass()
    {
        NormalCount = 0;
        NoisyCount = 0;
    }

    public CountDecision OnEvent(NoiseLevel level, bool isProtected)
    {
        if (_inBreak || isProtected) return CountDecision.None;
        if (level == NoiseLevel.Noisy)
        {
            NoisyCount++;
            return CountDecision.CountNoisy;
        }
        if (level == NoiseLevel.Normal)
        {
            NormalCount++;
            return CountDecision.CountNormal;
        }
        return CountDecision.None;
    }
}
