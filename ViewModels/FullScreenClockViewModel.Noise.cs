

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Timers;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using ClassIsland.Core;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Icons;
using ClassIsland.Core.Models.Components;
using ClassIsland.Shared.Enums;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.NoiseDetection;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.Views;
using Microsoft.Extensions.DependencyInjection;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel : INotifyPropertyChanged
{

    private void OnDecibelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        switch (args.PropertyName)
        {
            case nameof(DecibelMeterService.NoiseLevelProgress):
                var hadSample = _hasNoiseSample;
                _hasNoiseSample = _decibelService.IsMonitoring;
                _targetProgress = _decibelService.NoiseLevelProgress;
                StartProgressAnimation();
                if (!hadSample && _hasNoiseSample) UpdateNoiseLevelSlots();
                break;
            case nameof(DecibelMeterService.IsMonitoring):
            case nameof(DecibelMeterService.NoiseLevelText):
                if (!_decibelService.IsMonitoring) _hasNoiseSample = false;
                OnPropertyChanged(nameof(NoiseLevelText));
                OnPropertyChanged(nameof(NoiseLevelFillBrush));
                OnPropertyChanged(nameof(NoiseLevelTextBrush));

                UpdateVolumeSegments();
                break;
            case nameof(DecibelMeterService.CurrentSegmentLevel):
                UpdateRecording();
                break;
        }
    }

    private void OnNoiseEventRaised(object? sender, NoiseEventRaisedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var decision = _counter.OnEvent(e.Level, IsInProtection());
            if (decision != CountDecision.None)
                UpdateNoisyDisplay();
        });
    }

    private bool IsInProtection()
    {
        if (!_settings.SkipFirst3Min) return false;

        var start = LookupCiClassStart()
                            ?? LookupCurrentClassStart()
                            ?? (_classStartTime == default ? (DateTime?)null : _classStartTime);
        if (start is null) return false;
        return (NowVirtual - start.Value).TotalSeconds < _settings.SkipFirstMinutes * 60;
    }

    public double AnimatedProgress
    {
        get => _animatedProgress;
        private set { _animatedProgress = value; OnPropertyChanged(); }
    }
    private double _animatedProgress;
    private double _targetProgress;
    private DispatcherTimer? _progressAnimTimer;
    private bool _hasNoiseSample;

    private int CurrentSlot => LevelSlotCalculator.SlotFromProgress(AnimatedProgress);

    public string NoiseLevelText => _decibelService.IsMonitoring && _hasNoiseSample
        ? SlotNames[CurrentSlot]
        : _decibelService.NoiseLevelText;

    public IBrush NoiseLevelTextBrush => VolumeAccentBrushForStage(CurrentSlot + 1);

    public ObservableCollection<NoiseLevelSlotItem> NoiseLevelSlots => _noiseLevelSlots;

    public IBrush NoiseLevelFillBrush => SlotBrushes[CurrentSlot];

    public IBrush NoiseLevelTrackBrush => Chrome.VolumeTrack;

    private void UpdateNoiseLevelSlots()
    {
        var slot = CurrentSlot;
        for (var i = 0; i < _noiseLevelSlots.Count; i++)
            _noiseLevelSlots[i].IsCurrent = i == slot;
        OnPropertyChanged(nameof(NoiseLevelText));
        OnPropertyChanged(nameof(NoiseLevelFillBrush));
        OnPropertyChanged(nameof(NoiseLevelTextBrush));
        UpdateVolumeSegments();
    }

    private void StartProgressAnimation()
    {
        if (_progressAnimTimer == null)
        {
            _progressAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _progressAnimTimer.Tick += OnProgressAnimTick;
        }
        if (!_progressAnimTimer.IsEnabled)
            _progressAnimTimer.Start();
    }

    private void OnProgressAnimTick(object? sender, EventArgs e)
    {
        var prevSlot = CurrentSlot;
        var delta = _targetProgress - AnimatedProgress;
        if (Math.Abs(delta) < 0.2)
        {
            AnimatedProgress = _targetProgress;
            _progressAnimTimer!.Stop();
        }
        else
        {
            AnimatedProgress += delta * 0.5;
        }
        if (CurrentSlot != prevSlot)
            UpdateNoiseLevelSlots();
    }

    public ObservableCollection<NoisyDisplaySegment> NoisyDisplaySegments { get; } = new();

    private bool _isRecordingVisible;
    private string _recordingText = "";
    private IBrush _recordingForeground = CountNormalBrush;

    private void RefreshRecordingColor()
    {
        if (!IsRecordingVisible) return;
        RecordingForeground = RecordingText.Contains("吵闹") ? CountNoisy : CountNormal;
    }

    public bool IsRecordingVisible
    {
        get => _isRecordingVisible;
        set
        {
            if (_isRecordingVisible == value) return;
            _isRecordingVisible = value;
            OnPropertyChanged();
            NotifyRecordingPlacement();

            UpdateNoisyDisplay();
        }
    }

    public bool RecordingInMeterTitle => IsRecordingVisible && ShowDecibelMeter;

    public bool RecordingInCounter => IsRecordingVisible && !ShowDecibelMeter;

    private void NotifyRecordingPlacement()
    {
        OnPropertyChanged(nameof(RecordingInMeterTitle));
        OnPropertyChanged(nameof(RecordingInCounter));
    }

    public string RecordingText
    {
        get => _recordingText;
        set { _recordingText = value; OnPropertyChanged(); }
    }

    public IBrush RecordingForeground
    {
        get => _recordingForeground;
        set { _recordingForeground = value; OnPropertyChanged(); }
    }

    private void UpdateRecording()
    {
        var seg = _decibelService.CurrentSegmentLevel;
        bool show = seg.HasValue && _settings.ShowNoisyCounter
            && !_isInBreak && !string.IsNullOrEmpty(_currentClassName)
            && !IsInProtection();
        IsRecordingVisible = show;
        if (!show) return;
        var noisy = seg == NoiseLevel.Noisy;
        RecordingText = noisy ? "正在记录：吵闹" : "正在记录：一般";
        RecordingForeground = noisy ? CountNoisy : CountNormal;
    }

    public int CountFontSize
    {
        get => _countFontSize;
        set { _countFontSize = value; OnPropertyChanged(); }
    }

    private List<NoisyDisplaySegment> BuildNoisySegments()
    {
        var list = new List<NoisyDisplaySegment>();
        if (!_settings.ShowNoisyCounter) return list;

        if (_isInBreak) return list;
        if (string.IsNullOrEmpty(_currentClassName)) return list;

        list.Add(new NoisyDisplaySegment { Text = _currentClassName, Foreground = Chrome.TextPrimary });
        AddNoisyCountSegments(list);
        return list;
    }

    private void AddNoisyCountSegments(List<NoisyDisplaySegment> list)
    {
        if (_counter.NormalCount > 0 || _counter.NoisyCount > 0)
        {
            if (_counter.NormalCount > 0)
                list.Add(new NoisyDisplaySegment { Text = $"  一般 {_counter.NormalCount} 次", Foreground = CountNormal, Kind = 1 });
            if (_counter.NoisyCount > 0)
                list.Add(new NoisyDisplaySegment { Text = $"  吵闹 {_counter.NoisyCount} 次", Foreground = CountNoisy, Kind = 2 });
        }
        else if (_settings.SkipFirst3Min)
        {

            var start = LookupCurrentClassStart()
                                    ?? (_classStartTime == default ? (DateTime?)null : _classStartTime);
            var limit = Math.Max(0, _settings.SkipFirstMinutes * 60);
            var elapsed = start is null ? int.MaxValue : (int)(NowVirtual - start.Value).TotalSeconds;

            var remaining = start is null ? 0 : Math.Clamp(limit - elapsed, 0, limit);
            if (remaining > 0)
                list.Add(new NoisyDisplaySegment
                {
                    Text = $"上课初期保护中（{remaining / 60}:{remaining % 60:D2} 后开始记录）",
                    Icon = IconGlyph.Of(LucideIconKind.Hourglass),
                    Foreground = Chrome.TextPrimary,
                });

        }
    }

    private readonly System.Text.StringBuilder _noiseSigBuilder = new();

    private void UpdateNoisyDisplay()
    {
        var segments = BuildNoisySegments();

        var builder = _noiseSigBuilder;
        builder.Clear();
        foreach (var segment in segments)
            builder.Append(segment.Text).Append(':').Append(segment.Icon).Append(':').Append(segment.Kind).Append('|');

        var signature = builder.ToString();
        if (signature == _noiseSig) return;

        _noiseSig = signature;

        for (var i = 0; i < NoisyDisplaySegments.Count && i < segments.Count; i++)
        {
            NoisyDisplaySegments[i].Text = segments[i].Text;
            NoisyDisplaySegments[i].Icon = segments[i].Icon;
            NoisyDisplaySegments[i].Foreground = segments[i].Foreground;
            NoisyDisplaySegments[i].Kind = segments[i].Kind;
        }
        while (NoisyDisplaySegments.Count < segments.Count)
            NoisyDisplaySegments.Add(segments[NoisyDisplaySegments.Count]);
        while (NoisyDisplaySegments.Count > segments.Count)
            NoisyDisplaySegments.RemoveAt(NoisyDisplaySegments.Count - 1);
    }

    private const int VolumeSegmentCount = 5;

    private static readonly IBrush VolumeSegmentPendingBrush = new SolidColorBrush(Color.Parse("#333b3b5c"));

    private readonly IBrush?[] _volumeStageBrushes = new IBrush?[8];
    private string? _volumeAccentKey;
    private IBrush? _volumeTrackBrush;

    private ObservableCollection<VolumeSegmentItem>? _volumeSegments;

    public ObservableCollection<VolumeSegmentItem> VolumeSegments
    {
        get
        {
            if (_volumeSegments is null)
            {
                _volumeSegments = BuildVolumeSegments();
                UpdateVolumeSegments();
            }
            return _volumeSegments;
        }
    }

    private static ObservableCollection<VolumeSegmentItem> BuildVolumeSegments()
    {
        var segments = new ObservableCollection<VolumeSegmentItem>();
        for (var i = 0; i < VolumeSegmentCount; i++)
        {
            segments.Add(new VolumeSegmentItem
            {
                CornerRadius = VolumeSegmentCornerRadius(i, VolumeSegmentCount),
            });
        }
        return segments;
    }

    private IBrush VolumeAccentBrushForStage(int stage)
    {
        var resolved = ClockThemeApplier.ResolveProgressColor(_settings);
        EnsureVolumeAccentCache(resolved);
        stage = Math.Clamp(stage, 0, _volumeStageBrushes.Length - 1);
        if (_volumeStageBrushes[stage] is { } cached) return cached;

        var accent = Color.Parse(resolved);
        var amount = Math.Clamp(0.15 + 0.10 * stage, 0, 0.75);
        var bright = Color.FromArgb(
            255,
            (byte)Math.Round(accent.R + (255 - accent.R) * amount),
            (byte)Math.Round(accent.G + (255 - accent.G) * amount),
            (byte)Math.Round(accent.B + (255 - accent.B) * amount));
        var brush = new SolidColorBrush(bright);
        _volumeStageBrushes[stage] = brush;
        return brush;
    }

    private IBrush VolumeAccentTrackBrush
    {
        get
        {
            var resolved = ClockThemeApplier.ResolveProgressColor(_settings);
            EnsureVolumeAccentCache(resolved);
            if (_volumeTrackBrush is { } cached) return cached;

            var accent = Color.Parse(resolved);
            var track = Color.FromArgb(
                90,
                (byte)Math.Round(accent.R * 0.55),
                (byte)Math.Round(accent.G * 0.55),
                (byte)Math.Round(accent.B * 0.55));
            _volumeTrackBrush = new SolidColorBrush(track);
            return _volumeTrackBrush;
        }
    }

    private void EnsureVolumeAccentCache(string resolved)
    {
        if (string.Equals(resolved, _volumeAccentKey, StringComparison.OrdinalIgnoreCase)) return;
        _volumeAccentKey = resolved;
        Array.Clear(_volumeStageBrushes);
        _volumeTrackBrush = null;
    }

    private void UpdateVolumeSegments()
    {
        var segments = VolumeSegments;
        var stage = _decibelService.IsMonitoring ? CurrentSlot + 1 : 0;

        var fill = VolumeAccentBrushForStage(stage);
        var track = VolumeAccentTrackBrush;
        for (var i = 0; i < segments.Count; i++)
        {
            segments[i].Weight = VolumeSegmentWeight(i, stage, segments.Count);
            segments[i].Fill = i < stage ? fill : track;
        }
    }

    private static double VolumeSegmentWeight(int index, int stage, int total)
    {
        if (stage <= 0 || stage >= total) return 1.0;
        return index < stage ? 1.0 + 1.0 / stage : 1.0;
    }

    private static CornerRadius VolumeSegmentCornerRadius(int index, int count)
    {
        const double radius = 3.5;
        if (count <= 1) return new CornerRadius(radius);
        if (index == 0) return new CornerRadius(radius, 0, 0, radius);
        if (index == count - 1) return new CornerRadius(0, radius, radius, 0);
        return default;
    }
}

