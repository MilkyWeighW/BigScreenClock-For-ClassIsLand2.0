using System;

namespace LargeScreenClockRevived.Models;

public static class ProgressCalculator
{

    public static double Calc(TimeSpan now, TimeSpan start, TimeSpan end)
    {
        var total = (end - start).TotalSeconds;
        if (total <= 0) return 0;
        return Math.Clamp((now - start).TotalSeconds / total * 100, 0, 100);
    }
}
