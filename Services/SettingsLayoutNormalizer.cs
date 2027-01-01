using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public static class SettingsLayoutNormalizer
{
    public static ComponentLayout CreateDefaultLayout(string id)
    {
        var descriptor = ComponentCatalog.Find(id);
        var layout = new ComponentLayout { Enabled = descriptor?.DefaultEnabled ?? true };
        ApplyFactoryDefaults(layout, id);
        return layout;
    }

    public static ComponentLayout CloneLayout(ComponentLayout source)
    {
        var clone = new ComponentLayout();
        CopyLayoutValues(source, clone);
        return clone;
    }

    public static void CopyLayoutValues(ComponentLayout source, ComponentLayout target)
    {
        target.StretchX = source.StretchX;
        target.StretchY = source.StretchY;
        target.FontFamily = source.FontFamily;
        target.FontSize = source.FontSize;
        target.FontWeight = source.FontWeight;
        target.TextMaterial = source.TextMaterial;
        target.ColorOverlay = source.ColorOverlay;
        target.ColorOverlayOpacity = source.ColorOverlayOpacity;
        target.TextContent = source.TextContent;
        target.TextCarousel = source.TextCarousel;
        target.TextCarouselSeconds = source.TextCarouselSeconds;
        target.FontColor = source.FontColor;
        target.TextAlignment = source.TextAlignment;
        target.AutoWrap = source.AutoWrap;
        target.CourseDays = source.CourseDays;
        target.VolumeBarWidthPercent = source.VolumeBarWidthPercent;
        target.RainColor = source.RainColor;
        target.Scale = source.Scale;
        target.OffsetX = source.OffsetX;
        target.OffsetY = source.OffsetY;
        target.Enabled = source.Enabled;
        target.Order = source.Order;
        target.Opacity = source.Opacity;
    }

    public static BackdropLayerSettings CloneBackdropLayer(BackdropLayerSettings source)
    {
        var clone = new BackdropLayerSettings();
        CopyBackdropLayerValues(source, clone);
        return clone;
    }

    public static void CopyBackdropLayerValues(BackdropLayerSettings source, BackdropLayerSettings target)
    {
        target.Enabled = source.Enabled;
        target.SourceKind = source.SourceKind;
        target.Color = source.Color;
        target.ImageFile = source.ImageFile;
        target.TextureFile = source.TextureFile;
        target.TextureOpacity = source.TextureOpacity;
        target.Brightness = source.Brightness;
        target.Opacity = source.Opacity;
        target.Scale = source.Scale;
        target.TintColor = source.TintColor;
        target.TintStrength = source.TintStrength;
        target.BlurRadius = source.BlurRadius;
        target.DepthZoom = source.DepthZoom;
    }

    public static void Normalize(PluginSettings settings)
    {
        foreach (var descriptor in ComponentCatalog.All)
            settings.GetOrAddComponentLayout(descriptor.Id);

        var layouts = settings.ComponentLayouts;
        foreach (var key in layouts.Keys.ToList())
        {
            if (layouts[key] is null)
                layouts[key] = CreateDefaultLayout(key);
            else if (layouts[key].TextMaterial == ComponentLayout.TextMaterialGlass
                     && !ComponentIds.IsClockComponent(key))
                layouts[key].TextMaterial = ComponentLayout.TextMaterialNone;
        }

        foreach (var instance in settings.ImageInstances)
            settings.GetOrAddComponentLayout(instance.ComponentId);

        foreach (var instance in settings.TextInstances)
            settings.GetOrAddComponentLayout(instance.ComponentId);

        if (settings.BaseLayer is null)
            settings.BaseLayer = new BackdropLayerSettings();
    }

    private static void ApplyFactoryDefaults(ComponentLayout layout, string id)
    {
        if (ComponentIds.TryGetTextInstanceId(id, out _))
        {
            layout.TextContent = "自定义文本\n{date} {time}\n{hitokoto}\n{hitokoto_from}";
            layout.FontSize = 32;
            layout.FontWeight = 600;
            layout.FontColor = "#ffffff";
            layout.TextAlignment = 1;
            return;
        }

        switch (id)
        {
            case "clockHour":
            case "clockMinute":
            case "clockSecond":
            case "clockMs":
                layout.OffsetY = -15;
                layout.FontSize = 180;
                break;
            case "counter":
                layout.FontSize = 20;
                break;
            case "date":
                layout.OffsetX = 0;
                layout.OffsetY = 78;
                break;
            case "alertDetail":
                layout.OffsetX = 0;
                layout.OffsetY = 6;
                break;
            case "volume":
                layout.Scale = 0.71;
                break;
            case "weekCourses":
                layout.OffsetX = -38;
                layout.OffsetY = 10;
                break;
        }
    }
}
