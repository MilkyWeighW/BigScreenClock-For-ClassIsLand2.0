using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace LargeScreenClockRevived.Models;

public sealed class ComponentLayout : INotifyPropertyChanged
{

    public const double MinScale = 0.1;

    public const double MaxScale = 2.0;

    public const double MinOffsetPercent = -100;

    public const double MaxOffsetPercent = 100;

    public const double MinOpacity = 0.0;

    public const double MaxOpacity = 1.0;

    public const double MinStretch = 0.1;

    public const double MaxStretch = 3.0;

    public const int DefaultCourseDays = 7;
    public const int MinCourseDays = 1;
    public const int MaxCourseDays = 7;

    public const int MinTextMaterial = 0;

    public const int MaxTextMaterial = 1;

    public const int TextMaterialNone = 0;

    public const int TextMaterialGlass = 1;

    public const double MinColorOverlayOpacity = 0;

    public const double MaxColorOverlayOpacity = 100;

    public const double MinVolumeBarWidthPercent = 10;

    public const double MaxVolumeBarWidthPercent = 100;

    public const double DefaultVolumeBarWidthPercent = 28;

    public const string DefaultRainColor = "#7FD4FF";

    private double _scale = 1.0;
    private double _offsetX;
    private double _offsetY;
    private bool _enabled = true;
    private int? _order;
    private double _opacity = 1.0;
    private double _stretchX = 1.0;
    private double _stretchY = 1.0;
    private string _fontFamily = "";
    private double _fontSize;
    private int _fontWeight;
    private int _textMaterial;
    private string _colorOverlay = "";
    private double _colorOverlayOpacity;
    private string _textContent = "";
    private string _textCarousel = "";
    private double _textCarouselSeconds;
    private string _fontColor = "";
    private int _textAlignment;
    private double _volumeBarWidthPercent = DefaultVolumeBarWidthPercent;
    private string _rainColor = DefaultRainColor;
    private int _courseDays = DefaultCourseDays;
    private bool _autoWrap = true;

    public double StretchX
    {
        get => _stretchX;
        set => Set(ref _stretchX, Math.Clamp(value, MinStretch, MaxStretch));
    }

