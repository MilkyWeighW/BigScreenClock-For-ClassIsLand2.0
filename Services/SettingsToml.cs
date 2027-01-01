using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using LargeScreenClockRevived.Models;
using Tomlyn;
using Tomlyn.Model;

namespace LargeScreenClockRevived.Services;

public static class SettingsToml
{
    public const string FormatName = "LargeScreenClockRevived.Settings";
    public const int FormatVersion = 1;

    public static bool TryParse(string? toml, out TomlTable table)
    {
        table = null!;
        if (string.IsNullOrWhiteSpace(toml)) return false;
        try
        {
            table = Toml.ToModel(toml.TrimStart('\uFEFF'), "Settings.toml");
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsToml] 解析 TOML 失败：{ex.Message}");
            return false;
        }
    }

    public static string Serialize(PluginSettings settings, bool includePresets = true)
        => Toml.FromModel(ToTable(settings, includePresets));

    public static byte[] SerializeUtf8(PluginSettings settings, bool includePresets = true)
        => new UTF8Encoding(false).GetBytes(Serialize(settings, includePresets));

    public static PluginSettings? Deserialize(string? toml)
    {
        if (!TryParse(toml, out var table)) return null;
        try
        {
            return FromTable(table);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsToml] 读取设置字段失败：{ex.Message}");
            return null;
        }
    }

    public static PluginSettings? DeserializeFragment(string? toml)
    {
        if (!TryParse(toml, out var table)) return null;
        try
        {
            return FromTable(table, includePresets: false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsToml] 读取设置片段失败：{ex.Message}");
            return null;
        }
    }

    public static TomlTable ToTable(PluginSettings settings, bool includePresets = true)
    {
        var table = new TomlTable
        {
            ["format"] = FormatName,
            ["version"] = (long)FormatVersion,

            ["decibelQuietThreshold"] = settings.DecibelQuietThreshold,
            ["decibelGoodThreshold"] = settings.DecibelGoodThreshold,
            ["decibelNormalThreshold"] = settings.DecibelNormalThreshold,
            ["decibelNoisyThreshold"] = settings.DecibelNoisyThreshold,

            ["backgroundColor"] = settings.BackgroundColor ?? "",
            ["fontColor"] = settings.FontColor ?? "",
            ["appliedPaletteVariant"] = (long)settings.AppliedPaletteVariant,
            ["backgroundSectionExpanded"] = settings.BackgroundSectionExpanded,
            ["backgroundImageFile"] = settings.BackgroundImageFile ?? "",
            ["backgroundImageStretch"] = (long)settings.BackgroundImageStretch,
            ["globalFontFamily"] = settings.GlobalFontFamily ?? "",

            ["backgroundDim"] = settings.BackgroundDim,
            ["backgroundKind"] = (long)settings.BackgroundKind,
            ["currentScreenZoom"] = settings.CurrentScreenZoom,
            ["currentScreenDim"] = settings.CurrentScreenDim,
            ["wallpaperZoom"] = settings.WallpaperZoom,
            ["wallpaperBlurRadius"] = settings.WallpaperBlurRadius,
            ["animationSpeed"] = settings.AnimationSpeed,

            ["progressColor"] = settings.ProgressColor ?? "",
            ["noiseTitleColor"] = settings.NoiseTitleColor ?? "",
            ["rainColor"] = settings.RainColor ?? "",

            ["showDecibelMeter"] = settings.ShowDecibelMeter,
            ["hitokotoSeparator"] = settings.HitokotoSeparator ?? "",
            ["hitokotoOverflowMode"] = (long)settings.HitokotoOverflowMode,
            ["hitokotoMaxLength"] = (long)settings.HitokotoMaxLength,
            ["hitokotoRefreshMinutes"] = (long)settings.HitokotoRefreshMinutes,
            ["hitokotoApiUrl"] = settings.HitokotoApiUrl ?? "",

            ["microphoneDeviceId"] = (long)settings.MicrophoneDeviceId,
            ["microphoneDeviceName"] = settings.MicrophoneDeviceName ?? "",

            ["showBellTime"] = settings.ShowBellTime,
            ["showNoisyCounter"] = settings.ShowNoisyCounter,
            ["skipFirst3Min"] = settings.SkipFirst3Min,
            ["skipFirstMinutes"] = (long)settings.SkipFirstMinutes,
            ["noisySustainSeconds"] = settings.NoisySustainSeconds,
            ["fallWindowSeconds"] = settings.FallWindowSeconds,
            ["samplingIntervalSeconds"] = settings.SamplingIntervalSeconds,
            ["enableNoiseDebugLog"] = settings.EnableNoiseDebugLog,
            ["logRetentionDays"] = (long)settings.LogRetentionDays,
            ["logKeepByDuration"] = settings.LogKeepByDuration,
            ["logKeepMinutes"] = (long)settings.LogKeepMinutes,
            ["logKeepMinKb"] = (long)settings.LogKeepMinKb,

            ["clockFontSize"] = (long)settings.ClockFontSize,
            ["countFontSize"] = (long)settings.CountFontSize,
            ["showClockColon"] = settings.ShowClockColon,
            ["dateStyle"] = (long)settings.DateStyle,
            ["classicalDateTemplate"] = settings.ClassicalDateTemplate ?? "",
            ["clockPositionPercent"] = settings.ClockPositionPercent,
            ["volumePositionPercent"] = settings.VolumePositionPercent,
            ["volumeBarWidthPercent"] = settings.VolumeBarWidthPercent,

            ["windowTitle"] = settings.WindowTitle ?? "",
            ["showWeatherReminder"] = settings.ShowWeatherReminder,
            ["showAlertsReminder"] = settings.ShowAlertsReminder,
            ["showTextReminder"] = settings.ShowTextReminder,
            ["showRainReminder"] = settings.ShowRainReminder,
            ["showTrayMenuEntry"] = settings.ShowTrayMenuEntry,

            ["pauseWhenMinimized"] = settings.PauseWhenMinimized,
            ["minimizePauseMinutes"] = (long)settings.MinimizePauseMinutes,
            ["showCameraReminder"] = settings.ShowCameraReminder,
            ["cameraAlertFontSize"] = settings.CameraAlertFontSize,
            ["showEarthquakeReminder"] = settings.ShowEarthquakeReminder,
            ["cameraListFilled"] = settings.CameraListFilled,
            ["monitoredCameras"] = StringArray(settings.MonitoredCameras),
        };

#if DEBUG
        table["debugShowComponentOutlines"] = settings.DebugShowComponentOutlines;
        table["debugWindowedMode"] = settings.DebugWindowedMode;
#endif

        table["baseLayer"] = BackdropToTable(settings.BaseLayer);
        table["lightColors"] = ColorsToTable(settings.LightColors);
        table["darkColors"] = ColorsToTable(settings.DarkColors);
        table["componentLayouts"] = LayoutsToTable(settings.ComponentLayouts);

        if (settings.ImageInstances.Count > 0)
            table["imageInstances"] = ImageInstancesToTable(settings.ImageInstances);
        if (settings.TextInstances.Count > 0)
            table["textInstances"] = TextInstancesToTable(settings.TextInstances);
        if (includePresets && settings.Presets.Count > 0)
            table["presets"] = PresetsToTable(settings.Presets);

        return table;
    }

    public static PluginSettings FromTable(TomlTable root, bool includePresets = true)
    {
        var settings = new PluginSettings();

        settings.DecibelQuietThreshold = D(root, "decibelQuietThreshold", settings.DecibelQuietThreshold);
        settings.DecibelGoodThreshold = D(root, "decibelGoodThreshold", settings.DecibelGoodThreshold);
        settings.DecibelNormalThreshold = D(root, "decibelNormalThreshold", settings.DecibelNormalThreshold);
        settings.DecibelNoisyThreshold = D(root, "decibelNoisyThreshold", settings.DecibelNoisyThreshold);

        settings.BackgroundColor = S(root, "backgroundColor", settings.BackgroundColor);
        settings.FontColor = S(root, "fontColor", settings.FontColor);
        settings.AppliedPaletteVariant = I(root, "appliedPaletteVariant", settings.AppliedPaletteVariant);
        settings.BackgroundSectionExpanded = B(root, "backgroundSectionExpanded", settings.BackgroundSectionExpanded);
        settings.BackgroundImageFile = S(root, "backgroundImageFile", settings.BackgroundImageFile);
        settings.BackgroundImageStretch = I(root, "backgroundImageStretch", settings.BackgroundImageStretch);
        settings.GlobalFontFamily = S(root, "globalFontFamily", settings.GlobalFontFamily);

        settings.BackgroundDim = D(root, "backgroundDim", settings.BackgroundDim);
        settings.BackgroundKind = I(root, "backgroundKind", settings.BackgroundKind);
        settings.CurrentScreenZoom = D(root, "currentScreenZoom", settings.CurrentScreenZoom);
        settings.CurrentScreenDim = D(root, "currentScreenDim", settings.CurrentScreenDim);
        settings.WallpaperZoom = D(root, "wallpaperZoom", settings.WallpaperZoom);
        settings.WallpaperBlurRadius = D(root, "wallpaperBlurRadius", settings.WallpaperBlurRadius);
        settings.AnimationSpeed = D(root, "animationSpeed", settings.AnimationSpeed);

        settings.ProgressColor = S(root, "progressColor", settings.ProgressColor);
        settings.NoiseTitleColor = S(root, "noiseTitleColor", settings.NoiseTitleColor);
        settings.RainColor = S(root, "rainColor", settings.RainColor);

        settings.ShowDecibelMeter = B(root, "showDecibelMeter", settings.ShowDecibelMeter);
        settings.HitokotoSeparator = S(root, "hitokotoSeparator", settings.HitokotoSeparator);
        settings.HitokotoOverflowMode = I(root, "hitokotoOverflowMode", settings.HitokotoOverflowMode);
        settings.HitokotoMaxLength = I(root, "hitokotoMaxLength", settings.HitokotoMaxLength);
        settings.HitokotoRefreshMinutes = I(root, "hitokotoRefreshMinutes", settings.HitokotoRefreshMinutes);
        settings.HitokotoApiUrl = S(root, "hitokotoApiUrl", settings.HitokotoApiUrl);

        settings.MicrophoneDeviceId = I(root, "microphoneDeviceId", settings.MicrophoneDeviceId);
        settings.MicrophoneDeviceName = S(root, "microphoneDeviceName", settings.MicrophoneDeviceName);

        settings.ShowBellTime = B(root, "showBellTime", settings.ShowBellTime);
        settings.ShowNoisyCounter = B(root, "showNoisyCounter", settings.ShowNoisyCounter);
        settings.SkipFirst3Min = B(root, "skipFirst3Min", settings.SkipFirst3Min);
        settings.SkipFirstMinutes = I(root, "skipFirstMinutes", settings.SkipFirstMinutes);
        settings.NoisySustainSeconds = D(root, "noisySustainSeconds", settings.NoisySustainSeconds);
        settings.FallWindowSeconds = D(root, "fallWindowSeconds", settings.FallWindowSeconds);
        settings.SamplingIntervalSeconds = D(root, "samplingIntervalSeconds", settings.SamplingIntervalSeconds);
        settings.EnableNoiseDebugLog = B(root, "enableNoiseDebugLog", settings.EnableNoiseDebugLog);
        settings.LogRetentionDays = I(root, "logRetentionDays", settings.LogRetentionDays);
        settings.LogKeepByDuration = B(root, "logKeepByDuration", settings.LogKeepByDuration);
        settings.LogKeepMinutes = I(root, "logKeepMinutes", settings.LogKeepMinutes);
        settings.LogKeepMinKb = I(root, "logKeepMinKb", settings.LogKeepMinKb);

        settings.ClockFontSize = I(root, "clockFontSize", settings.ClockFontSize);
        settings.CountFontSize = I(root, "countFontSize", settings.CountFontSize);
        settings.ShowClockColon = B(root, "showClockColon", settings.ShowClockColon);
        settings.DateStyle = I(root, "dateStyle", settings.DateStyle);
        settings.ClassicalDateTemplate = S(root, "classicalDateTemplate", settings.ClassicalDateTemplate);
        settings.ClockPositionPercent = D(root, "clockPositionPercent", settings.ClockPositionPercent);
        settings.VolumePositionPercent = D(root, "volumePositionPercent", settings.VolumePositionPercent);
        settings.VolumeBarWidthPercent = D(root, "volumeBarWidthPercent", settings.VolumeBarWidthPercent);

        settings.WindowTitle = S(root, "windowTitle", settings.WindowTitle);
        settings.ShowWeatherReminder = B(root, "showWeatherReminder", settings.ShowWeatherReminder);
        settings.ShowAlertsReminder = B(root, "showAlertsReminder", settings.ShowAlertsReminder);
        settings.ShowTextReminder = B(root, "showTextReminder", settings.ShowTextReminder);
        settings.ShowRainReminder = B(root, "showRainReminder", settings.ShowRainReminder);
        settings.ShowTrayMenuEntry = B(root, "showTrayMenuEntry", settings.ShowTrayMenuEntry);

        settings.PauseWhenMinimized = B(root, "pauseWhenMinimized", settings.PauseWhenMinimized);
        settings.MinimizePauseMinutes = I(root, "minimizePauseMinutes", settings.MinimizePauseMinutes);
        settings.ShowCameraReminder = B(root, "showCameraReminder", settings.ShowCameraReminder);
        settings.CameraAlertFontSize = D(root, "cameraAlertFontSize", settings.CameraAlertFontSize);
        settings.ShowEarthquakeReminder = B(root, "showEarthquakeReminder", settings.ShowEarthquakeReminder);
        settings.CameraListFilled = B(root, "cameraListFilled", settings.CameraListFilled);
        settings.MonitoredCameras = new ObservableCollection<string>(StringList(root, "monitoredCameras"));

#if DEBUG
        settings.DebugShowComponentOutlines = B(root, "debugShowComponentOutlines", settings.DebugShowComponentOutlines);
        settings.DebugWindowedMode = B(root, "debugWindowedMode", settings.DebugWindowedMode);
#endif

        if (root.TryGetValue("baseLayer", out var baseLayerValue) && baseLayerValue is not null)
        {
            if (baseLayerValue is not TomlTable baseLayer)
                throw new FormatException("字段 baseLayer 应为表");
            ReadBackdrop(baseLayer, settings.BaseLayer);
        }

        if (root.TryGetValue("lightColors", out var lightValue) && lightValue is not null)
            ReadColors(RequireTable(lightValue, "lightColors"), settings.LightColors);
        if (root.TryGetValue("darkColors", out var darkValue) && darkValue is not null)
            ReadColors(RequireTable(darkValue, "darkColors"), settings.DarkColors);

        var layouts = new Dictionary<string, ComponentLayout>(StringComparer.Ordinal);
        if (root.TryGetValue("componentLayouts", out var layoutsValue) && layoutsValue is not null)
        {
            var layoutsTable = RequireTable(layoutsValue, "componentLayouts");
            foreach (var (id, value) in layoutsTable)
            {
                if (string.IsNullOrWhiteSpace(id) || value is not TomlTable layoutTable)
                    throw new FormatException($"组件布局 {id} 格式无效");
                var layout = new ComponentLayout();
                ReadLayout(layoutTable, layout);
                layouts[id] = layout;
            }
        }
        settings.ComponentLayouts = layouts;

        var images = new ObservableCollection<ImageInstance>();
        foreach (var item in TableList(root, "imageInstances"))
        {
            var instance = new ImageInstance();
            var id = S(item, "id", "");
            if (id.Length > 0) instance.Id = id;
            instance.Name = S(item, "name", "");
            instance.File = S(item, "file", "");
            instance.Stretch = I(item, "stretch", 0);
            images.Add(instance);
        }
        settings.ImageInstances = images;

        var texts = new ObservableCollection<TextInstance>();
        foreach (var item in TableList(root, "textInstances"))
        {
            var instance = new TextInstance();
            var id = S(item, "id", "");
            if (id.Length > 0) instance.Id = id;
            instance.Name = S(item, "name", "");
            texts.Add(instance);
        }
        settings.TextInstances = texts;

        if (includePresets)
        {
            var presets = new ObservableCollection<SettingsPreset>();
            foreach (var item in TableList(root, "presets"))
            {
                var content = "";
                if (item.TryGetValue("settings", out var settingsValue) && settingsValue is not null)
                {
                    var settingsTable = RequireTable(settingsValue, "presets.settings");
                    settingsTable.Remove("presets");
                    content = Toml.FromModel(settingsTable);
                }

                presets.Add(new SettingsPreset
                {
                    Name = S(item, "name", ""),
                    CreatedAt = S(item, "createdAt", ""),
                    Content = content,
                });
            }
            settings.Presets = presets;
        }
        else
        {
            settings.Presets = new ObservableCollection<SettingsPreset>();
        }

        return settings;
    }

    private static TomlTable BackdropToTable(BackdropLayerSettings layer)
        => new()
        {
            ["enabled"] = layer.Enabled,
            ["sourceKind"] = (long)layer.SourceKind,
            ["color"] = layer.Color ?? "",
            ["imageFile"] = layer.ImageFile ?? "",
            ["textureFile"] = layer.TextureFile ?? "",
            ["textureOpacity"] = layer.TextureOpacity,
            ["brightness"] = layer.Brightness,
            ["opacity"] = layer.Opacity,
            ["scale"] = layer.Scale,
            ["tintColor"] = layer.TintColor ?? "",
            ["tintStrength"] = layer.TintStrength,
            ["blurRadius"] = layer.BlurRadius,
            ["depthZoom"] = layer.DepthZoom,
        };

    private static void ReadBackdrop(TomlTable table, BackdropLayerSettings layer)
    {
        layer.Enabled = B(table, "enabled", layer.Enabled);
        layer.SourceKind = I(table, "sourceKind", layer.SourceKind);
        layer.Color = S(table, "color", layer.Color);
        layer.ImageFile = S(table, "imageFile", layer.ImageFile);
        layer.TextureFile = S(table, "textureFile", layer.TextureFile);
        layer.TextureOpacity = D(table, "textureOpacity", layer.TextureOpacity);
        layer.Brightness = D(table, "brightness", layer.Brightness);
        layer.Opacity = D(table, "opacity", layer.Opacity);
        layer.Scale = D(table, "scale", layer.Scale);
        layer.TintColor = S(table, "tintColor", layer.TintColor);
        layer.TintStrength = D(table, "tintStrength", layer.TintStrength);
        layer.BlurRadius = D(table, "blurRadius", layer.BlurRadius);
        layer.DepthZoom = D(table, "depthZoom", layer.DepthZoom);
    }

    private static TomlTable ColorsToTable(ThemeColorSet colors)
        => new()
        {
            ["background"] = colors.Background ?? "",
            ["font"] = colors.Font ?? "",
            ["noiseTitle"] = colors.NoiseTitle ?? "",
            ["progress"] = colors.Progress ?? "",
            ["rain"] = colors.Rain ?? "",
        };

    private static void ReadColors(TomlTable table, ThemeColorSet colors)
    {
        colors.Background = S(table, "background", colors.Background);
        colors.Font = S(table, "font", colors.Font);
        colors.NoiseTitle = S(table, "noiseTitle", colors.NoiseTitle);
        colors.Progress = S(table, "progress", colors.Progress);
        colors.Rain = S(table, "rain", colors.Rain);
    }

    private static TomlTable LayoutsToTable(IReadOnlyDictionary<string, ComponentLayout> layouts)
    {
        var table = new TomlTable();
        foreach (var (id, layout) in layouts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (layout is null) continue;
            table[id] = LayoutToTable(layout);
        }
        return table;
    }

    private static TomlTable LayoutToTable(ComponentLayout layout)
    {
        var table = new TomlTable
        {
            ["scale"] = layout.Scale,
            ["offsetX"] = layout.OffsetX,
            ["offsetY"] = layout.OffsetY,
            ["opacity"] = layout.Opacity,
            ["stretchX"] = layout.StretchX,
            ["stretchY"] = layout.StretchY,
            ["fontFamily"] = layout.FontFamily ?? "",
            ["fontSize"] = layout.FontSize,
            ["fontWeight"] = (long)layout.FontWeight,
            ["textMaterial"] = (long)layout.TextMaterial,
            ["materialTint"] = layout.MaterialTint ?? "",
            ["textContent"] = layout.TextContent ?? "",
            ["textCarousel"] = layout.TextCarousel ?? "",
            ["textCarouselSeconds"] = layout.TextCarouselSeconds,
            ["fontColor"] = layout.FontColor ?? "",
            ["textAlignment"] = (long)layout.TextAlignment,
            ["courseDays"] = (long)layout.CourseDays,
            ["enabled"] = layout.Enabled,
        };
        if (layout.Order is { } order) table["order"] = (long)order;
        return table;
    }

    private static void ReadLayout(TomlTable table, ComponentLayout layout)
    {
        layout.Scale = D(table, "scale", layout.Scale);
        layout.OffsetX = D(table, "offsetX", layout.OffsetX);
        layout.OffsetY = D(table, "offsetY", layout.OffsetY);
        layout.Opacity = D(table, "opacity", layout.Opacity);
        layout.StretchX = D(table, "stretchX", layout.StretchX);
        layout.StretchY = D(table, "stretchY", layout.StretchY);
        layout.FontFamily = S(table, "fontFamily", layout.FontFamily);
        layout.FontSize = D(table, "fontSize", layout.FontSize);
        layout.FontWeight = I(table, "fontWeight", layout.FontWeight);
        layout.TextMaterial = I(table, "textMaterial", layout.TextMaterial);
        layout.MaterialTint = S(table, "materialTint", layout.MaterialTint);
        layout.TextContent = S(table, "textContent", layout.TextContent);
        layout.TextCarousel = S(table, "textCarousel", layout.TextCarousel);
        layout.TextCarouselSeconds = D(table, "textCarouselSeconds", layout.TextCarouselSeconds);
        layout.FontColor = S(table, "fontColor", layout.FontColor);
        layout.TextAlignment = I(table, "textAlignment", layout.TextAlignment);
        layout.CourseDays = I(table, "courseDays", layout.CourseDays);
        layout.Enabled = B(table, "enabled", layout.Enabled);
        layout.Order = NInt(table, "order", layout.Order);
    }

    private static TomlTableArray ImageInstancesToTable(IEnumerable<ImageInstance> instances)
    {
        var array = new TomlTableArray();
        foreach (var instance in instances)
        {
            array.Add(new TomlTable
            {
                ["id"] = instance.Id,
                ["name"] = instance.Name ?? "",
                ["file"] = instance.File ?? "",
                ["stretch"] = (long)instance.Stretch,
            });
        }
        return array;
    }

    private static TomlTableArray TextInstancesToTable(IEnumerable<TextInstance> instances)
    {
        var array = new TomlTableArray();
        foreach (var instance in instances)
        {
            array.Add(new TomlTable
            {
                ["id"] = instance.Id,
                ["name"] = instance.Name ?? "",
            });
        }
        return array;
    }

    internal static TomlTableArray PresetsToTable(IEnumerable<SettingsPreset> presets)
    {
        var array = new TomlTableArray();
        foreach (var preset in presets)
        {
            var settingsTable = new TomlTable();
            if (TryParse(preset.Content, out var parsed))
            {
                parsed.Remove("presets");
                settingsTable = parsed;
            }

            array.Add(new TomlTable
            {
                ["name"] = preset.Name ?? "",
                ["createdAt"] = preset.CreatedAt ?? "",
                ["settings"] = settingsTable,
            });
        }
        return array;
    }

    internal static TomlArray StringArray(IEnumerable<string> values)
    {
        var array = new TomlArray();
        foreach (var value in values) array.Add(value ?? "");
        return array;
    }

    private static string S(TomlTable table, string key, string fallback)
    {
        if (!table.TryGetValue(key, out var value) || value is null) return fallback;
        if (value is string text) return text;
        throw new FormatException($"字段 {key} 应为字符串");
    }

    private static bool B(TomlTable table, string key, bool fallback)
    {
        if (!table.TryGetValue(key, out var value) || value is null) return fallback;
        if (value is bool flag) return flag;
        throw new FormatException($"字段 {key} 应为布尔值");
    }

    private static int I(TomlTable table, string key, int fallback)
    {
        if (!table.TryGetValue(key, out var value) || value is null) return fallback;
        if (value is long number) return checked((int)number);
        throw new FormatException($"字段 {key} 应为整数");
    }

    private static int? NInt(TomlTable table, string key, int? fallback)
    {
        if (!table.TryGetValue(key, out var value) || value is null) return fallback;
        if (value is long number) return checked((int)number);
        throw new FormatException($"字段 {key} 应为整数");
    }

    private static double D(TomlTable table, string key, double fallback)
    {
        if (!table.TryGetValue(key, out var value) || value is null) return fallback;
        if (value is double number) return number;
        if (value is long integer) return integer;
        throw new FormatException($"字段 {key} 应为浮点数");
    }

    private static IReadOnlyList<string> StringList(TomlTable table, string key)
    {
        if (!table.TryGetValue(key, out var value) || value is null) return Array.Empty<string>();
        if (value is not TomlArray array) throw new FormatException($"字段 {key} 应为数组");
        var result = new List<string>();
        foreach (var item in array)
        {
            if (item is null) continue;
            if (item is not string text) throw new FormatException($"字段 {key} 只能包含字符串");
            result.Add(text);
        }
        return result;
    }

    private static IReadOnlyList<TomlTable> TableList(TomlTable table, string key)
    {
        if (!table.TryGetValue(key, out var value) || value is null) return Array.Empty<TomlTable>();
        if (value is not TomlTableArray array) throw new FormatException($"字段 {key} 应为表数组");
        var result = new List<TomlTable>();
        foreach (var item in array)
        {
            if (item is not TomlTable itemTable) throw new FormatException($"字段 {key} 包含无效条目");
            result.Add(itemTable);
        }
        return result;
    }

    private static TomlTable RequireTable(object value, string name)
        => value as TomlTable ?? throw new FormatException($"字段 {name} 应为表");
}
