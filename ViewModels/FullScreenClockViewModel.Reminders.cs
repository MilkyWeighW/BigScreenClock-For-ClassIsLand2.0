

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
    public bool ShowTextRow => _settings.ShowTextReminder && _reminderData.HasText;

    public bool ShowRainReminderPanel => ShowRainReminder && !ShowRainMergedInFirstRow;
    public bool ShowTextPanel => ShowTextRow && !ShowTextMergedInFirstRow;
    public bool ShowReminderPanel => _settings.ShowReminderPanel
        && (ShowAlertsRow || ShowRainReminderPanel || ShowTextPanel);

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

    private async Task RefreshRemindersNowAsync()
    {
        RefreshComponents();
        await RefreshWeatherAsync();
    }

    private void RefreshComponents()
    {
        try
        {
            var compService = _serviceProvider.GetService<IComponentsService>();
            var profile = compService?.CurrentComponents;
            if (profile is null) return;

            var texts = new List<string>();
            foreach (var line in profile.Lines)
                foreach (var child in line.Children)
                    CollectComponents(child, texts);

            _reminderData.TextContent = texts.Count > 0 ? string.Join("\n", texts) : null;
            NotifyReminderChanged();
        }
        catch { }
    }

    private void CollectComponents(ComponentSettings c, List<string> texts)
    {
        if (c.Settings is not null)
        {
            var txt = CiComponentsReader.Extract(c.Settings);
            if (!string.IsNullOrEmpty(txt)) texts.Add(txt);
        }
        if (c.Children is not null)
            foreach (var child in c.Children)
                CollectComponents(child, texts);
    }

    private void RequestWeatherRefresh() => _ = RefreshWeatherAsync();

    private async Task RefreshWeatherAsync()
    {
        _weatherReadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _weatherReadCts = cts;

        try
        {
            var snapshot = await _weatherProvider.ReadAsync(cts.Token);
            if (snapshot is null || cts.IsCancellationRequested || !ReferenceEquals(_weatherReadCts, cts))
                return;

            ApplyWeatherSnapshot(snapshot);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ViewModel] 读取天气失败：{ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_weatherReadCts, cts)) _weatherReadCts = null;
            cts.Dispose();
        }
    }

    private void ApplyWeatherSnapshot(WeatherSnapshot snapshot)
    {
        var code = snapshot.WeatherCode;
        var temp = snapshot.Temperature;

        _weatherAlerts.Clear();
        _weatherAlerts.AddRange(snapshot.Alerts);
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
        _rainHours = snapshot.RainHours;
        RainReminderTitle = snapshot.RainReminder ?? "";
        NotifyReminderChanged();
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
        OnPropertyChanged(nameof(ShowWeatherRow));
        OnPropertyChanged(nameof(ShowAlertsRow));
        OnPropertyChanged(nameof(ShowTextRow));
        OnPropertyChanged(nameof(ShowReminderPanel));
        OnPropertyChanged(nameof(RainSubtitle));
        OnPropertyChanged(nameof(HasRainSubtitle));
        UpdateWeatherSubtitle();
        UpdateReminderMerge();
        OnPropertyChanged(nameof(ShowReminderPanel));
    }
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
