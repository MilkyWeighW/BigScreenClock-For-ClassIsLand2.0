using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using ClassIsland.Core.Controls;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Views;

/// <summary>
/// 一个「大屏组件」的通用外壳。
///
/// 大屏上每个能单独调整的元素（时钟、日期、天气、音量条……）都包一层这个控件，
/// 它按 <see cref="PluginSettings.GetComponentLayout"/> 里该组件的那一份
/// <see cref="ComponentLayout"/> 在自己身上叠加：
/// - 缩放（RenderTransform，不参与布局，所以拉大拉小不会把别的组件挤走）；
/// - 水平/垂直位移（同样是 RenderTransform，单位是大屏宽/高的百分比）；
/// - 非等比拉伸（<see cref="ComponentLayout.StretchX"/>/<see cref="ComponentLayout.StretchY"/>，即「长宽比」）；
/// - 字体（族/字号/字重）、逐组件前景色、文字材质（由背景层画在内容下面的玻璃底：
///   半透明 / 磨砂 / 真•高光折射，见 <see cref="BackdropLayer"/>）。
///
/// 显不显示、排在分区里的第几位由 <see cref="ClockSurface"/> 统一处理（那两件事要读 VM 的
/// 显示条件、还要动兄弟控件的顺序，放在外壳里够不着），这里只管「画在哪、多大、字长什么样」。
///
/// 为什么用 RenderTransform 而不是改 Margin/LayoutTransform：这面墙是绝对定位的叠层，
/// 改布局会把邻居顶走；而 RenderTransform 只影响画在哪，自然布局（时钟/音量条那套上下限位）
/// 一个字节都不动，默认值（1 / 0 / 0 / 1:1 / 无字体材质/无自定义色）下变换是单位矩阵、
/// 一个文字块都不改 —— 和改造前逐像素一致。变换后的内容本来就画在自然边界之外（Avalonia 不做裁剪），
/// 所以组件之间可以互相压着，这也是「时钟条压音量条」这类重叠能力存在的前提。
/// </summary>
public class ComponentHost : ContentControl
{
    /// <summary>对应的组件 id（见 <see cref="ComponentCatalog"/>），决定读哪一份布局。</summary>
    public static readonly StyledProperty<string> ComponentIdProperty =
        AvaloniaProperty.Register<ComponentHost, string>(nameof(ComponentId), string.Empty);

    private ComponentLayout? _layout;
    private ClockSurface? _surface;
    private bool _hooked;

    /// <summary>挂着的设置对象（用来听「一键重置把整张布局字典换掉」这种结构性变更）。</summary>
    private PluginSettings? _settings;

    /// <summary>内容呈现器：遍历里面的文字块、套字体与前景色都以它为根。</summary>
    private ContentPresenter? _presenter;

    /// <summary>登记给背景层的玻璃目标（没有材质 / 贴纸 / 还没找到背景层时为 null）。</summary>
    private GlassTarget? _glassTarget;

    /// <summary>负责画玻璃的背景层（ClockSurface 里的那一层，按类型在所在 ClockSurface 里找）。</summary>
    private BackdropLayer? _backdrop;

    /// <summary>「背景层还没挂上」时挂的补挂回调（只在材质开启时挂）。</summary>
    private bool _glassRetryHooked;

    /// <summary>
    /// 已经改过的文字块 → 它自己的原始字体值（以及最后一次写进去的值，见 <see cref="FontState"/>）。
    /// 记下来是为了「把字体改回默认」时能精确还原：绑定的（时钟字号/字体、课程信息字号……）
    /// 用 SetCurrentValue 只改当前值、不断绑定，还原后绑定照常工作。
    /// </summary>
    private readonly Dictionary<TextBlock, FontState> _textFonts = new();

    /// <summary>文字字体监听是否已挂上（只在真的设了字体时挂，默认值下不增加每帧成本）。</summary>
    private bool _fontsHooked;

    /// <summary>文字块 → 被自定义前景色覆盖之前的原始画刷（还原时回到这里）。</summary>
    private readonly Dictionary<TextBlock, AccentState> _textAccents = new();

