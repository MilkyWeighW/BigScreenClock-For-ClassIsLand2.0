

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

    private bool _showWeatherRow;
    private bool _mergeRain;
    private bool _mergeCountdown;
    private bool _mergeText;

    public bool ShowWeatherInFirstRow
    {
        get => _showWeatherRow;
        private set
        {
            if (_showWeatherRow == value) return;
            _showWeatherRow = value;
            OnPropertyChanged();
        }
    }

    public bool ShowRainMergedInFirstRow
    {
        get => _mergeRain;
        private set
        {
            if (_mergeRain == value) return;
            _mergeRain = value;
            OnPropertyChanged();
        }
    }

    public bool ShowCountdownMergedInFirstRow
    {
        get => _mergeCountdown;
        private set
        {
            if (_mergeCountdown == value) return;
            _mergeCountdown = value;
            OnPropertyChanged();
        }
    }

    public bool ShowTextMergedInFirstRow
    {
        get => _mergeText;
        private set
        {
            if (_mergeText == value) return;
            _mergeText = value;
            OnPropertyChanged();
        }
    }

    public double MergeThreshold
    {
        get => _mergeThreshold;
        set
        {
            if (Math.Abs(_mergeThreshold - value) < 0.5) return;
            _mergeThreshold = value;
            OnPropertyChanged();
            UpdateReminderMerge();
        }
    }
    private double _mergeThreshold = 640;

    private void UpdateReminderMerge()
    {
        bool weather = ShowWeatherRow;
        bool rain = ShowRainReminder;
        bool countdown = ShowCountdownRow;
        bool text = ShowTextRow;

        bool rainMerged = false, countdownMerged = false, textMerged = false;
        const double spacing = 36;
        var threshold = MergeThreshold;

        if (weather)
        {
            var used = IconWidth(ComponentFontSizeOf("weather")) + 6 + TextWidthFor("weather", WeatherText);

            TryMerge(used, rain, rain ? IconWidth(ComponentFontSizeOf("rainMerge")) + 6 + TextWidthFor("rainMerge", RainReminderTitle) : 0,
                spacing, threshold, ref used, ref rainMerged);
            TryMerge(used, countdown, countdown ? IconWidth(ComponentFontSizeOf("countdownMerge")) + 6 + TextWidthFor("countdownMerge", CountdownText) : 0,
                spacing, threshold, ref used, ref countdownMerged);
            TryMerge(used, text, text ? TextWidthFor("textMerge", ReminderText) : 0,
                spacing, threshold, ref used, ref textMerged);
        }
        else if (rain)
        {

            rainMerged = true;
        }
        else if (countdown)
        {
            countdownMerged = true;
        }
        else if (text)
        {
            textMerged = true;
        }

        ShowWeatherInFirstRow = weather;
        ShowRainMergedInFirstRow = rainMerged;
        ShowCountdownMergedInFirstRow = countdownMerged;
        ShowTextMergedInFirstRow = textMerged;

        OnPropertyChanged(nameof(ShowRainReminderPanel));
        OnPropertyChanged(nameof(ShowCountdownPanel));
        OnPropertyChanged(nameof(ShowTextPanel));
        OnPropertyChanged(nameof(ShowReminderPanel));
    }

    private static void TryMerge(double used, bool candidate, double candidateWidth,
            double spacing, double threshold, ref double usedOut, ref bool merged)
    {
        if (!candidate || candidateWidth <= 0) return;
        if (used + spacing + candidateWidth <= threshold)
        {
            usedOut = used + spacing + candidateWidth;
            merged = true;
        }
    }

    public double ReminderPanelMaxWidth
    {
        get => _reminderMaxWidth;
        set
        {
            if (Math.Abs(_reminderMaxWidth - value) < 0.5) return;
            _reminderMaxWidth = value;
            OnPropertyChanged();
        }
    }
    private double _reminderMaxWidth = 520;

    public double CourseInfoMaxWidth
    {
        get => _courseInfoMaxWidth;
        set
        {
            if (Math.Abs(_courseInfoMaxWidth - value) < 0.5) return;
            _courseInfoMaxWidth = value;
            OnPropertyChanged();
        }
    }
    private double _courseInfoMaxWidth = double.PositiveInfinity;

    public double EarthquakeAlertMaxWidth
    {
        get => _quakeMaxWidth;
        set
        {
            if (Math.Abs(_quakeMaxWidth - value) < 0.5) return;
            _quakeMaxWidth = value;
            OnPropertyChanged();
        }
    }
    private double _quakeMaxWidth = double.PositiveInfinity;

    private int? _rainHours;

    public string? RainSubtitle
    {
        get
        {
            if (_rainHours is not (>= 0 and <= 6)) return null;
            return _settings.ShowEmojiSubtitles ? "记得带伞哦 (ノω≦)" : "记得带伞哦";
        }
    }
    public bool HasRainSubtitle => RainSubtitle is not null;

    private string? _weatherCode;
    private double? _weatherTempC;

    private static readonly HashSet<string> SnowCodes = new() { "06", "13", "14", "15", "16", "17", "26", "27", "28" };

    private static readonly HashSet<string> FogCodes = new() { "18", "22", "32" };

    private string? _weatherSubtitle;
    public string? WeatherSubtitle
    {
        get => _weatherSubtitle;
        private set
        {
            if (_weatherSubtitle == value) return;
            _weatherSubtitle = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasWeatherSubtitle));
        }
    }
    public bool HasWeatherSubtitle => !string.IsNullOrEmpty(_weatherSubtitle);

    private string? _dateSubtitle;
    public string? DateSubtitle
    {
        get => _dateSubtitle;
        private set
        {
            if (_dateSubtitle == value) return;
            _dateSubtitle = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasDateSubtitle));
        }
    }
    public bool HasDateSubtitle => !string.IsNullOrEmpty(_dateSubtitle);

    private string? _countdownSubtitle;
    public string? CountdownSubtitle
    {
        get => _countdownSubtitle;
        private set
        {
            if (_countdownSubtitle == value) return;
            _countdownSubtitle = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasCountdownSubtitle));
        }
    }
    public bool HasCountdownSubtitle => !string.IsNullOrEmpty(_countdownSubtitle);

    private void UpdateWeatherSubtitle()
    {
        string? s = null;
        if (_settings.ShowEmojiSubtitles)
        {
            if (_weatherCode is { } code)
            {
                if (SnowCodes.Contains(code)) s = "注意保暖 (❁´ω`❁)";
                else if (FogCodes.Contains(code)) s = "出门戴口罩 (´-ω-`)";
            }
            if (s is null && _weatherTempC is { } t)
            {
                if (t >= 36) s = "天太热，多喝水 (￣△￣;)";
                else if (t >= 33) s = "记得防晒 (っ'ω')ﾉ";
                else if (t <= 0) s = "冻手冻脚，注意保暖 (｡-_-｡)";
                else if (t <= 8) s = "天冷多穿点 (｡>ㅅ<｡)";
            }
        }
        WeatherSubtitle = s;
    }

    private void UpdateDateSubtitle()
    {
        string? s = null;
        if (_settings.ShowEmojiSubtitles)
        {

            var now = CiTimeService.Now;
            if (now.DayOfWeek == DayOfWeek.Thursday) s = "撑住！明天就能回家了！ (๑•̀ㅂ•́)و";
            else if (now.Day == 1) s = "新的一个月，加油 (ง •̀_•́)ง";
        }
        DateSubtitle = s;
    }

    private void UpdateCountdownSubtitle()
    {
        string? s = null;
        if (_settings.ShowEmojiSubtitles && _reminderData.CountdownRemaining is { } remaining)
        {
            var digits = new string(remaining.Where(char.IsDigit).ToArray());
            if (int.TryParse(digits, out var days) && days is > 0 and <= 30)
                s = "冲刺啦，冲鸭 (๑•̀ㅂ•́)و✧";
        }
        CountdownSubtitle = s;
    }

    private static double? ParseTemp(string? t)
    {
        if (string.IsNullOrEmpty(t)) return null;
        var s = new string(t.Where(c => char.IsDigit(c) || c == '-').ToArray());
        return double.TryParse(s, out var v) ? v : null;
    }

    private static double TextWidth(string? s, double fontSize, string? fontFamily = null)
            => string.IsNullOrEmpty(s)
                ? 0
                : new TextLayout(s,
                    new Typeface(string.IsNullOrWhiteSpace(fontFamily) ? "Microsoft YaHei" : fontFamily),
                    fontSize, null, TextAlignment.Left, TextWrapping.NoWrap).Width;

    private double ComponentFontSizeOf(string componentId, double fallback = 24)
    {
        var size = _settings.GetComponentLayout(componentId).FontSize;
        return size > 0 ? size : fallback;
    }

    private double TextWidthFor(string componentId, string? s)
    {
        var layout = _settings.GetComponentLayout(componentId);
        return TextWidth(s, ComponentFontSizeOf(componentId), layout.FontFamily);
    }

    private static double IconWidth(double fontSize) => fontSize;
}