    public double StretchY
    {
        get => _stretchY;
        set => Set(ref _stretchY, Math.Clamp(value, MinStretch, MaxStretch));
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string FontFamily
    {
        get => _fontFamily;
        set => Set(ref _fontFamily, value ?? "");
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double FontSize
    {
        get => _fontSize;
        set => Set(ref _fontSize, Math.Clamp(value, 0, 400));
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int FontWeight
    {
        get => _fontWeight;
        set => Set(ref _fontWeight, value <= 0 ? 0 : Math.Clamp(value, 100, 900));
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int TextMaterial
    {
        get => _textMaterial;
        set => Set(ref _textMaterial, Math.Clamp(value, MinTextMaterial, MaxTextMaterial));
    }

    /// <summary>颜色附加：附加到组件内容上的颜色（留空按白色处理）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string ColorOverlay
    {
        get => _colorOverlay;
        set => Set(ref _colorOverlay, value ?? "");
    }

    /// <summary>颜色附加的不透明度（百分比 0–100）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double ColorOverlayOpacity
    {
        get => _colorOverlayOpacity;
        set => Set(ref _colorOverlayOpacity, Math.Clamp(value, MinColorOverlayOpacity, MaxColorOverlayOpacity));
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string TextContent
    {
        get => _textContent;
        set => Set(ref _textContent, value ?? "");
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string TextCarousel
    {
        get => _textCarousel;
        set => Set(ref _textCarousel, value ?? "");
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double TextCarouselSeconds
    {
        get => _textCarouselSeconds;
        set => Set(ref _textCarouselSeconds, value <= 0 ? 0 : Math.Clamp(value, 2, 120));
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string FontColor
    {
        get => _fontColor;
        set => Set(ref _fontColor, value ?? "");
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int TextAlignment
    {
        get => _textAlignment;
        set => Set(ref _textAlignment, Math.Clamp(value, 0, 2));
    }

    /// <summary>自定义文本过长时自动换行；关闭后保持单行。</summary>
    public bool AutoWrap
    {
        get => _autoWrap;
        set => Set(ref _autoWrap, value);
    }

    public int CourseDays
    {
        get => _courseDays;
        set => Set(ref _courseDays, Math.Clamp(value, MinCourseDays, MaxCourseDays));
    }

    /// <summary>教室音量组件的音量条宽度（百分比 10–100）。</summary>
    public double VolumeBarWidthPercent
    {
        get => _volumeBarWidthPercent;
        set => Set(ref _volumeBarWidthPercent,
            Math.Clamp(value, MinVolumeBarWidthPercent, MaxVolumeBarWidthPercent));
    }

    /// <summary>降雨提醒组件的颜色（空串按默认色处理）。</summary>
    public string RainColor
    {
        get => _rainColor;
        set => Set(ref _rainColor, string.IsNullOrWhiteSpace(value) ? DefaultRainColor : value);
    }

    public double Scale
    {
        get => _scale;
        set => Set(ref _scale, Math.Clamp(value, MinScale, MaxScale));
    }

    public double OffsetX
    {
        get => _offsetX;
        set => Set(ref _offsetX, Math.Clamp(value, MinOffsetPercent, MaxOffsetPercent));
    }

    public double OffsetY
    {
        get => _offsetY;
        set => Set(ref _offsetY, Math.Clamp(value, MinOffsetPercent, MaxOffsetPercent));
    }

    public bool Enabled
    {
        get => _enabled;
        set => Set(ref _enabled, value);
    }

    public int? Order
    {
        get => _order;
        set => Set(ref _order, value);
    }

    public double Opacity
    {
        get => _opacity;
        set => Set(ref _opacity, Math.Clamp(value, MinOpacity, MaxOpacity));
    }

    public void Reset()
    {
        Scale = 1.0;
        OffsetX = 0;
        OffsetY = 0;
        Opacity = 1.0;
        StretchX = 1.0;
        StretchY = 1.0;
        FontFamily = "";
        FontSize = 0;
        FontWeight = 0;
        TextMaterial = 0;
        ColorOverlay = "";
        ColorOverlayOpacity = 0;
        TextCarouselSeconds = 0;
        FontColor = "";
        TextAlignment = 0;
        AutoWrap = true;
        CourseDays = DefaultCourseDays;
        VolumeBarWidthPercent = DefaultVolumeBarWidthPercent;
        RainColor = DefaultRainColor;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record ComponentDescriptor(
    string Id, string Name, string Description, string Glyph, bool DefaultEnabled = true);

public static class ComponentCatalog
{

    public static IReadOnlyList<ComponentDescriptor> All { get; } = new ComponentDescriptor[]
    {

new("clockHour", "时", "小时", "\uF361"),
        new("clockMinute", "分", "分钟", "\uF361"),
        new("clockSecond", "秒", "秒", "\uF361"),
        new("clockMs", "毫秒", "百分秒", "\uF361", DefaultEnabled: false),

new("date", "日期", "日期与星期", "\uE304"),
        new("weather", "天气", "天气与气温", "\uF467", DefaultEnabled: false),
        new("rainMerge", "降雨提醒（顶部）", "顶部降雨提醒", "\uF453", DefaultEnabled: false),
        new("textMerge", "文本提醒（顶部）", "顶部文本", "\uE3E4", DefaultEnabled: false),
        new("alertDetail", "预警详情", "顶部预警详情", "\uE9E4"),
        new("volume", "教室音量", "音量与分贝", "\uF00D"),
        new("counter", "吵闹计数", "吵闹次数", "\uE3E0"),
        new("weekCourses", "剩余课程", "显示后续指定天数的课程", "\uE787", DefaultEnabled: false),


new("earthquake", "地震警报", "地震预警", "\uE7C5"),
    };

    public static ComponentDescriptor? Find(string id)
    {
        var found = All.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));
        if (found is not null) return found;

        if (ComponentIds.TryGetImageInstanceId(id, out _))
            return new ComponentDescriptor(id, "贴纸", "自定义图片", "\uE9B2");

        if (ComponentIds.TryGetTextInstanceId(id, out _))
            return new ComponentDescriptor(id, "自定义文本", "多段文本与变量", "\uE8D2");

        return null;
    }
}