    /// <summary>图标控件（FluentIcon 等）→ 被自定义前景色覆盖之前的原始画刷。</summary>
    private readonly Dictionary<Control, AccentState> _iconAccents = new();

    /// <summary>图标控件的前景色属性缓存（类型 → StyledProperty；null = 该控件没有可改的前景色）。</summary>
    private static readonly Dictionary<Type, StyledProperty<IBrush?>?> IconForegroundProperties = new();

    /// <summary>是否在听 LayoutUpdated 补上「后来才生成的文字/图标」的前景色（只在自定义颜色生效时挂）。</summary>
    private bool _foregroundHooked;

    public ComponentHost()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        RenderTransformOrigin = RelativePoint.Center;
        Template = new FuncControlTemplate<ComponentHost>(CreateTemplate);
    }

    public string ComponentId
    {
        get => GetValue(ComponentIdProperty);
        set => SetValue(ComponentIdProperty, value);
    }

    /// <summary>当前登记的玻璃目标（null = 没有材质 / 贴纸；调试/截图时可据此判断走了哪条路径）。</summary>
    public GlassTarget? MaterialTarget => _glassTarget;

    /// <summary>这个外壳是不是贴纸（<c>image:实例id</c>）。贴纸只是图片，字体/文字材质/自定义颜色一律不碰。</summary>
    private bool IsSticker => ComponentIds.TryGetImageInstanceId(ComponentId, out _);

    /// <summary>
    /// 模板只有一层内容呈现器。
    /// 文字材质不在这里加任何控件：玻璃底由背景层（<see cref="BackdropLayer"/>）统一画在内容下面，
    /// 这里只负责把这块外壳登记成它的一块玻璃目标。
    /// </summary>
    private static Control CreateTemplate(ComponentHost host, INameScope scope)
    {
        var presenter = new ContentPresenter { Name = "PART_ContentPresenter" };
        presenter[!ContentPresenter.ContentProperty] = host[!ContentProperty];
        presenter[!ContentPresenter.HorizontalContentAlignmentProperty] =
            host[!HorizontalContentAlignmentProperty];
        presenter[!ContentPresenter.VerticalContentAlignmentProperty] =
            host[!VerticalContentAlignmentProperty];

        host._presenter = presenter;
        return presenter;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // 位移是「大屏尺寸的百分比」，所以要拿到所在 ClockSurface 的实测尺寸；
        // 预览那一份也走同一条路（预览的 ClockSurface 尺寸就是预览框的尺寸）。
        _surface = this.FindAncestorOfType<ClockSurface>();
        if (_surface is not null) _surface.SizeChanged += OnSurfaceSizeChanged;

        ApplyCatalogZIndex();
        HookLayout();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_surface is not null)
        {
            _surface.SizeChanged -= OnSurfaceSizeChanged;
            _surface = null;
        }

        UnhookLayout();
    }

    /// <summary>
    /// 给每个外壳一个确定的层叠序号（同一父容器内的兄弟之间生效）：
    /// 按 <see cref="ComponentCatalog"/> 的清单顺序排，贴纸固定在最上面。
    /// 层叠与布局/显隐无关 —— 组件可以互相压着画，不会因为「被邻居盖住」就消失或被裁掉。
    /// </summary>
    private void ApplyCatalogZIndex()
    {
        var zIndex = CatalogZIndex(ComponentId);
        if (ZIndex != zIndex) ZIndex = zIndex;
    }

    /// <summary>清单里排第几就画第几层；贴纸（不在清单里）统一抬到最上面。</summary>
    private static int CatalogZIndex(string componentId)
    {
        if (ComponentIds.TryGetImageInstanceId(componentId, out _)) return 1000;

        var all = ComponentCatalog.All;
        for (var i = 0; i < all.Count; i++)
            if (string.Equals(all[i].Id, componentId, StringComparison.Ordinal))
                return i;

        return 0;
    }

    private void HookLayout()
    {
        if (_hooked) return;
        if (string.IsNullOrEmpty(ComponentId)) return;
        if (Plugin.Settings is not { } settings) return;

        _settings = settings;
        settings.PropertyChanged -= OnSettingsPropertyChanged;
        settings.PropertyChanged += OnSettingsPropertyChanged;

        _layout = settings.GetComponentLayout(ComponentId);
        _layout.PropertyChanged += OnLayoutPropertyChanged;
        _hooked = true;
        Apply();
    }

    private void UnhookLayout()
    {
        if (_settings is not null)
            _settings.PropertyChanged -= OnSettingsPropertyChanged;
        _settings = null;

        if (_layout is not null) _layout.PropertyChanged -= OnLayoutPropertyChanged;
        _layout = null;
        _hooked = false;

        UnhookForegroundUpdates();
        RestoreTextFonts();
        DetachGlass();
        RestoreTextAccents();
        RestoreIconAccents();
    }

    /// <summary>
    /// 「一键恢复默认设置」会把整张 ComponentLayouts 字典换成新的一份，
    /// 此时挂在旧 ComponentLayout 上的本控件收不到任何通知（外观看着没重置）。
    /// 这里只在字典里这一项的实例真的换了时才重挂；普通改值（同一实例）不触发重挂，
    /// 因为 <see cref="PluginSettings"/> 也会用同名属性通知冒泡每一次组件改动。
    /// </summary>
    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PluginSettings.ComponentLayouts)) return;
        if (_settings is not { } settings || string.IsNullOrEmpty(ComponentId)) return;
        if (ReferenceEquals(settings.GetComponentLayout(ComponentId), _layout)) return;

        UnhookLayout();
        HookLayout();
    }

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e) => Apply();

    private void OnSurfaceSizeChanged(object? sender, SizeChangedEventArgs e) => Apply();

    /// <summary>把当前布局叠到这一层壳上（默认值 = 单位矩阵、不动字体/颜色、无材质，与改造前逐像素一致）。</summary>
    private void Apply()
    {
        if (_layout is not { } layout) return;

        // 模板可能还没应用（OnAttachedToVisualTree 早于模板套用），此时 _presenter 都是 null，
        // 上色/字体会被误判成「没地方挂」。先逼一次模板，保证第一次 Apply 就能接上文字树。
        ApplyTemplate();

        // 不透明度不是变换，单独作用在整块壳上；默认 1 = 等于没有这一层。
        Opacity = layout.Opacity;

        ApplyTransform(layout);

        // 缩放/拉伸/位移只改 RenderTransform，不触发布局；玻璃层是照着布局回调重算矩形的，
        // 所以这里主动让它按新变换重算一次（没开材质时 _glassTarget 为 null，零开销）。
        if (_glassTarget is not null) _backdrop?.InvalidateGlass();

        // 贴纸只是图片：不套字体、不套文字材质、不改前景色。
        // 这几项在贴纸布局里本来就不该有（老配置的残留由 PluginSettings.MigrateStickerFontDefaults 清掉），
        // 这里再兜一道，保证永远不会往贴纸布局里回写字体相关状态。
        if (IsSticker)
        {
            UnhookForegroundUpdates();
            RestoreTextFonts();
            DetachGlass();
            RestoreTextAccents();
            RestoreIconAccents();
            return;
        }

        ApplyTextFonts(layout);
        ApplyForeground(layout);
        ApplyGlass(layout);
    }

    /// <summary>
    /// 缩放 + 长宽比 + 位移合成一个矩阵。三者都以**组件中心**为原点（RenderTransformOrigin = Center），
    /// 所以默认值（1,1,1,1 / 0,0）拼出来就是单位矩阵，与没有这一层完全一致。
    /// 位移仍按屏幕百分比算，换分辨率也还是同一个相对位置。
    /// </summary>
    private void ApplyTransform(ComponentLayout layout)
    {
        var surfaceWidth = _surface?.Bounds.Width ?? 0;
        var surfaceHeight = _surface?.Bounds.Height ?? 0;

        var scaleX = layout.Scale * layout.StretchX;
        var scaleY = layout.Scale * layout.StretchY;
        var dx = layout.OffsetX / 100.0 * surfaceWidth;
        var dy = layout.OffsetY / 100.0 * surfaceHeight;

        if (Math.Abs(scaleX - 1.0) < 1e-6 && Math.Abs(scaleY - 1.0) < 1e-6
            && Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01)
        {
            RenderTransform = null;
            return;
        }

        // 先按中心缩放/拉伸，再按屏幕百分比平移（Avalonia 行向量约定：左乘先作用）。
        RenderTransform = new MatrixTransform(
            Matrix.CreateScale(scaleX, scaleY) * Matrix.CreateTranslation(dx, dy));
    }

    // ===== 字体 =====

    /// <summary>
    /// 把三项字体设置作用到组件里的每一段文字。
    /// 默认值（空字体 / 字号 0 / 字重 0）时**一个文字块都不碰**，并还原之前改过的那些。
    /// </summary>
    private void ApplyTextFonts(ComponentLayout layout)
    {
        var useFamily = !string.IsNullOrWhiteSpace(layout.FontFamily);
        var useSize = layout.FontSize > 0;
        var useWeight = layout.FontWeight > 0;

        if (!useFamily && !useSize && !useWeight)
        {
            RestoreTextFonts();
            return;
        }

        HookFonts();
        ApplyTextFontsToTree(layout);
    }

    private void HookFonts()
    {
        if (_fontsHooked) return;
        _fontsHooked = true;
        LayoutUpdated += OnLayoutUpdatedForFonts;
    }

    /// <summary>
    /// 文字块是数据模板里现生现灭的（计数片段、音量五档、预警条目……），
    /// 所以布局一跑完就补一次：新出现的文字块照样能套上字体，已经套过的不会重复记快照。
    /// </summary>
    private void OnLayoutUpdatedForFonts(object? sender, EventArgs e)
    {
        if (_layout is not { } layout) return;
        ApplyTextFontsToTree(layout);
    }

    private void ApplyTextFontsToTree(ComponentLayout layout)
    {
        if (_presenter is null) return;
        if (!_fontsHooked) return;

        var texts = _presenter.GetVisualDescendants().OfType<TextBlock>().ToList();

        // 先摘掉已经不在树上的文字块：它们的快照留着会攥住旧控件（数据模板滚动/重建时）
        if (_textFonts.Count > 0)
        {
            foreach (var stale in _textFonts.Keys.Where(t => !t.IsAttachedToVisualTree()).ToList())
                _textFonts.Remove(stale);
        }

        foreach (var text in texts)
        {
            if (!_textFonts.TryGetValue(text, out var state))
            {
                state = new FontState
                {
                    OriginalFamily = text.GetValue(TextBlock.FontFamilyProperty),
                    OriginalSize = text.GetValue(TextBlock.FontSizeProperty),
                    OriginalWeight = text.GetValue(TextBlock.FontWeightProperty),
                };
                state.AppliedFamily = state.OriginalFamily;
                state.AppliedSize = state.OriginalSize;
                state.AppliedWeight = state.OriginalWeight;
                _textFonts[text] = state;
            }

            RefreshExternalFontValues(text, state);

            if (!string.IsNullOrWhiteSpace(layout.FontFamily))
            {
                try
                {
                    var family = FontFamily.Parse(layout.FontFamily);
                    text.SetCurrentValue(TextBlock.FontFamilyProperty, family);
                    state.AppliedFamily = family;
                    state.FamilyOverridden = true;
                }
                catch
                {
                    // 字体名写错不该让组件崩：保持默认字体
                }
            }
            else if (state.FamilyOverridden)
            {
                try { text.SetCurrentValue(TextBlock.FontFamilyProperty, state.OriginalFamily); } catch { /* 控件已销毁 */ }
                state.FamilyOverridden = false;
            }

            if (layout.FontSize > 0)
            {
                // SetCurrentValue 只改当前生效值、不断开绑定：
                // 时钟字号、课程信息字号这类仍有自己的绑定（用户调大屏字号时照常生效）
                text.SetCurrentValue(TextBlock.FontSizeProperty, layout.FontSize);
                state.AppliedSize = layout.FontSize;
                state.SizeOverridden = true;
            }
            else if (state.SizeOverridden)
            {
                try { text.SetCurrentValue(TextBlock.FontSizeProperty, state.OriginalSize); } catch { /* 控件已销毁 */ }
                state.SizeOverridden = false;
            }

            if (layout.FontWeight > 0)
            {
                var weight = ToFontWeight(layout.FontWeight);
                text.SetCurrentValue(TextBlock.FontWeightProperty, weight);
                state.AppliedWeight = weight;
                state.WeightOverridden = true;
            }
            else if (state.WeightOverridden)
            {
                try { text.SetCurrentValue(TextBlock.FontWeightProperty, state.OriginalWeight); } catch { /* 控件已销毁 */ }
                state.WeightOverridden = false;
            }
        }
    }

    /// <summary>
    /// 被覆盖的属性如果被外部改过（绑定更新：用户调了时钟字号、换了 CI 主界面字体），
    /// 就把外部这份记成新的原始值。不这样做的话，关掉组件字体后会退回第一次见到的那份旧值。
    /// </summary>
    private static void RefreshExternalFontValues(TextBlock text, FontState state)
    {
        var family = text.GetValue(TextBlock.FontFamilyProperty);
        if (!state.FamilyOverridden || !Equals(family, state.AppliedFamily))
            state.OriginalFamily = family;

        var size = text.GetValue(TextBlock.FontSizeProperty);
        if (!state.SizeOverridden || Math.Abs(size - state.AppliedSize) > 1e-6)
            state.OriginalSize = size;

        var weight = text.GetValue(TextBlock.FontWeightProperty);
        if (!state.WeightOverridden || weight != state.AppliedWeight)
            state.OriginalWeight = weight;
    }

    /// <summary>把 100~900 的整数映射到 Avalonia 的具名字重；范围已经被 <see cref="ComponentLayout"/> 钳过。</summary>
    private static FontWeight ToFontWeight(int weight)
    {
        if (weight >= 900) return FontWeight.Black;
        if (weight >= 800) return FontWeight.ExtraBold;
        if (weight >= 700) return FontWeight.Bold;
        if (weight >= 600) return FontWeight.SemiBold;
        if (weight >= 500) return FontWeight.Medium;
        if (weight >= 400) return FontWeight.Normal;
        if (weight >= 300) return FontWeight.Light;
        return FontWeight.ExtraLight;
    }

    /// <summary>把改过的文字块还原成被改之前的样子（字体改回默认、或组件离开可视树时调用）。</summary>
    private void RestoreTextFonts()
    {
        if (_fontsHooked)
        {
            LayoutUpdated -= OnLayoutUpdatedForFonts;
            _fontsHooked = false;
        }

        if (_textFonts.Count == 0) return;

        foreach (var (text, state) in _textFonts)
        {
            // 还原前先接住外部改过的新值，别用第一次的旧快照把已经变过的文字盖回去
            RefreshExternalFontValues(text, state);

            // 用 SetCurrentValue 还原：绑定的文字块（时钟/课程/地震）不会因为还原而丢绑定
            if (state.FamilyOverridden)
                try { text.SetCurrentValue(TextBlock.FontFamilyProperty, state.OriginalFamily); } catch { /* 控件已销毁 */ }
            if (state.SizeOverridden)
                try { text.SetCurrentValue(TextBlock.FontSizeProperty, state.OriginalSize); } catch { /* 控件已销毁 */ }
            if (state.WeightOverridden)
                try { text.SetCurrentValue(TextBlock.FontWeightProperty, state.OriginalWeight); } catch { /* 控件已销毁 */ }
        }

        _textFonts.Clear();
    }

    // ===== 逐组件前景色 =====

    /// <summary>
    /// 逐组件前景色（<see cref="ComponentLayout.AccentColor"/>）：文字与图标都用 SetCurrentValue
    /// 覆盖成自定义颜色，并留原始值快照，改回「跟随主题色」时还原（不断绑定）。
    ///
    /// 文字材质不再改文字前景：玻璃底由 <see cref="BackdropLayer"/> 画在内容下面，
    /// 文字照常按主题色/自定义色画在玻璃上面。
    /// </summary>
    private void ApplyForeground(ComponentLayout layout)
    {
        var accentColor = TryParseColor(layout.AccentColor);
        IBrush? accentBrush = accentColor is { } color ? new SolidColorBrush(color) : null;

        ApplyTextAccents(accentBrush);
        ApplyIconAccents(accentBrush);

        // 自定义颜色生效时，组件里会现生现灭的文字/图标（计数片段、预警条目……）也要跟上：
        // 挂 LayoutUpdated 每轮补一次，颜色关掉就立刻摘掉，默认值下不增加任何每帧成本。
        if (accentBrush is not null) HookForegroundUpdates();
        else UnhookForegroundUpdates();
    }

    private void HookForegroundUpdates()
    {
        if (_foregroundHooked) return;
        _foregroundHooked = true;
        LayoutUpdated += OnLayoutUpdatedForForeground;
    }

    private void UnhookForegroundUpdates()
    {
        if (!_foregroundHooked) return;
        _foregroundHooked = false;
        LayoutUpdated -= OnLayoutUpdatedForForeground;
    }

    /// <summary>
    /// 布局跑完后补一次前景色覆盖：文字走 <see cref="ApplyTextAccents"/>（材质生效时文字前景归材质管，
    /// 不能在这时候写颜色），图标永远由这里上色。没挂自定义颜色时这个回调根本不会挂上。
    /// </summary>
    private void OnLayoutUpdatedForForeground(object? sender, EventArgs e)
    {
        if (_layout is not { } layout || IsSticker) return;

        var accent = TryParseColor(layout.AccentColor);
        if (accent is not { } color)
        {
            UnhookForegroundUpdates();
            return;
        }

        var brush = new SolidColorBrush(color);
        ApplyTextAccents(brush);
        ApplyIconAccents(brush);
    }

    private static Color? TryParseColor(string hex)
        => string.IsNullOrWhiteSpace(hex) ? null : Color.TryParse(hex, out var color) ? color : null;

    /// <summary>
    /// 把组件里的文字前景色覆盖成 <paramref name="brush"/>；传 null 表示「跟随主题色」，
    /// 把之前覆盖过的文字还原成它自己的原始画刷。
    /// </summary>
    private void ApplyTextAccents(IBrush? brush)
    {
        if (_presenter is null) return;

        var texts = _presenter.GetVisualDescendants().OfType<TextBlock>().ToList();

        if (_textAccents.Count > 0)
        {
            foreach (var stale in _textAccents.Keys.Where(t => !t.IsAttachedToVisualTree()).ToList())
                _textAccents.Remove(stale);
        }

        foreach (var text in texts)
        {
            if (brush is null)
            {
                if (_textAccents.TryGetValue(text, out var existing))
                {
                    RestoreTextAccent(text, existing);
                    _textAccents.Remove(text);
                }
                continue;
            }

            if (!_textAccents.TryGetValue(text, out var state))
            {
                state = new AccentState { Original = text.GetValue(TextBlock.ForegroundProperty) };
                _textAccents[text] = state;
            }

            RefreshTextAccentOriginal(text, state);
            try { text.SetCurrentValue(TextBlock.ForegroundProperty, brush); } catch { /* 控件已销毁 */ }
            state.Applied = brush;
        }
    }

    private static void RefreshTextAccentOriginal(TextBlock text, AccentState state)
    {
        var current = text.GetValue(TextBlock.ForegroundProperty);
        if (state.Applied is null || !ReferenceEquals(current, state.Applied))
            state.Original = current;
    }

    private static void RestoreTextAccent(TextBlock text, AccentState state)
    {
        try
        {
            // 还是我们放的颜色才还原；外部已经改过（主题/材质）就以外部为准
            if (state.Applied is null
                || ReferenceEquals(text.GetValue(TextBlock.ForegroundProperty), state.Applied))
                text.SetCurrentValue(TextBlock.ForegroundProperty, state.Original);
        }
        catch { /* 控件已销毁 */ }
    }

    /// <summary>还原所有文字前景色覆盖（改回「跟随主题色」/组件离树时）。</summary>
    private void RestoreTextAccents()
    {
        if (_textAccents.Count == 0) return;
        foreach (var (text, state) in _textAccents)
            RestoreTextAccent(text, state);
        _textAccents.Clear();
    }

    /// <summary>图标控件的 Foreground 覆盖（FluentIcon）。材质不碰图标，颜色可以碰。</summary>
    private void ApplyIconAccents(IBrush? brush)
    {
        if (_presenter is null) return;

        var icons = _presenter.GetVisualDescendants()
            .OfType<FluentIcon>()
            .Cast<Control>()
            .ToList();

        if (_iconAccents.Count > 0)
        {
            foreach (var stale in _iconAccents.Keys.Where(c => !c.IsAttachedToVisualTree()).ToList())
                _iconAccents.Remove(stale);
        }

        foreach (var icon in icons)
        {
            var property = ResolveIconForegroundProperty(icon.GetType());
            if (property is null) continue;

            if (brush is null)
            {
                if (_iconAccents.TryGetValue(icon, out var existing))
                {
                    RestoreIconAccent(icon, property, existing);
                    _iconAccents.Remove(icon);
                }
                continue;
            }

            if (!_iconAccents.TryGetValue(icon, out var state))
            {
                state = new AccentState { Original = icon.GetValue(property) };
                _iconAccents[icon] = state;
            }

            var current = icon.GetValue(property);
            if (state.Applied is null || !ReferenceEquals(current, state.Applied))
                state.Original = current;

            try { icon.SetCurrentValue(property, brush); } catch { /* 控件已销毁 */ }
            state.Applied = brush;
        }
    }

    private static void RestoreIconAccent(Control icon, StyledProperty<IBrush?> property, AccentState state)
    {
        try
        {
            if (state.Applied is null || ReferenceEquals(icon.GetValue(property), state.Applied))
                icon.SetCurrentValue(property, state.Original);
        }
        catch { /* 控件已销毁 */ }
    }

    private void RestoreIconAccents()
    {
        if (_iconAccents.Count == 0) return;
        foreach (var (icon, state) in _iconAccents)
        {
            var property = ResolveIconForegroundProperty(icon.GetType());
            if (property is not null) RestoreIconAccent(icon, property, state);
        }
        _iconAccents.Clear();
    }

    /// <summary>
    /// 找图标控件的前景色属性：FluentIcon 继承自 <see cref="TemplatedControl"/>，直接用它的 Foreground；
    /// 万一宿主换了一种图标控件（自定义 ForegroundProperty），就从该类型已注册的属性里按名字找。
    /// 找不到返回 null —— 这个图标不参与逐组件上色，保持原样。
    /// </summary>
    private static StyledProperty<IBrush?>? ResolveIconForegroundProperty(Type type)
    {
        if (IconForegroundProperties.TryGetValue(type, out var cached)) return cached;

        StyledProperty<IBrush?>? property = null;

        // 先找这个控件（或它的基类）公开声明的 ForegroundProperty 静态字段：
        // FluentIcon 一般直接继承 TemplatedControl 的 Foreground，但万一某个版本自己重注册了同名属性，
        // 用基类那个就会改到「不参与渲染」的那份上，所以以最贴近实际类型的字段为准。
        var field = type.GetField(
            nameof(TemplatedControl.Foreground) + "Property",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static
            | System.Reflection.BindingFlags.FlattenHierarchy);
        if (field?.GetValue(null) is StyledProperty<IBrush?> declared) property = declared;

        if (property is null && typeof(TemplatedControl).IsAssignableFrom(type))
            property = TemplatedControl.ForegroundProperty;

        if (property is null)
        {
            foreach (var registered in AvaloniaPropertyRegistry.Instance.GetRegistered(type))
            {
                if (registered is StyledProperty<IBrush?> { Name: nameof(TemplatedControl.Foreground) } found)
                {
                    property = found;
                    break;
                }
            }
        }

        IconForegroundProperties[type] = property;
        return property;
    }

    // ===== 文字材质（背景层画的玻璃底）=====

    /// <summary>
    /// 把这块组件登记给 <see cref="BackdropLayer"/> 当玻璃目标。材质档位取
    /// <see cref="ComponentLayout.TextMaterial"/>（0 关闭 / 1 半透明 / 2 磨砂 / 3 真•高光折射）。
    ///
    /// 材质不碰文字本身：它是由背景层在**内容下面**画的一块真玻璃（玻璃底 + 折射）。
    /// 玻璃矩形每次布局都由 BackdropLayer 从这块外壳的实测矩形和渲染变换重新算，
    /// 所以缩放 / 拉伸 / 位移之后玻璃会跟着走，不会和组件错位。
    /// </summary>
    private void ApplyGlass(ComponentLayout layout)
    {
        if (IsSticker) { DetachGlass(); return; }
        if (layout.TextMaterial <= 0) { DetachGlass(); return; }

        if (_backdrop is null) _backdrop = FindBackdropLayer();
        if (_backdrop is null)
        {
            // 背景层可能比内容晚挂上：等下一次布局再找。
            HookGlassRetry();
            return;
        }

        if (_glassTarget is null)
        {
            _glassTarget = new GlassTarget { Visual = this };
            _backdrop.RegisterGlassTarget(_glassTarget);
        }

        var mode = (GlassMode)layout.TextMaterial;
        if (_glassTarget.Mode != mode)
        {
            _glassTarget.Mode = mode;
            _backdrop.InvalidateGlass();
        }

        UnhookGlassRetry();
    }

    /// <summary>在所在的 ClockSurface 里按类型找背景层（预览那份也会找到它自己那一层）。</summary>
    private BackdropLayer? FindBackdropLayer()
    {
        _surface ??= this.FindAncestorOfType<ClockSurface>();
        return _surface?.GetVisualDescendants().OfType<BackdropLayer>().FirstOrDefault();
    }

    private void HookGlassRetry()
    {
        if (_glassRetryHooked) return;
        _glassRetryHooked = true;
        LayoutUpdated += OnLayoutUpdatedForGlass;
    }

    private void UnhookGlassRetry()
    {
        if (!_glassRetryHooked) return;
        _glassRetryHooked = false;
        LayoutUpdated -= OnLayoutUpdatedForGlass;
    }

    private void OnLayoutUpdatedForGlass(object? sender, EventArgs e)
    {
        if (_layout is not { } layout || IsSticker || layout.TextMaterial <= 0)
        {
            UnhookGlassRetry();
            return;
        }
        ApplyGlass(layout);
    }

    /// <summary>摘掉玻璃目标（材质改回「关闭」/ 贴纸 / 组件离树时）。</summary>
    private void DetachGlass()
    {
        UnhookGlassRetry();
        if (_glassTarget is { } target)
        {
            _backdrop?.UnregisterGlassTarget(target);
            _glassTarget = null;
        }
        _backdrop = null;
    }

    /// <summary>一块文字的字体原始值 + 最后一次写进去的值（区分「我们的覆盖」与「外部改过」）。</summary>
    private sealed class FontState
    {
        public FontFamily OriginalFamily = FontFamily.Default;
        public double OriginalSize;
        public FontWeight OriginalWeight;
        public FontFamily AppliedFamily = FontFamily.Default;
        public double AppliedSize;
        public FontWeight AppliedWeight;
        public bool FamilyOverridden;
        public bool SizeOverridden;
        public bool WeightOverridden;
    }

    /// <summary>一块文字/图标被自定义前景色覆盖之前的样子，以及当前覆盖上去的画刷。</summary>
    private sealed class AccentState
    {
        public IBrush? Original;
        public IBrush? Applied;
    }
}
