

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

    public string WeatherIcon => _reminderData.WeatherIcon ?? IconGlyph.Of(LucideIconKind.Thermometer);

    private string _rainReminderTitle = "";

    public string RainReminderTitle
    {
        get => _rainReminderTitle;
        set
        {
            if (_rainReminderTitle == value) return;
            _rainReminderTitle = value;
            OnPropertyChanged(nameof(RainReminderTitle));
            OnPropertyChanged(nameof(ShowRainReminder));
        }
    }

    public bool ShowRainReminder => _settings.ShowRainReminder && !string.IsNullOrEmpty(_rainReminderTitle);
    public string WeatherText => _reminderData.WeatherText ?? "";
    public string ReminderText => _reminderData.TextContent ?? "";

    public string CountdownText
    {
        get
        {
            var title = _reminderData.CountdownTitle;
            var remaining = _reminderData.CountdownRemaining;
            if (string.IsNullOrEmpty(title)) return remaining ?? "";
            return string.IsNullOrEmpty(remaining) ? title : $"{title}   {remaining}";
        }
    }

    public ObservableCollection<AlertDisplayItem> AlertItems { get; } = new();

    private string? _expandedAlertDetail;
    public string? ExpandedAlertDetail
    {
        get => _expandedAlertDetail;
        set
        {
            if (_expandedAlertDetail == value) return;
            _expandedAlertDetail = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasExpandedAlert));
        }
    }
    public bool HasExpandedAlert => !string.IsNullOrEmpty(_expandedAlertDetail);

    public bool ShowWeatherRow => _settings.ShowWeatherReminder && _reminderData.HasWeather;

    public bool ShowAlertsRow => _reminderData.HasAlerts;
    public bool ShowCountdownRow => _settings.ShowCountdownReminder && _reminderData.HasCountdown;
    public bool ShowTextRow => _settings.ShowTextReminder && _reminderData.HasText;

    public bool ShowRainReminderPanel => ShowRainReminder && !ShowRainMergedInFirstRow;
    public bool ShowCountdownPanel => ShowCountdownRow && !ShowCountdownMergedInFirstRow;
    public bool ShowTextPanel => ShowTextRow && !ShowTextMergedInFirstRow;
    public bool ShowReminderPanel => _settings.ShowReminderPanel
        && (ShowAlertsRow || ShowRainReminderPanel || ShowCountdownPanel || ShowTextPanel);

    private EarthquakeAlert? _earthquakeAlert;

    private DateTime _earthquakeEndTime;

    private string? _earthquakeEventKey;

    public bool ShowEarthquakeAlert => _settings.ShowEarthquakeReminder && _earthquakeAlert is not null;

    public string EarthquakeLine1 => _earthquakeAlert?.Line1 ?? "";

    public string EarthquakeLine2 => _earthquakeAlert?.Line2 ?? "";

    public IBrush EarthquakeAlertBrush => QuakeBrush(0xFF);

    public IBrush EarthquakeAlertBackground => QuakeBrush(Chrome.IsLight ? (byte)0x22 : (byte)0x33);

    public IBrush EarthquakeAlertBorder => QuakeBrush(Chrome.IsLight ? (byte)0x88 : (byte)0x99);

    public double EarthquakeLine1FontSize => Math.Clamp(ClockFontSize * 0.18, 26, 96);

    public double EarthquakeLine2FontSize => Math.Clamp(ClockFontSize * 0.12, 18, 64);

    private IBrush QuakeBrush(byte alpha)
    {
        var hex = SemanticColors.EarthquakeHex(_earthquakeAlert?.Intensity ?? 0, Chrome.IsLight);
        var color = Color.Parse(hex);
        return new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
    }

    private void UpdateEarthquakeAlert()
    {
        var now = DateTime.Now;

        if (!_settings.ShowEarthquakeReminder)
        {
            ClearEarthquakeAlert();
            return;
        }

        var reading = _earthquakeReader.Read(now);
        if (reading.Alert is { } next)
        {
            _earthquakeEventKey = reading.EventKey ?? _earthquakeEventKey;
            _earthquakeEndTime = now.AddSeconds(next.SecondsLeft);
            if (next == _earthquakeAlert) return;
            _earthquakeAlert = next;
            NotifyEarthquakeChanged();
            return;
        }

        if (_earthquakeAlert is null) return;
        if (reading.EventKey is not null && reading.EventKey != _earthquakeEventKey)
        {
            ClearEarthquakeAlert();
            return;
        }

        var left = (int)Math.Round((_earthquakeEndTime - now).TotalSeconds);
        if (left < 1)
        {
            ClearEarthquakeAlert();
            return;
        }

        if (left == _earthquakeAlert.SecondsLeft) return;
        _earthquakeAlert = _earthquakeAlert.WithSecondsLeft(left);
        NotifyEarthquakeChanged();
    }

    private void ClearEarthquakeAlert()
    {
        _earthquakeEventKey = null;
        if (_earthquakeAlert is null) return;
        _earthquakeAlert = null;
        NotifyEarthquakeChanged();
    }

    private void NotifyEarthquakeChanged()
    {
        OnPropertyChanged(nameof(ShowEarthquakeAlert));
        OnPropertyChanged(nameof(EarthquakeLine1));
        OnPropertyChanged(nameof(EarthquakeLine2));
        OnPropertyChanged(nameof(EarthquakeAlertBrush));
        OnPropertyChanged(nameof(EarthquakeAlertBackground));
        OnPropertyChanged(nameof(EarthquakeAlertBorder));
        OnPropertyChanged(nameof(EarthquakeLine1FontSize));
        OnPropertyChanged(nameof(EarthquakeLine2FontSize));
    }

    private void RefreshRemindersNow()
    {
        RefreshComponents();
        RefreshWeather();
    }

    private void RefreshComponents()
    {
        try
        {
            var compService = _serviceProvider.GetService<IComponentsService>();
            var profile = compService?.CurrentComponents;
            if (profile is null) return;

            string? title = null, remaining = null;
            var texts = new List<string>();
            foreach (var line in profile.Lines)
                foreach (var child in line.Children)
                    CollectComponents(child, ref title, ref remaining, texts);

            _reminderData.CountdownTitle = title;
            _reminderData.CountdownRemaining = remaining;
            _reminderData.TextContent = texts.Count > 0 ? string.Join("\n", texts) : null;
            NotifyReminderChanged();
        }
        catch { }
    }

    private void CollectComponents(
            ComponentSettings c,
            ref string? title, ref string? remaining, List<string> texts)
    {
        if (c.Settings is not null)
        {
            var (t, r, txt) = CiComponentsReader.Extract(c.Settings, NowVirtual);
            if (!string.IsNullOrEmpty(t)) title ??= t;
            if (!string.IsNullOrEmpty(r)) remaining ??= r;
            if (!string.IsNullOrEmpty(txt)) texts.Add(txt!);
        }
        if (c.Children is not null)
            foreach (var child in c.Children)
                CollectComponents(child, ref title, ref remaining, texts);
    }

    private async void RefreshWeather()
    {
        try
        {
            var settingsPath = Path.Combine(CiDataDir, "Settings.json");
            if (!File.Exists(settingsPath)) return;

            var (weather, rainHours, rainReminder) = await Task.Run(() => CiWeatherReader.ReadAll(settingsPath));

            var (code, temp, alerts) = weather;

            _weatherAlerts.Clear();
            _weatherAlerts.AddRange(alerts);
            UpdateAlertItems();

            if (string.IsNullOrEmpty(code))
            {
                _reminderData.WeatherIcon = null;
                _reminderData.WeatherText = null;
            }
            else
            {
                var desc = CiWeatherReader.GetWeatherDescription(code) ?? code;
                _reminderData.WeatherText = string.IsNullOrEmpty(temp) ? desc : $"{temp}° {desc}";

                _reminderData.WeatherIcon = CiWeatherReader.WeatherIcons.TryGetValue(code, out var iconName)
                                    ? IconGlyph.Of(iconName)
                                    : IconGlyph.Of(LucideIconKind.Thermometer);
            }

            _weatherCode = string.IsNullOrEmpty(code) ? null : code;
            _weatherTempC = string.IsNullOrEmpty(temp) ? null : ParseTemp(temp);
            _rainHours = rainHours;
            RainReminderTitle = rainReminder ?? "";
            NotifyReminderChanged();
        }
        catch { }
    }

    private void UpdateAlertItems()
    {

        var cameraAlerts = _settings.ShowCameraReminder
            ? CameraAlertBuilder.Build(_settings.MonitoredCameras, _cameraService.Occupancy,
                                       _settings.CameraAlertFontSize)
            : new List<AlertInfo>();

        var merged = new List<AlertInfo>();
        if (_settings.ShowAlertsReminder) merged.AddRange(_weatherAlerts);
        merged.AddRange(cameraAlerts);

        var changed = merged.Count != _reminderData.Alerts.Count
            || !merged.Zip(_reminderData.Alerts).All(p =>
                p.First.Title == p.Second.Title && p.First.Level == p.Second.Level
                && p.First.Detail == p.Second.Detail && Math.Abs(p.First.FontSize - p.Second.FontSize) < 0.01);
        if (!changed) return;

        AlertItems.Clear();
        ExpandedAlertDetail = null;
        foreach (var a in merged)
            AlertItems.Add(new AlertDisplayItem
            {
                DisplayText = a.Title,
                Icon = IconGlyph.Of(a.IconName),
                Level = a.Level,
                Foreground = AlertBrush(a.Level, Chrome.IsLight),
                Detail = a.Detail,
                FontSize = a.FontSize,
            });

        _reminderData.Alerts.Clear();
        _reminderData.Alerts.AddRange(merged);
        NotifyReminderChanged();
    }

    private IBrush AlertBrush(string? level, bool light)
    {
        var hex = SemanticColors.AlertHex(level, light);
        return hex is null ? Chrome.TextPrimary : new SolidColorBrush(Color.Parse(hex));
    }

    private void NotifyReminderChanged()
    {
        OnPropertyChanged(nameof(WeatherIcon));
        OnPropertyChanged(nameof(WeatherText));
        OnPropertyChanged(nameof(WeatherBrush));
        OnPropertyChanged(nameof(RainReminderTitle));
        OnPropertyChanged(nameof(ShowRainReminder));
        OnPropertyChanged(nameof(ReminderText));
        OnPropertyChanged(nameof(CountdownText));
        OnPropertyChanged(nameof(ShowWeatherRow));
        OnPropertyChanged(nameof(ShowAlertsRow));
        OnPropertyChanged(nameof(ShowCountdownRow));
        OnPropertyChanged(nameof(ShowTextRow));
        OnPropertyChanged(nameof(ShowReminderPanel));
        OnPropertyChanged(nameof(RainSubtitle));
        OnPropertyChanged(nameof(HasRainSubtitle));
        UpdateWeatherSubtitle();
        UpdateCountdownSubtitle();
        UpdateReminderMerge();
        OnPropertyChanged(nameof(ShowReminderPanel));
    }

    private string CiDataDir => Path.GetFullPath(Path.Combine(Plugin.ConfigFolder!, "..", "..", ".."));
}

public class AlertDisplayItem : INotifyPropertyChanged
{
    public required string DisplayText { get; init; }

    public string? Icon { get; init; }

    public string? Level { get; init; }

    private IBrush _foreground = Brushes.White;

    public required IBrush Foreground
    {
        get => _foreground;
        set
        {
            _foreground = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Foreground)));
        }
    }

    public string? Detail { get; init; }

    public double FontSize { get; init; } = AlertInfo.DefaultFontSize;

    public double IconFontSize => Math.Max(8, FontSize - 1);

    public event PropertyChangedEventHandler? PropertyChanged;
}
