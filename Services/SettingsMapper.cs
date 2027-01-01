using System.Collections.ObjectModel;
using System.Text.Json;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public static class SettingsMapper
{
    public static PluginSettings Clone(PluginSettings source)
    {
        var clone = new PluginSettings();
        CopyAllValues(source, clone);
        return clone;
    }

    public static void CopyPresetValues(PluginSettings source, PluginSettings target)
    {
        target.DecibelQuietThreshold = source.DecibelQuietThreshold;
        target.DecibelGoodThreshold = source.DecibelGoodThreshold;
        target.DecibelNormalThreshold = source.DecibelNormalThreshold;
        target.DecibelNoisyThreshold = source.DecibelNoisyThreshold;
        target.BackgroundColor = source.BackgroundColor;
        target.FontColor = source.FontColor;
        target.BackgroundSectionExpanded = source.BackgroundSectionExpanded;
        target.BackgroundImageFile = source.BackgroundImageFile;
        target.BackgroundImageStretch = source.BackgroundImageStretch;
        target.CustomImageFile = source.CustomImageFile;
        target.CustomImageStretch = source.CustomImageStretch;
        target.ImageInstances = CloneImageInstances(source.ImageInstances);
        target.GlobalFontFamily = source.GlobalFontFamily;
        target.BackgroundDim = source.BackgroundDim;
        target.BaseLayer = SettingsLayoutNormalizer.CloneBackdropLayer(source.BaseLayer ?? new BackdropLayerSettings());
        target.BackgroundKind = source.BackgroundKind;
        target.CurrentScreenZoom = source.CurrentScreenZoom;
        target.CurrentScreenDim = source.CurrentScreenDim;
        target.WallpaperZoom = source.WallpaperZoom;
        target.WallpaperBlurRadius = source.WallpaperBlurRadius;
        target.AnimationSpeed = source.AnimationSpeed;
        target.ProgressColor = source.ProgressColor;
        target.NoiseTitleColor = source.NoiseTitleColor;
        target.RainColor = source.RainColor;
        target.LightColors = CloneColorSet(source.LightColors);
        target.DarkColors = CloneColorSet(source.DarkColors);
        target.ShowDecibelMeter = source.ShowDecibelMeter;
        target.HitokotoSeparator = source.HitokotoSeparator;
        target.HitokotoOverflowMode = source.HitokotoOverflowMode;
        target.HitokotoMaxLength = source.HitokotoMaxLength;
        target.MicrophoneDeviceId = source.MicrophoneDeviceId;
        target.MicrophoneDeviceName = source.MicrophoneDeviceName;
        target.ShowBellTime = source.ShowBellTime;
        target.ShowNoisyCounter = source.ShowNoisyCounter;
        target.SkipFirst3Min = source.SkipFirst3Min;
        target.SkipFirstMinutes = source.SkipFirstMinutes;
        target.NoisySustainSeconds = source.NoisySustainSeconds;
        target.FallWindowSeconds = source.FallWindowSeconds;
        target.SamplingIntervalSeconds = source.SamplingIntervalSeconds;
        target.EnableNoiseDebugLog = source.EnableNoiseDebugLog;
        target.LogRetentionDays = source.LogRetentionDays;
        target.LogKeepByDuration = source.LogKeepByDuration;
        target.LogKeepMinutes = source.LogKeepMinutes;
        target.LogKeepMinKb = source.LogKeepMinKb;
        target.ClockFontSize = source.ClockFontSize;
        target.CountFontSize = source.CountFontSize;
        target.ShowClockColon = source.ShowClockColon;
        target.DateStyle = source.DateStyle;
        target.ClassicalDateTemplate = source.ClassicalDateTemplate ?? "";
        target.ClockPositionPercent = source.ClockPositionPercent;
        target.VolumePositionPercent = source.VolumePositionPercent;
        target.VolumeBarWidthPercent = source.VolumeBarWidthPercent;
        target.WindowTitle = source.WindowTitle ?? "";
        target.ShowReminderPanel = source.ShowReminderPanel;
        target.ShowWeatherReminder = source.ShowWeatherReminder;
        target.ShowAlertsReminder = source.ShowAlertsReminder;
        target.ShowTextReminder = source.ShowTextReminder;
        target.ShowRainReminder = source.ShowRainReminder;
        target.ShowEmojiSubtitles = source.ShowEmojiSubtitles;
        target.HitokotoApiUrl = source.HitokotoApiUrl;
        target.ShowTrayMenuEntry = source.ShowTrayMenuEntry;
        target.PauseWhenMinimized = source.PauseWhenMinimized;
        target.MinimizePauseMinutes = source.MinimizePauseMinutes;
        target.ShowCameraReminder = source.ShowCameraReminder;
        target.CameraAlertFontSize = source.CameraAlertFontSize;
        target.ShowEarthquakeReminder = source.ShowEarthquakeReminder;
        target.MonitoredCameras = new ObservableCollection<string>(source.MonitoredCameras);
        target.CameraListFilled = source.CameraListFilled;
        target.ComponentLayouts = CloneLayouts(source.ComponentLayouts);

#if DEBUG
        target.DebugShowComponentOutlines = source.DebugShowComponentOutlines;
        target.DebugWindowedMode = source.DebugWindowedMode;
#endif
    }

    public static void CopyAllValues(PluginSettings source, PluginSettings target)
    {
        using (target.SuspendNotifications())
        {
            CopyPresetValues(source, target);
            target.AppliedPaletteVariant = source.AppliedPaletteVariant;
            target.ClockSplitMigrationVersion = source.ClockSplitMigrationVersion;
            target.StickerFontMigrationVersion = source.StickerFontMigrationVersion;
            target.ComponentVisibilityMigrationVersion = source.ComponentVisibilityMigrationVersion;
            target.ComponentDefaultsMigrationVersion = source.ComponentDefaultsMigrationVersion;
            target.BackgroundDimMigrationVersion = source.BackgroundDimMigrationVersion;
            target.StickerMigrationVersion = source.StickerMigrationVersion;
            target.SchemaVersion = source.SchemaVersion;
            target.AdditionalData = CloneAdditionalData(source.AdditionalData);

            target.Presets.Clear();
            foreach (var preset in source.Presets)
            {
                target.Presets.Add(new SettingsPreset
                {
                    Name = preset.Name,
                    Json = preset.Json,
                    CreatedAt = preset.CreatedAt,
                });
            }
        }
    }

    public static void ClearAdditionalData(PluginSettings target) => target.AdditionalData = null;

    private static ObservableCollection<ImageInstance> CloneImageInstances(IEnumerable<ImageInstance> source)
        => new(source.Select(instance => instance.Clone()));

    private static ThemeColorSet CloneColorSet(ThemeColorSet source)
        => new()
        {
            Background = source.Background,
            Font = source.Font,
            NoiseTitle = source.NoiseTitle,
            Progress = source.Progress,
            Rain = source.Rain,
        };

    private static Dictionary<string, ComponentLayout> CloneLayouts(
        IReadOnlyDictionary<string, ComponentLayout> source)
    {
        var result = new Dictionary<string, ComponentLayout>(StringComparer.Ordinal);
        foreach (var (id, layout) in source)
        {
            if (layout is null) continue;
            result[id] = SettingsLayoutNormalizer.CloneLayout(layout);
        }

        return result;
    }

    private static Dictionary<string, JsonElement>? CloneAdditionalData(
        Dictionary<string, JsonElement>? source)
    {
        if (source is null || source.Count == 0) return null;
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (key, value) in source)
            result[key] = value.Clone();
        return result;
    }
}

