using System;

namespace LargeScreenClockRevived.NoiseDetection;

public enum NoiseLevel
{
    Quiet = 0,
    Good = 1,
    Normal = 2,
    Noisy = 3
}

public sealed class SampleResult
{
    public NoiseLevel Level;
    public bool LevelChanged;
    public double SmoothedRms;
    public bool EventFired;
    public NoiseLevel? EventLevel;

    public NoiseLevel? SegmentLevel;
}

public sealed class NoiseEventDetector
{
    public double QuietThreshold { get; set; } = 0.005;
    public double GoodThreshold { get; set; } = 0.015;
    public double NormalThreshold { get; set; } = 0.04;
    public double NoisyThreshold { get; set; } = 0.08;
    public double SmoothAlpha { get; set; } = 0.2;
    public double HysteresisFactor { get; set; } = 0.8;

    public double SustainSeconds { get; set; } = 1.0;

    public double FallWindowSeconds { get; set; } = 5.0;

    public double NoisyRatioThreshold { get; set; } = 0.5;

    private double _smooth;
    private bool _initialized;
    private NoiseLevel _level = NoiseLevel.Quiet;
    private double _time;

    private bool _segmentActive;
    private double _normalSec;
    private double _noisySec;
    private double _fallSeconds;
    private NoiseLevel? _segmentLevel;

    public NoiseLevel Level => _level;
    public double SmoothedRms => _smooth;

    public bool IsSegmentActive => _segmentActive;

    public NoiseLevel? SegmentLevel => _segmentActive ? _segmentLevel : null;

    public void Reset()
    {
        _initialized = false;
        _smooth = 0;
        _level = NoiseLevel.Quiet;
        _time = 0;
        _segmentActive = false;
        _normalSec = 0;
        _noisySec = 0;
        _fallSeconds = 0;
        _segmentLevel = null;
    }

    public SampleResult Process(double rawRms, double dtSeconds = 0.1)
    {
        if (dtSeconds <= 0) dtSeconds = 0.1;
        _time += dtSeconds;

        if (!_initialized)
        {
            _smooth = rawRms;
            _initialized = true;
        }
        else
        {

            var alpha = SmoothAlpha >= 1 ? 1 : 1 - Math.Pow(1 - SmoothAlpha, dtSeconds / 0.1);
            _smooth = _smooth * (1 - alpha) + rawRms * alpha;
        }

        var prev = _level;
        _level = Classify(_smooth, _level);

        NoiseLevel? fired = null;

        if (IsCountable(_level))
        {

            if (!_segmentActive)
            {
                _segmentActive = true;
                _normalSec = 0;
                _noisySec = 0;
                _segmentLevel = null;
            }
            _fallSeconds = 0;

            if (_level == NoiseLevel.Noisy) _noisySec += dtSeconds;
            else _normalSec += dtSeconds;

            var total = _normalSec + _noisySec;
            if (total >= SustainSeconds)
            {
                var ratio = total > 0 ? _noisySec / total : 0;
                _segmentLevel = ratio >= NoisyRatioThreshold ? NoiseLevel.Noisy : NoiseLevel.Normal;
            }
        }
        else if (_segmentActive)
        {

            _fallSeconds += dtSeconds;
            if (_fallSeconds > FallWindowSeconds)
            {
                var total = _normalSec + _noisySec;
                if (total >= SustainSeconds)
                {
                    var ratio = total > 0 ? _noisySec / total : 0;
                    fired = ratio >= NoisyRatioThreshold ? NoiseLevel.Noisy : NoiseLevel.Normal;
                }
                _segmentActive = false;
                _normalSec = 0;
                _noisySec = 0;
                _fallSeconds = 0;
                _segmentLevel = null;
            }
        }

        return new SampleResult
        {
            Level = _level,
            LevelChanged = prev != _level,
            SmoothedRms = _smooth,
            EventFired = fired.HasValue,
            EventLevel = fired,
            SegmentLevel = _segmentActive ? _segmentLevel : null
        };
    }

    private static bool IsCountable(NoiseLevel level)
        => level == NoiseLevel.Normal || level == NoiseLevel.Noisy;

    private NoiseLevel Classify(double rms, NoiseLevel current)
    {
        double goodDown = GoodThreshold * HysteresisFactor;
        double normalDown = NormalThreshold * HysteresisFactor;
        double noisyDown = NoisyThreshold * HysteresisFactor;

        double quietDown = goodDown;
        if (QuietThreshold > quietDown) quietDown = Math.Min(QuietThreshold, GoodThreshold);

        switch (current)
        {
            case NoiseLevel.Quiet:
                if (rms >= NoisyThreshold) return NoiseLevel.Noisy;
                if (rms >= NormalThreshold) return NoiseLevel.Normal;
                if (rms >= GoodThreshold) return NoiseLevel.Good;
                return NoiseLevel.Quiet;
            case NoiseLevel.Good:
                if (rms >= NoisyThreshold) return NoiseLevel.Noisy;
                if (rms >= NormalThreshold) return NoiseLevel.Normal;
                if (rms < quietDown) return NoiseLevel.Quiet;
                return NoiseLevel.Good;
            case NoiseLevel.Normal:
                if (rms >= NoisyThreshold) return NoiseLevel.Noisy;
                if (rms < normalDown)
                    return rms < quietDown ? NoiseLevel.Quiet : NoiseLevel.Good;
                return NoiseLevel.Normal;
            case NoiseLevel.Noisy:
                if (rms < noisyDown)
                    return rms >= NormalThreshold ? NoiseLevel.Normal
                         : rms >= GoodThreshold ? NoiseLevel.Good
                         : NoiseLevel.Quiet;
                return NoiseLevel.Noisy;
            default:
                return current;
        }
    }
}
