

using System.ComponentModel;
using Avalonia.Media;
using Avalonia.Styling;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Settings;

public partial class SettingsPage
{

    private bool CiIsDark => ActualThemeVariant != ThemeVariant.Light;

    private string CiDataDir => Path.GetFullPath(Path.Combine(Plugin.ConfigFolder!, "..", "..", ".."));

    public int DateStyleIndex
    {
        get => _settings.DateStyle;
        set
        {
            if (_settings.DateStyle == value) return;
            _settings.DateStyle = value;
            OnPropertyChanged(nameof(DateStyleIndex));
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
            _settings.ClassicalDateTemplate = value ?? "";
            OnPropertyChanged(nameof(ClassicalDateTemplate));
        }
    }

    public string DefaultClassicalTemplate => LunarDateText.DefaultTemplate;

    public double VolumeBarWidthPercent
    {
        get => _settings.VolumeBarWidthPercent;
        set
        {
            if (Math.Abs(_settings.VolumeBarWidthPercent - value) < 0.01) return;
            _settings.VolumeBarWidthPercent = value;
            OnPropertyChanged(nameof(VolumeBarWidthPercent));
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
            _settings.ShowClockColon = value;
            OnPropertyChanged(nameof(ShowClockColon));
        }
    }

    public bool IsBackgroundSectionExpanded
    {
        get => _settings.BackgroundSectionExpanded;
        set
        {
            if (_settings.BackgroundSectionExpanded == value) return;
            _settings.BackgroundSectionExpanded = value;
            OnPropertyChanged(nameof(IsBackgroundSectionExpanded));
        }
    }

    private void RefreshBackgroundPreview() => SchedulePreviewSync();

