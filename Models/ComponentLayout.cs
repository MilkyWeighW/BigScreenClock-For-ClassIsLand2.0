using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace LargeScreenClockRevived.Models;

/// <summary>
/// 「组件」这一层的外观与位置设置：大屏上每个能单独调整的元素（时钟、日期、天气、音量条……）
/// 各自持有一份。
///
/// 全部字段都只做「在自然布局上叠加一点微调」：
/// - <see cref="Enabled"/> 默认开，关掉后这个组件在大屏上不渲染、也不占位；
/// - <see cref="Scale"/> 1 = 不缩放，是原始大小；
/// - <see cref="OffsetX"/> / <see cref="OffsetY"/> 0 = 不动，单位是大屏宽/高的百分比（换分辨率也还是同一个相对位置）；
/// - <see cref="Order"/> 决定同一分区里各组件谁先谁后（null = 按 <see cref="ComponentCatalog"/> 的清单顺序）。
/// 默认值下与「没有这套组件设置」逐像素一致。
///
/// 老配置里没有这些字段时，<see cref="Models.PluginSettings.GetComponentLayout"/> 会补一份默认值出来，
/// 所以升级上来的用户不会出现「组件位置全乱」。
/// </summary>
public sealed class ComponentLayout : INotifyPropertyChanged
{
    /// <summary>缩放倍率下限（10%：留出「几乎看不见但还占着位置」的极端档）。</summary>
    public const double MinScale = 0.1;

    /// <summary>缩放倍率上限。</summary>
    public const double MaxScale = 2.0;

    /// <summary>水平/垂直偏移百分比下限（-100 = 整整挪出一个屏宽/屏高）。</summary>
    public const double MinOffsetPercent = -100;

    /// <summary>水平/垂直偏移百分比上限（100 = 整整挪出一个屏宽/屏高）。</summary>
    public const double MaxOffsetPercent = 100;

    /// <summary>不透明度下限（0 = 完全透明，看不见但还占着布局）。</summary>
    public const double MinOpacity = 0.0;

    /// <summary>不透明度上限（1 = 完全不透明）。</summary>
    public const double MaxOpacity = 1.0;

    /// <summary>非等比拉伸下限（0.1 = 横向压到一成）。</summary>
    public const double MinStretch = 0.1;

    /// <summary>非等比拉伸上限（3 = 横向拉到三倍）。</summary>
    public const double MaxStretch = 3.0;

    /// <summary>文字材质（0 关闭 / 1 半透明 / 2 磨砂 / 3 真•高光折射，见 <see cref="GlassMode"/>）。</summary>
    public const int MinTextMaterial = 0;

    /// <summary>文字材质最大档位（= <see cref="GlassMode.Liquid"/>，与上游玻璃档位一一对应）。</summary>
    public const int MaxTextMaterial = (int)GlassMode.Liquid;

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
    private string _accentColor = "";
    private string _materialTint = "";

    /// <summary>
    /// 横向拉伸（长宽比的一半）：1 = 原始宽度，0.1~3。与 <see cref="Scale"/> 相乘，
    /// 用来单独把组件拉宽/压窄（比如把时钟拉成 16:9 的横幅）。
    /// </summary>
    public double StretchX
    {
        get => _stretchX;
        set => Set(ref _stretchX, Math.Clamp(value, MinStretch, MaxStretch));
    }

    /// <summary>纵向拉伸：1 = 原始高度，0.1~3。与 <see cref="Scale"/> 相乘。</summary>
    public double StretchY
    {
        get => _stretchY;
        set => Set(ref _stretchY, Math.Clamp(value, MinStretch, MaxStretch));
    }

    /// <summary>
    /// 组件内文字使用的字体族（FontFamily 名字，空 = 跟随大屏默认字体）。
    /// 由 <see cref="Views.ComponentHost"/> 施加给组件里的每一段文字。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string FontFamily
    {
        get => _fontFamily;
        set => Set(ref _fontFamily, value ?? "");
    }

    /// <summary>
    /// 组件内文字字号（像素，0 = 用组件自己的默认字号）。只影响文字，不影响图标与间距。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double FontSize
    {
        get => _fontSize;
        set => Set(ref _fontSize, Math.Clamp(value, 0, 400));
    }

    /// <summary>
    /// 字重（100~900，0 = 跟随默认）。400 = 常规，700 = 粗体。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int FontWeight
    {
        get => _fontWeight;
        set => Set(ref _fontWeight, value <= 0 ? 0 : Math.Clamp(value, 100, 900));
    }

    /// <summary>
    /// 组件文字材质（0 关闭 / 1 半透明 / 2 磨砂 / 3 真•高光折射，见 <see cref="GlassMode"/>）。
    /// 语义沿用上游的组件玻璃底：在组件内容下面垫一块玻璃（玻璃底 + 折射），
    /// 不是改文字字形填充；取值与上游 <c>PluginSettings.GlassMode</c> 的整数完全一致。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int TextMaterial
    {
        get => _textMaterial;
        set => Set(ref _textMaterial, Math.Clamp(value, MinTextMaterial, MaxTextMaterial));
    }

