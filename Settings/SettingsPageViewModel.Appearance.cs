using Avalonia.Media;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Settings;

public sealed partial class SettingsPageViewModel
{
    public int DateStyleIndex
    {
        get => _settings.DateStyle;
        set
        {
            if (_settings.DateStyle == value) return;
            Commit(s => s.DateStyle = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsClassicalDateStyle));
        }
    }

    public bool IsClassicalDateStyle => _settings.DateStyle == 2;

    public string ClassicalDateTemplate
    {
        get => _settings.ClassicalDateTemplate;
        set
        {
            if (string.Equals(_settings.ClassicalDateTemplate, value, StringComparison.Ordinal)) return;
            Commit(s => s.ClassicalDateTemplate = value ?? "");
            OnPropertyChanged();
        }
    }

    public string DefaultClassicalTemplate => LunarDateText.DefaultTemplate;

    public double VolumeBarWidthPercent
    {
        get => _settings.VolumeBarWidthPercent;
        set
        {
            if (Math.Abs(_settings.VolumeBarWidthPercent - value) < 0.01) return;
            Commit(s => s.VolumeBarWidthPercent = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumeBarWidthPercentText));
        }
    }

    public string VolumeBarWidthPercentText => $"{_settings.VolumeBarWidthPercent:0}%";

    public bool ShowClockColon
    {
        get => _settings.ShowClockColon;
        set
        {
            if (_settings.ShowClockColon == value) return;
            Commit(s => s.ShowClockColon = value);
            OnPropertyChanged();
        }
    }

    public bool IsBackgroundSectionExpanded
    {
        get => _settings.BackgroundSectionExpanded;
        set
        {
            if (_settings.BackgroundSectionExpanded == value) return;
            Commit(s => s.BackgroundSectionExpanded = value);
            OnPropertyChanged();
        }
    }

    private void RefreshBackgroundPreview() => Preview.ScheduleRefresh();

    private void ApplyThemeFromSettings()
    {
        NotifyAllColorsChanged();
        Preview.ScheduleRefresh();
    }

    private void NotifyAllColorsChanged()
    {
        OnPropertyChanged(nameof(BackgroundColorValue));
        OnPropertyChanged(nameof(BackgroundColorBrush));
        OnPropertyChanged(nameof(BackgroundColorHex));
        OnPropertyChanged(nameof(FontColorValue));
        OnPropertyChanged(nameof(FontColorBrush));
        OnPropertyChanged(nameof(FontColorHex));
        OnPropertyChanged(nameof(ProgressColorValue));
        OnPropertyChanged(nameof(ProgressColorBrush));
        OnPropertyChanged(nameof(ProgressColorHex));
        OnPropertyChanged(nameof(NoiseTitleColorValue));
        OnPropertyChanged(nameof(NoiseTitleColorBrush));
        OnPropertyChanged(nameof(NoiseTitleColorHex));
        OnPropertyChanged(nameof(RainColorValue));
        OnPropertyChanged(nameof(RainColorBrush));
        OnPropertyChanged(nameof(RainColorHex));
    }

    public bool ShowWeatherReminder
    {
        get => _settings.ShowWeatherReminder;
        set { if (_settings.ShowWeatherReminder == value) return; Commit(s => s.ShowWeatherReminder = value); OnPropertyChanged(); }
    }

    public bool ShowAlertsReminder
    {
        get => _settings.ShowAlertsReminder;
        set { if (_settings.ShowAlertsReminder == value) return; Commit(s => s.ShowAlertsReminder = value); OnPropertyChanged(); }
    }

    public bool ShowTextReminder
    {
        get => _settings.ShowTextReminder;
        set { if (_settings.ShowTextReminder == value) return; Commit(s => s.ShowTextReminder = value); OnPropertyChanged(); }
    }

    public bool ShowRainReminder
    {
        get => _settings.ShowRainReminder;
        set { if (_settings.ShowRainReminder == value) return; Commit(s => s.ShowRainReminder = value); OnPropertyChanged(); }
    }

    public bool ShowCameraReminder
    {
        get => _settings.ShowCameraReminder;
        set { if (_settings.ShowCameraReminder == value) return; Commit(s => s.ShowCameraReminder = value); OnPropertyChanged(); }
    }

    public double CameraAlertFontSize
    {
        get => _settings.CameraAlertFontSize;
        set
        {
            if (Math.Abs(_settings.CameraAlertFontSize - value) < 0.01) return;
            BeginLayoutAdjust();
            Commit(s => s.CameraAlertFontSize = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(CameraAlertFontSizeText));
        }
    }

    public string CameraAlertFontSizeText => $"{_settings.CameraAlertFontSize:0}px";

    public bool ShowEarthquakeReminder
    {
        get => _settings.ShowEarthquakeReminder;
        set { if (_settings.ShowEarthquakeReminder == value) return; Commit(s => s.ShowEarthquakeReminder = value); OnPropertyChanged(); }
    }

    private bool _quakeAvailable;

    public bool ShowEarthquakePluginHint => !_quakeAvailable;

    private bool CheckEarthquakePlugin()
    {
        try { return _earthquakeReader.IsAvailable(); }
        catch { return false; }
    }

    public bool ShowTrayMenuEntry
    {
        get => _settings.ShowTrayMenuEntry;
        set { if (_settings.ShowTrayMenuEntry == value) return; Commit(s => s.ShowTrayMenuEntry = value); OnPropertyChanged(); }
    }

    public string HitokotoApiUrl
    {
        get => _settings.HitokotoApiUrl;
        set
        {
            var next = (value ?? "").Trim();
            if (string.Equals(_settings.HitokotoApiUrl, next, StringComparison.Ordinal)) return;
            Commit(s => s.HitokotoApiUrl = next);
            OnPropertyChanged();
            HitokotoService.Restart();
        }
    }

    public string HitokotoSeparator
    {
        get => _settings.HitokotoSeparator;
        set
        {
            var next = value ?? "";
            if (string.Equals(_settings.HitokotoSeparator, next, StringComparison.Ordinal)) return;
            Commit(s => s.HitokotoSeparator = next);
            OnPropertyChanged();
            HitokotoService.Restart();
        }
    }

    public int HitokotoOverflowMode
    {
        get => _settings.HitokotoOverflowMode;
        set
        {
            var next = Math.Clamp(value, 0, 1);
            if (_settings.HitokotoOverflowMode == next) return;
            Commit(s => s.HitokotoOverflowMode = next);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsHitokotoRetryMode));
            HitokotoService.Restart();
        }
    }

    public bool IsHitokotoRetryMode => _settings.HitokotoOverflowMode == 1;

    public double HitokotoMaxLength
    {
        get => _settings.HitokotoMaxLength;
        set
        {
            var next = Math.Clamp((int)Math.Round(value), 10, 120);
            if (_settings.HitokotoMaxLength == next) return;
            Commit(s => s.HitokotoMaxLength = next);
            OnPropertyChanged();
            OnPropertyChanged(nameof(HitokotoMaxLengthText));
            HitokotoService.Restart();
        }
    }

    public string HitokotoMaxLengthText => $"{_settings.HitokotoMaxLength} 字";

    public double HitokotoRefreshMinutes
    {
        get => _settings.HitokotoRefreshMinutes;
        set
        {
            var next = Math.Clamp((int)Math.Round(value), 1, 1440);
            if (_settings.HitokotoRefreshMinutes == next) return;
            Commit(s => s.HitokotoRefreshMinutes = next);
            OnPropertyChanged();
            OnPropertyChanged(nameof(HitokotoRefreshMinutesText));
            HitokotoService.RestartTimer();
        }
    }

    public string HitokotoRefreshMinutesText => $"{_settings.HitokotoRefreshMinutes} 分钟";

    public bool PauseWhenMinimized
    {
        get => _settings.PauseWhenMinimized;
        set { if (_settings.PauseWhenMinimized == value) return; Commit(s => s.PauseWhenMinimized = value); OnPropertyChanged(); }
    }

    public int MinimizePauseMinutes
    {
        get => _settings.MinimizePauseMinutes;
        set
        {
            if (_settings.MinimizePauseMinutes == value) return;
            Commit(s => s.MinimizePauseMinutes = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(MinimizePauseMinutesText));
        }
    }

    public string MinimizePauseMinutesText => $"{_settings.MinimizePauseMinutes} 分钟";

    private const string GlobalFontDefaultLabel = "默认（跟随 ClassIsland）";
    private IReadOnlyList<string>? _globalFontOptions;

    public IReadOnlyList<string> GlobalFontFamilyOptions =>
        _globalFontOptions ??= FontNameMatcher.GetOptions(GlobalFontDefaultLabel);

    public string GlobalFontFamilyOption
    {
        get => FontNameMatcher.MatchName(_settings.GlobalFontFamily) ?? GlobalFontDefaultLabel;
        set
        {
            var family = string.Equals(value, GlobalFontDefaultLabel, StringComparison.Ordinal)
                ? ""
                : (value ?? "");
            if (string.Equals(_settings.GlobalFontFamily, family, StringComparison.Ordinal)) return;
            Commit(s => s.GlobalFontFamily = family);
            OnPropertyChanged();
        }
    }

    public Color RainColorValue
    {
        get => DisplayColor(_settings.RainColor);
        set { Commit(s => s.RainColor = value.ToString()); NotifyColor(nameof(RainColorValue), nameof(RainColorBrush), nameof(RainColorHex)); }
    }

    private static Color DisplayColor(string hex)
    {
        try { return Color.Parse(hex); }
        catch { return Colors.Black; }
    }

    public Color BackgroundColorValue
    {
        get => DisplayColor(_settings.BackgroundColor);
        set { Commit(s => s.BackgroundColor = value.ToString()); NotifyColor(nameof(BackgroundColorValue), nameof(BackgroundColorBrush), nameof(BackgroundColorHex)); }
    }

    public Color FontColorValue
    {
        get => DisplayColor(_settings.FontColor);
        set { Commit(s => s.FontColor = value.ToString()); NotifyColor(nameof(FontColorValue), nameof(FontColorBrush), nameof(FontColorHex)); }
    }

    public Color ProgressColorValue
    {
        get => DisplayColor(_settings.ProgressColor);
        set { Commit(s => s.ProgressColor = value.ToString()); NotifyColor(nameof(ProgressColorValue), nameof(ProgressColorBrush), nameof(ProgressColorHex)); }
    }

    public Color NoiseTitleColorValue
    {
        get => DisplayColor(_settings.NoiseTitleColor);
        set { Commit(s => s.NoiseTitleColor = value.ToString()); NotifyColor(nameof(NoiseTitleColorValue), nameof(NoiseTitleColorBrush), nameof(NoiseTitleColorHex)); }
    }

    private void NotifyColor(params string[] names)
    {
        foreach (var name in names) OnPropertyChanged(name);
    }

    public IBrush BackgroundColorBrush => new SolidColorBrush(BackgroundColorValue);
    public string BackgroundColorHex => ToHexRgb(BackgroundColorValue);
    public IBrush FontColorBrush => new SolidColorBrush(FontColorValue);
    public string FontColorHex => ToHexRgb(FontColorValue);
    public IBrush ProgressColorBrush => new SolidColorBrush(ProgressColorValue);
    public string ProgressColorHex => ToHexRgb(ProgressColorValue);
    public IBrush NoiseTitleColorBrush => new SolidColorBrush(NoiseTitleColorValue);
    public string NoiseTitleColorHex => ToHexRgb(NoiseTitleColorValue);
    public IBrush RainColorBrush => new SolidColorBrush(RainColorValue);
    public string RainColorHex => ToHexRgb(RainColorValue);

    private static string ToHexRgb(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