public static class SettingsValidator
{
    public static bool TryValidate(PluginSettings? settings, out string? error)
    {
        if (settings is null)
        {
            error = "设置不能为空";
            return false;
        }

        if (settings.ComponentLayouts is null || settings.ImageInstances is null ||
            settings.MonitoredCameras is null || settings.Presets is null || settings.BaseLayer is null)
        {
            error = "设置集合不能为空";
            return false;
        }

        foreach (var (id, layout) in settings.ComponentLayouts)
        {
            if (string.IsNullOrWhiteSpace(id) || layout is null)
            {
                error = "组件布局包含无效条目";
                return false;
            }

            if (!IsFinite(layout.Scale) || !IsFinite(layout.OffsetX) || !IsFinite(layout.OffsetY) ||
                !IsFinite(layout.Opacity) || !IsFinite(layout.StretchX) || !IsFinite(layout.StretchY) ||
                !IsFinite(layout.FontSize) || !IsFinite(layout.TextCarouselSeconds))
            {
                error = $"组件布局 {id} 包含无效数值";
                return false;
            }
        }

        if (!IsFinite(settings.DecibelQuietThreshold) || !IsFinite(settings.DecibelGoodThreshold) ||
            !IsFinite(settings.DecibelNormalThreshold) || !IsFinite(settings.DecibelNoisyThreshold) ||
            !IsFinite(settings.BackgroundDim) || !IsFinite(settings.CurrentScreenZoom) ||
            !IsFinite(settings.CurrentScreenDim) || !IsFinite(settings.WallpaperZoom) ||
            !IsFinite(settings.WallpaperBlurRadius) || !IsFinite(settings.AnimationSpeed) ||
            !IsFinite(settings.NoisySustainSeconds) || !IsFinite(settings.FallWindowSeconds) ||
            !IsFinite(settings.SamplingIntervalSeconds) || !IsFinite(settings.ClockPositionPercent) ||
            !IsFinite(settings.VolumePositionPercent) || !IsFinite(settings.VolumeBarWidthPercent) ||
            !IsFinite(settings.CameraAlertFontSize))
        {
            error = "设置包含无效数值";
            return false;
        }

        error = null;
        return true;
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
