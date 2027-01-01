using System.Globalization;
using Avalonia;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public sealed class BackgroundFrameCache
{
    public const int ProcessedCapacity = 4;

    private readonly object _gate = new();
    private readonly Dictionary<BackgroundFrameSlot, BackgroundFrame> _snapshot = new();
    private readonly List<(string Key, BackgroundFrame Frame)> _processed = new();
    private long _generation;

    public long Generation
    {
        get { lock (_gate) return _generation; }
    }

    public int SnapshotCount
    {
        get { lock (_gate) return _snapshot.Count; }
    }

    public int ProcessedCount
    {
        get { lock (_gate) return _processed.Count; }
    }

    public bool HasSnapshot(BackgroundFrameSlot slot)
    {
        lock (_gate) return _snapshot.ContainsKey(slot);
    }

    public BackgroundFrame? GetSnapshot(BackgroundFrameSlot slot)
    {
        lock (_gate) return _snapshot.TryGetValue(slot, out var frame) ? frame : null;
    }

    public void ReplaceSnapshot(IReadOnlyDictionary<BackgroundFrameSlot, BackgroundFrame> frames)
    {
        lock (_gate) ReplaceSnapshotLocked(frames, keepCurrentScreen: true);
    }

    public void ReplaceAll(IReadOnlyDictionary<BackgroundFrameSlot, BackgroundFrame> frames)
    {
        lock (_gate) ReplaceSnapshotLocked(frames, keepCurrentScreen: false);
    }

    public void ReplaceCurrentScreen(BackgroundFrame frame, BackgroundFrame? preview)
    {
        lock (_gate)
        {
            _snapshot[BackgroundFrameSlot.CurrentScreen] = frame;
            if (preview is not null) _snapshot[BackgroundFrameSlot.CurrentScreenPreview] = preview;
            else _snapshot.Remove(BackgroundFrameSlot.CurrentScreenPreview);
            _generation++;
            _processed.Clear();
        }
    }

    public BackgroundFrame? TryGetProcessed(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        lock (_gate)
        {
            var index = _processed.FindIndex(entry => entry.Key == key);
            if (index < 0) return null;
            var frame = _processed[index].Frame;
            if (index > 0)
            {
                _processed.RemoveAt(index);
                _processed.Insert(0, (key, frame));
            }

            return frame;
        }
    }

    public BackgroundFrame StoreProcessed(string key, BackgroundFrame frame)
    {
        if (string.IsNullOrEmpty(key)) return frame;
        lock (_gate)
        {
            var index = _processed.FindIndex(entry => entry.Key == key);
            if (index >= 0) _processed.RemoveAt(index);
            _processed.Insert(0, (key, frame));
            while (_processed.Count > ProcessedCapacity)
                _processed.RemoveAt(_processed.Count - 1);
        }

        return frame;
    }

    public void TrimProcessed()
    {
        lock (_gate) _processed.Clear();
    }

    public void Clear()
    {
        lock (_gate)
        {
            _snapshot.Clear();
            _processed.Clear();
            _generation++;
        }
    }

    public static string BuildProcessedKey(
        long sourceVersion,
        BackgroundKind kind,
        double zoom,
        double blurRadius,
        string themeKey,
        PixelSize pixelSize,
        bool preview)
    {
        var inv = CultureInfo.InvariantCulture;
        return string.Join('|',
            sourceVersion.ToString(inv),
            ((int)kind).ToString(inv),
            zoom.ToString("0.###", inv),
            blurRadius.ToString("0.###", inv),
            themeKey,
            pixelSize.Width.ToString(inv) + "x" + pixelSize.Height.ToString(inv),
            preview ? "preview" : "display");
    }

    private void ReplaceSnapshotLocked(
        IReadOnlyDictionary<BackgroundFrameSlot, BackgroundFrame> frames,
        bool keepCurrentScreen)
    {
        var keep = new Dictionary<BackgroundFrameSlot, BackgroundFrame>();
        if (keepCurrentScreen)
        {
            foreach (var slot in new[] { BackgroundFrameSlot.CurrentScreen, BackgroundFrameSlot.CurrentScreenPreview })
                if (_snapshot.TryGetValue(slot, out var frame)) keep[slot] = frame;
        }

        _snapshot.Clear();
        foreach (var (slot, frame) in keep) _snapshot[slot] = frame;
        foreach (var (slot, frame) in frames)
            if (frame is not null) _snapshot[slot] = frame;

        _generation++;
        _processed.Clear();
    }
}
