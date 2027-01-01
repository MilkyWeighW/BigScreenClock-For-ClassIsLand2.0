

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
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

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel : INotifyPropertyChanged
{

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

    public double QuoteMaxWidth
    {
        get => _quoteMaxWidth;
        set
        {
            if (Math.Abs(_quoteMaxWidth - value) < 0.5) return;
            _quoteMaxWidth = value;
            OnPropertyChanged();
        }
    }
    private double _quoteMaxWidth = 900;

    private int? _rainHours;

    public string? RainSubtitle => _rainHours is (>= 0 and <= 6) ? "记得带伞哦" : null;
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

    private void UpdateWeatherSubtitle()
    {
        string? s = null;
        if (_weatherCode is { } code)
        {
            if (SnowCodes.Contains(code)) s = "注意保暖";
            else if (FogCodes.Contains(code)) s = "出门戴口罩";
        }
        if (s is null && _weatherTempC is { } t)
        {
            if (t >= 36) s = "天太热，多喝水";
            else if (t >= 33) s = "记得防晒";
            else if (t <= 0) s = "冻手冻脚，注意保暖";
            else if (t <= 8) s = "天冷多穿点";
        }
        WeatherSubtitle = s;
    }

    private static double? ParseTemp(string? t)
    {
        if (string.IsNullOrEmpty(t)) return null;
        var s = new string(t.Where(c => char.IsDigit(c) || c == '-').ToArray());
        return double.TryParse(s, out var v) ? v : null;
    }

}