public sealed class VolumeSegmentItem : INotifyPropertyChanged
{
    private double _weight = 1.0;
    private IBrush _fill = Brushes.Transparent;
    private CornerRadius _cornerRadius;

    public double Weight
    {
        get => _weight;
        set => Set(ref _weight, value);
    }

    public IBrush Fill
    {
        get => _fill;
        set => Set(ref _fill, value);
    }

    public CornerRadius CornerRadius
    {
        get => _cornerRadius;
        set => Set(ref _cornerRadius, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public class NoisyDisplaySegment : INotifyPropertyChanged
{

    public int Kind { get; set; }

    private string _text = "";
    public string Text
    {
        get => _text;
        set { if (_text != value) { _text = value; OnPropertyChanged(nameof(Text)); } }
    }

    private IBrush _foreground = Brushes.White;

    public IBrush Foreground
    {
        get => _foreground;
        set { if (!ReferenceEquals(_foreground, value)) { _foreground = value; OnPropertyChanged(nameof(Foreground)); } }
    }

    private string _icon = "";
    public string Icon
    {
        get => _icon;
        set
        {
            if (_icon == value) return;
            _icon = value;
            OnPropertyChanged(nameof(Icon));
            OnPropertyChanged(nameof(HasIcon));
        }
    }

    public bool HasIcon => !string.IsNullOrEmpty(_icon);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