    /// <summary>
    /// 文字材质（滤色）的 tint（"#RRGGBB" / "#AARRGGBB"，空 = 主题色）。
    ///
    /// 1.4.3.0 起材质不再是「垫一块玻璃」，而是把文字前景按 <see cref="TextMaterial"/> 的档位
    /// （2 = Multiply，其余 = Screen）与 tint 做一次颜色混合，见 ComponentHost.ApplyTextTint。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string MaterialTint
    {
        get => _materialTint;
        set => Set(ref _materialTint, value ?? "");
    }

    // 混合模式由 TextMaterial 的档位表达（2 = Multiply，其余 = Screen），
    // 原来单独的 MaterialBlend 字段从没进过设置页，1.4.3 清掉。

    /// <summary>
    /// 组件内文字与图标的自定义前景色（"#RRGGBB" / "#AARRGGBB"，空 = 跟随主题色）。
    ///
    /// 只覆盖「文字与图标的前景色」，不碰进度条填充、背景块这些别的颜色通道 ——
    /// 那些颜色各有自己的设置项（进度条色、音量档位色……），一起改会把语义弄丢。
    /// 由 <see cref="Views.ComponentHost"/> 用 SetCurrentValue 施加并保留还原快照，
    /// 改回空串时文字/图标回到原来的主题色绑定。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string AccentColor
    {
        get => _accentColor;
        set => Set(ref _accentColor, value ?? "");
    }

    /// <summary>
    /// 整体缩放倍率：1 = 原始大小，0.1 = 缩到一成，2 = 放大一倍。
    /// 通过 RenderTransform 缩放，不参与布局，所以拉大拉小不会把别的组件挤走。
    /// </summary>
    public double Scale
    {
        get => _scale;
        set => Set(ref _scale, Math.Clamp(value, MinScale, MaxScale));
    }

    /// <summary>
    /// 水平偏移：占大屏宽度的百分比（-100 = 往左挪一整个屏宽，100 = 往右挪一整个屏宽）。
    /// 同样用 RenderTransform 做，自然布局（时钟/音量条那套上下限位）一个字节都不用改。
    /// </summary>
    public double OffsetX
    {
        get => _offsetX;
        set => Set(ref _offsetX, Math.Clamp(value, MinOffsetPercent, MaxOffsetPercent));
    }

    /// <summary>垂直偏移：占大屏高度的百分比。</summary>
    public double OffsetY
    {
        get => _offsetY;
        set => Set(ref _offsetY, Math.Clamp(value, MinOffsetPercent, MaxOffsetPercent));
    }

    /// <summary>
    /// 是否在大屏上显示这个组件（默认开）。
    /// 关掉后组件不渲染、也不占位（同一分区里后面的组件会自动补上来）。
    /// 这一项只管「显不显示」，不影响下面的大小/位置微调值——重新打开还是原来那套。
    /// </summary>
    public bool Enabled
    {
        get => _enabled;
        set => Set(ref _enabled, value);
    }

    /// <summary>
    /// 同一分区里的先后顺序：小的在前（排得更靠上/靠左），null = 按组件清单的默认顺序。
    /// 分区是固定的（顶部行 / 主体 / 底部行），顺序只在分区内部生效，不会把组件搬到别的区去。
    /// </summary>
    public int? Order
    {
        get => _order;
        set => Set(ref _order, value);
    }

    /// <summary>
    /// 整体不透明度：1 = 完全不透明（默认），0 = 完全透明（看不见，但仍占着布局位置）。
    /// 作用在整块组件的外壳上，文字、图标、进度条会一起变淡。
    /// </summary>
    public double Opacity
    {
        get => _opacity;
        set => Set(ref _opacity, Math.Clamp(value, MinOpacity, MaxOpacity));
    }

    /// <summary>这一份是不是全默认值（设置页拿它决定「恢复默认」按钮灰不灰）。不存盘，是算出来的。</summary>
    [JsonIgnore]
    public bool IsDefault =>
        Math.Abs(Scale - 1) < 0.0001 &&
        Math.Abs(OffsetX) < 0.0001 &&
        Math.Abs(OffsetY) < 0.0001 &&
        Math.Abs(Opacity - 1) < 0.0001 &&
        Math.Abs(StretchX - 1) < 0.0001 &&
        Math.Abs(StretchY - 1) < 0.0001 &&
        string.IsNullOrEmpty(FontFamily) &&
        FontSize <= 0 &&
        FontWeight == 0 &&
        TextMaterial == 0 &&
        string.IsNullOrEmpty(MaterialTint) &&
        string.IsNullOrEmpty(AccentColor);

