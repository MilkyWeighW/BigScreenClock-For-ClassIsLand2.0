using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class SettingsTomlTests
{
    [Fact]
    public void RoundTripsAllNestedSettingsInstancesAndPresets()
    {
        var settings = new PluginSettings
        {
            WindowTitle = "完整配置",
            ShowDecibelMeter = false,
            HitokotoRefreshMinutes = 1,
            BackgroundKind = (int)BackgroundKind.CustomImage,
            BackgroundImageFile = "background-a.png",
            AnimationSpeed = 1.35,
            CameraAlertFontSize = 17,
            ShowClockColon = true,
            GlassMaterialBrightness = 42,
        };
        SettingsLayoutNormalizer.Normalize(settings);
        settings.BaseLayer.TintColor = "#112233";
        settings.BaseLayer.TintStrength = 42;
        settings.LightColors.Background = "#010203";
        settings.DarkColors.Font = "#F4F5F6";
        settings.MonitoredCameras.Add("camera-1");
        settings.MonitoredCameras.Add("camera-2");
        settings.ComponentLayouts["date"].OffsetY = 12;
        settings.ComponentLayouts["date"].TextContent = "多行\n文本\"引号\"";
        settings.ComponentLayouts["date"].ColorOverlay = "#AABBCC";
        settings.ComponentLayouts["date"].ColorOverlayOpacity = 60;
        settings.ComponentLayouts["clockHour"].TextMaterial = ComponentLayout.TextMaterialGlass;
        settings.ComponentLayouts["volume"].VolumeBarWidthPercent = 55;
        settings.ComponentLayouts["rainMerge"].RainColor = "#112233";

        var sticker = settings.AddImageInstance("sticker-a.png", stretch: 1);
        sticker.Name = "班徽";
        var text = settings.AddTextInstance();
        text.Name = "欢迎语";
        settings.GetComponentLayout(text.ComponentId).TextContent = "你好 {date}";

        var presetContent = PresetStore.Capture(settings);
        settings.Presets.Add(new SettingsPreset
        {
            Name = "预设 A",
            CreatedAt = "2026-05-06T07:08:09",
            Content = presetContent,
        });

        var toml = SettingsToml.Serialize(settings);
        Assert.Contains("windowTitle = \"完整配置\"", toml);
        Assert.Contains("[baseLayer]", toml);
        Assert.Contains("[[imageInstances]]", toml);
        Assert.Contains("[[presets]]", toml);

        var restored = SettingsStore.Deserialize(toml);
        Assert.NotNull(restored);

        Assert.Equal("完整配置", restored.WindowTitle);
        Assert.False(restored.ShowDecibelMeter);
        Assert.Equal(1, restored.HitokotoRefreshMinutes);
        Assert.Equal((int)BackgroundKind.CustomImage, restored.BackgroundKind);
        Assert.Equal("background-a.png", restored.BackgroundImageFile);
        Assert.Equal(1.35, restored.AnimationSpeed);
        Assert.Equal(17, restored.CameraAlertFontSize);
        Assert.True(restored.ShowClockColon);
        Assert.Equal(42, restored.GlassMaterialBrightness);
        Assert.Equal(ComponentLayout.TextMaterialGlass, restored.GetComponentLayout("clockHour").TextMaterial);
        Assert.Equal("#AABBCC", restored.GetComponentLayout("date").ColorOverlay);
        Assert.Equal(60, restored.GetComponentLayout("date").ColorOverlayOpacity);
        Assert.Equal(55, restored.GetComponentLayout("volume").VolumeBarWidthPercent);
        Assert.Equal("#112233", restored.GetComponentLayout("rainMerge").RainColor);
        Assert.Equal("#112233", restored.BaseLayer.TintColor);
        Assert.Equal(42, restored.BaseLayer.TintStrength);
        Assert.Equal("#010203", restored.LightColors.Background);
        Assert.Equal("#F4F5F6", restored.DarkColors.Font);
        Assert.Equal(new[] { "camera-1", "camera-2" }, restored.MonitoredCameras);
        Assert.Equal(12, restored.GetComponentLayout("date").OffsetY);
        Assert.Equal("多行\n文本\"引号\"", restored.GetComponentLayout("date").TextContent);

        var restoredSticker = Assert.Single(restored.ImageInstances);
        Assert.Equal(sticker.Id, restoredSticker.Id);
        Assert.Equal("班徽", restoredSticker.Name);
        Assert.Equal("sticker-a.png", restoredSticker.File);
        Assert.Equal(1, restoredSticker.Stretch);

        var restoredText = Assert.Single(restored.TextInstances);
        Assert.Equal(text.Id, restoredText.Id);
        Assert.Equal("欢迎语", restoredText.Name);
        Assert.Equal("你好 {date}", restored.GetComponentLayout(restoredText.ComponentId).TextContent);

        var restoredPreset = Assert.Single(restored.Presets);
        Assert.Equal("预设 A", restoredPreset.Name);
        Assert.Equal("2026-05-06T07:08:09", restoredPreset.CreatedAt);
        var presetSettings = PresetStore.Restore(restoredPreset.Content);
        Assert.NotNull(presetSettings);
        Assert.Equal("完整配置", presetSettings.WindowTitle);
        Assert.Equal("班徽", Assert.Single(presetSettings.ImageInstances).Name);
    }
}