    private void ApplyThemeFromSettings()
    {
        NotifyAllColorsChanged();
        SchedulePreviewSync();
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

    public bool ShowReminderPanel
    {
        get => _settings.ShowReminderPanel;
        set { _settings.ShowReminderPanel = value; OnPropertyChanged(nameof(ShowReminderPanel)); }
    }

    public bool ShowWeatherReminder
    {
        get => _settings.ShowWeatherReminder;
        set { _settings.ShowWeatherReminder = value; OnPropertyChanged(nameof(ShowWeatherReminder)); }
    }

    public bool ShowAlertsReminder
    {
        get => _settings.ShowAlertsReminder;
        set { _settings.ShowAlertsReminder = value; OnPropertyChanged(nameof(ShowAlertsReminder)); }
    }

    public bool ShowTextReminder
    {
        get => _settings.ShowTextReminder;
        set { _settings.ShowTextReminder = value; OnPropertyChanged(nameof(ShowTextReminder)); }
    }

    public bool ShowRainReminder
    {
        get => _settings.ShowRainReminder;
        set { _settings.ShowRainReminder = value; OnPropertyChanged(nameof(ShowRainReminder)); }
    }

    public bool ShowCameraReminder
    {
        get => _settings.ShowCameraReminder;
        set { _settings.ShowCameraReminder = value; OnPropertyChanged(nameof(ShowCameraReminder)); }
    }

    public double CameraAlertFontSize
    {
        get => _settings.CameraAlertFontSize;
        set
        {
            if (Math.Abs(_settings.CameraAlertFontSize - value) < 0.01) return;
            BeginLayoutAdjust();
            _settings.CameraAlertFontSize = value;
            OnPropertyChanged(nameof(CameraAlertFontSize));
            OnPropertyChanged(nameof(CameraAlertFontSizeText));
        }
    }

    public string CameraAlertFontSizeText => $"{_settings.CameraAlertFontSize:0}px";

    public bool ShowEarthquakeReminder
    {
        get => _settings.ShowEarthquakeReminder;
        set { _settings.ShowEarthquakeReminder = value; OnPropertyChanged(nameof(ShowEarthquakeReminder)); }
    }

    public bool ShowEarthquakePluginHint => !_quakeAvailable;

    private static bool CheckEarthquakePlugin()
    {
        try
        {
            return Plugin.ServiceProvider is { } sp && new EarthquakeReader(sp).IsAvailable();
        }
        catch
        {
            return false;
        }
    }

    public bool ShowEmojiSubtitles
    {
        get => _settings.ShowEmojiSubtitles;
        set { _settings.ShowEmojiSubtitles = value; OnPropertyChanged(nameof(ShowEmojiSubtitles)); }
    }

    public bool ShowTrayMenuEntry
    {
        get => _settings.ShowTrayMenuEntry;
        set { _settings.ShowTrayMenuEntry = value; OnPropertyChanged(nameof(ShowTrayMenuEntry)); }
    }

    public string HitokotoApiUrl
    {
        get => _settings.HitokotoApiUrl;
        set
        {
            var next = (value ?? "").Trim();
            if (string.Equals(_settings.HitokotoApiUrl, next, StringComparison.Ordinal)) return;
            _settings.HitokotoApiUrl = next;
            OnPropertyChanged(nameof(HitokotoApiUrl));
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
            _settings.HitokotoSeparator = next;
            OnPropertyChanged(nameof(HitokotoSeparator));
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
            _settings.HitokotoOverflowMode = next;
            OnPropertyChanged(nameof(HitokotoOverflowMode));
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
            _settings.HitokotoMaxLength = next;
            OnPropertyChanged(nameof(HitokotoMaxLength));
            OnPropertyChanged(nameof(HitokotoMaxLengthText));
            HitokotoService.Restart();
        }
    }

    public string HitokotoMaxLengthText => $"{_settings.HitokotoMaxLength} 字";

    public bool PauseWhenMinimized
    {
        get => _settings.PauseWhenMinimized;
        set { _settings.PauseWhenMinimized = value; OnPropertyChanged(nameof(PauseWhenMinimized)); }
    }

    public int MinimizePauseMinutes
    {
        get => _settings.MinimizePauseMinutes;
        set
        {
            _settings.MinimizePauseMinutes = value;
            OnPropertyChanged(nameof(MinimizePauseMinutes));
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
            _settings.GlobalFontFamily = family;
            OnPropertyChanged(nameof(GlobalFontFamilyOption));
        }
    }

    public Color RainColorValue
    {
        get => DisplayColor(_settings.RainColor);
        set
        {
            _settings.RainColor = value.ToString();
            OnPropertyChanged(nameof(RainColorValue));
            OnPropertyChanged(nameof(RainColorBrush));
            OnPropertyChanged(nameof(RainColorHex));
        }
    }

    private static Color DisplayColor(string hex)
    {
        try { return Color.Parse(hex); }
        catch { return Colors.Black; }
    }

    public Color BackgroundColorValue
    {
        get => DisplayColor(_settings.BackgroundColor);
        set
        {
            _settings.BackgroundColor = value.ToString();
            OnPropertyChanged(nameof(BackgroundColorValue));
            OnPropertyChanged(nameof(BackgroundColorBrush));
            OnPropertyChanged(nameof(BackgroundColorHex));
        }
    }

    public Color FontColorValue
    {
        get => DisplayColor(_settings.FontColor);
        set
        {
            _settings.FontColor = value.ToString();
            OnPropertyChanged(nameof(FontColorValue));
            OnPropertyChanged(nameof(FontColorBrush));
            OnPropertyChanged(nameof(FontColorHex));
        }
    }

    public Color ProgressColorValue
    {
        get => DisplayColor(_settings.ProgressColor);
        set
        {
            _settings.ProgressColor = value.ToString();
            OnPropertyChanged(nameof(ProgressColorValue));
            OnPropertyChanged(nameof(ProgressColorBrush));
            OnPropertyChanged(nameof(ProgressColorHex));
        }
    }

    public Color NoiseTitleColorValue
    {
        get => DisplayColor(_settings.NoiseTitleColor);
        set
        {
            _settings.NoiseTitleColor = value.ToString();
            OnPropertyChanged(nameof(NoiseTitleColorValue));
            OnPropertyChanged(nameof(NoiseTitleColorBrush));
            OnPropertyChanged(nameof(NoiseTitleColorHex));
        }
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