    /// <summary>
    /// 恢复默认外观（大小 1、位置不动、不透明度 1、长宽比 1:1、无自定义字体/材质）。
    /// 不动启用状态与顺序——那是「显不显示/排第几」，不是外观。
    /// </summary>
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
        MaterialTint = "";
        AccentColor = "";
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// 一个可单独调整的大屏组件的固定信息（不存盘）：内部 id、显示名、说明、图标。
/// 布局数值在 <see cref="ComponentLayout"/> 里，这里只描述「有哪些组件」。
/// </summary>
/// <param name="Id">存盘用的稳定 id（改它会丢用户设置，别改）。</param>
/// <param name="Name">设置页显示的名字。</param>
/// <param name="Description">设置页那行的小字说明。</param>
/// <param name="Glyph">Fluent 图标码点（字形取自 ClassIsland 自带的 FluentSystemIcons 字体）。</param>
/// <param name="DefaultEnabled">
/// 首次出现（老配置里还没有这一项）时默认开不打开。天气 / 日期 / 倒计时与 ClassIsland
/// 主界面上的信息重合，1.4.0.0 起默认关掉，用户可在「组件」页签里重新加回来。
/// </param>
public sealed record ComponentDescriptor(
    string Id, string Name, string Description, string Glyph, bool DefaultEnabled = true);

/// <summary>
/// 大屏组件的清单与默认描述。顺序就是设置页「组件」页签里的顺序，按元素在大屏上从上到下排。
///
/// 这里刻意只列「看得见、能单独调」的元素：背景层与右下角的最小化/退出按钮不在其中
/// （前者是整屏底，后者是窗口操作，跟着窗口走）。
/// </summary>
public static class ComponentCatalog
{
    /// <summary>全部组件（顺序 = 设置页显示顺序 = 大屏从上到下）。</summary>
    public static IReadOnlyList<ComponentDescriptor> All { get; } = new ComponentDescriptor[]
    {
        // 时钟拆成四段独立组件（1.4.10）：每段各自一份布局、各自一套变形，可以单独缩放/拉伸/位移，
        // 也可以单独上色/套材质。毫秒默认关 —— 老用户升级上来不该凭空多出一段一直在跳的数字，
        // 旧版单一 clock 布局由 PluginSettings.MigrateClockSplit 复制给这四项。
        new("clockHour", "时", "大屏中央时钟的小时数字。", "\uF361"),
        new("clockMinute", "分", "大屏中央时钟的分钟数字。", "\uF361"),
        new("clockSecond", "秒", "大屏中央时钟的秒数字。", "\uF361"),
        new("clockMs", "毫秒", "大屏中央时钟的百分秒（两位，如 07）。", "\uF361", DefaultEnabled: false),
        // 下面三项与 ClassIsland 主界面（顶部课表栏）上的信息重合：1.4.0.0 起默认隐藏，
        // 老配置里已经显式开着的仍按用户的设置显示（迁移不覆盖 Enabled，只影响新补出来的布局）。
        new("date", "日期", "右上角的日期与副标题。", "\uE304", DefaultEnabled: false),
        new("weather", "天气", "顶部左侧的天气图标、气温与字幕。", "\uF467", DefaultEnabled: false),
        new("rainMerge", "降雨提醒（顶部）", "顶部那行里合并显示的「多久下雨」。", "\uF453", DefaultEnabled: false),
        new("countdownMerge", "倒计时（顶部）", "顶部那行里合并显示的倒计时。", "\uE161", DefaultEnabled: false),
        new("textMerge", "文本提醒（顶部）", "顶部那行里合并显示的文本组件内容。", "\uE3E4", DefaultEnabled: false),
        new("alertDetail", "预警详情", "顶部中间横向滚动的预警详情（鼠标悬停或点击预警时出现）。", "\uE9E4"),
        new("reminderPanel", "提醒面板", "左上角整块提醒面板（天气、预警、倒计时、文本、降雨）。", "\uE025", DefaultEnabled: false),
        new("volume", "教室音量", "音量标题、刻度条与五档文字。", "\uF00D"),
        new("counter", "吵闹计数", "左下角的吵闹次数与「正在记录」提示。", "\uE3E0"),
        new("course", "课程信息", "底部居中的当前课程与打铃时间。", "\uE215"),
        new("progress", "课程进度条", "屏幕最底部的整宽进度带。", "\uE5DF"),
        // 1.4.3.0：一言（v1.hitokoto.cn）。独立组件，默认开；位置由组件页的大小/位移调，
        // 默认落在主体区底部居中，不和音量条抢那一条竖线。
        new("quote", "一言", "底部居中的一句一言，打开大屏时取一次、每 10 分钟刷新。", "\uE8BD"),
        // 「自定义图片」不再作为静态组件存在：1.4.0.0 起统一由贴纸实例（image:<id>）承载，
        // 每个实例一张图、一份布局。旧配置的单图字段会在启动时迁移进第一个实例。
        new("earthquake", "地震警报", "地震预警插件报警时整屏正中的提示块。", "\uE7C5"),
    };

    /// <summary>按 id 找组件描述（找不到返回 null）。贴纸实例（<c>image:xxx</c>）也能找到一份合成出来的描述。</summary>
    public static ComponentDescriptor? Find(string id)
    {
        var found = All.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));
        if (found is not null) return found;

        if (ComponentIds.TryGetImageInstanceId(id, out _))
            return new ComponentDescriptor(id, "贴纸", "自选图片（贴纸）。", "\uE9B2");

        return null;
    }
}
