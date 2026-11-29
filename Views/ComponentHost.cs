using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Platform;
using ClassIsland.Core.Controls;
using LargeScreenClockRevived.Helpers;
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
/// - 字体（族/字号/字重）、逐组件前景色、文字材质（**玻璃作用在字形上**：
///   1.4.3.0 起材质是「按混合模式做 tint 滤色」，不再是玻璃垫层，见 ApplyTextTint）。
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

    /// <summary>
    /// 上一次 Apply 生效的布局值签名（见 Apply）：没变就整段跳过。
    /// 用值元组而不是字符串：拖动滑块时每个宿主每秒会检查几十次，字符串插值会白白分配上千个短命对象。
    /// </summary>
    private (double Scale, double StretchX, double StretchY, double OffsetX, double OffsetY, double Opacity,
        string? FontFamily, double FontSize, int FontWeight, int TextMaterial, string? MaterialTint, string? AccentColor,
        int Width, int Height) _appliedSignature;

    private bool _hasAppliedSignature;

    /// <summary>挂着的设置对象（用来听「一键重置把整张布局字典换掉」这种结构性变更）。</summary>
    private PluginSettings? _settings;

    /// <summary>内容呈现器：遍历里面的文字块、套字体与前景色都以它为根。</summary>
    private ContentPresenter? _presenter;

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

    /// <summary>
    /// 文字材质档位。1.4.3.0 起材质是「按档位做混合模式滤色」，不再有玻璃纹理路径；
    /// 这里保留只读属性给调试与截图用，值恒为当前布局的 TextMaterial。
    /// </summary>
    public int TextMaterialMode => _layout?.TextMaterial ?? 0;

    /// <summary>这个外壳是不是贴纸（<c>image:实例id</c>）。贴纸只是图片，字体/文字材质/自定义颜色一律不碰。</summary>
    private bool IsSticker => ComponentIds.TryGetImageInstanceId(ComponentId, out _);

    /// <summary>
    /// 模板只有一层内容呈现器。
    /// 文字材质不在这里加任何控件，也不给文字垫任何面板：材质是把玻璃纹理当**字形填充**
    /// 写进 TextBlock.Foreground（见 ApplyGlass / RefreshGlyphGlass），所以内容树里
    /// 没有多出 Border / Background / 垫片，布局与改造前逐像素一致。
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
        RestoreTextAccents();
        RestoreIconAccents();
        RestoreTextHighlight();
        // 复位签名：离树时字体/材质都还原了，重新挂回来必须完整重套一遍，
        // 否则签名相同会被 Apply 的短路直接跳过，用户的字体/材质设置就丢了。
        _hasAppliedSignature = false;
        // 材质画刷也要还原：否则离树时留下的是被 tint 改过的前景，重新挂回/复用时颜色不对，
        // 字典里还会继续攥着已经销毁的文字块。
        RestoreTextTint();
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

        // 布局没变就直接返回：拖别的组件滑块 / 窗口尺寸没变时，每次 PropertyChanged 都会
        // 进来一趟，之前这里要遍历整棵文字树、重设字体与前景色，纯属重复劳动。
        // 位移是屏宽的百分比，所以把所在面的尺寸也算进签名。
        var surfaceWidth = _surface?.Bounds.Width ?? 0;
        var surfaceHeight = _surface?.Bounds.Height ?? 0;
        var signature = (layout.Scale, layout.StretchX, layout.StretchY, layout.OffsetX, layout.OffsetY,
            layout.Opacity, layout.FontFamily, layout.FontSize, layout.FontWeight, layout.TextMaterial,
            layout.MaterialTint, layout.AccentColor,
            (int)Math.Round(surfaceWidth), (int)Math.Round(surfaceHeight));
        if (_hasAppliedSignature && signature == _appliedSignature && _presenter is not null) return;
        _hasAppliedSignature = true;
        _appliedSignature = signature;

        // 不透明度不是变换，单独作用在整块壳上；默认 1 = 等于没有这一层。
        Opacity = layout.Opacity;

        ApplyTransform(layout);

        // 贴纸只是图片：不套字体、不套文字材质、不改前景色。
        // 这几项在贴纸布局里本来就不该有（老配置的残留由 PluginSettings.MigrateStickerFontDefaults 清掉），
        // 这里再兜一道，保证永远不会往贴纸布局里回写字体相关状态。
        if (IsSticker)
        {
            UnhookForegroundUpdates();
            RestoreTextFonts();
            RestoreTextAccents();
            RestoreIconAccents();
            return;
        }

        ApplyTextFonts(layout);

        // 1.4.3.0：材质回滚 —— 不再烘玻璃字形，改成按混合模式给文字做 tint 滤色。
        // 顺序：先把可能残留的逐组件颜色覆盖还原掉，再套滤色（滤色要拿到干净的原色）。
        ApplyForeground(layout);
        ApplyTextTint(layout);
        ApplyTextHighlight(layout);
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
        if (_layout is null) return;
        // 布局每完成一轮都会触发：合并成一次后台优先级的重扫，避免同一帧里反复遍历整棵文字树。
        if (_fontsRefreshQueued) return;
        _fontsRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _fontsRefreshQueued = false;
            if (_layout is { } latest) ApplyTextFontsToTree(latest);
        }, DispatcherPriority.Background);
    }

    /// <summary>字体重扫是否已经排进 UI 队列（见 <see cref="OnLayoutUpdatedForFonts"/>）。</summary>
    private bool _fontsRefreshQueued;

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
                // 1.4.3.0：按名称匹配系统字体（大小写不敏感、支持部分匹配），
                // 匹配不到就回退到这段文字当前继承的字体 —— 也就是音量条用的那套字体。
                var family = FontNameMatcher.Resolve(layout.FontFamily, state.OriginalFamily);
                text.SetCurrentValue(TextBlock.FontFamilyProperty, family);
                state.AppliedFamily = family;
                state.FamilyOverridden = true;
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


    // ===== 1.4.3.0：文字材质 = 混合模式滤色（替代原来的玻璃字形烘焙）=====

    /// <summary>每段文字被滤色之前的原始前景画刷，材质关掉时用它还原。</summary>
    private readonly Dictionary<TextBlock, IBrush?> _textTintOriginal = new();

    /// <summary>
    /// 把每段文字的前景与 tint 按 <see cref="ComponentLayout.TextMaterial"/> 的档位混合：
    /// Screen（滤色，默认）或 Multiply（正片叠底）。作用在文字 overlay 上，
    /// 等效于对文字做一次 Skia 的 SKColorFilter + 混合模式；tint 空 = 主题色。
    /// 关闭材质 / 贴纸 / 取不到 tint 时还原原始画刷。
    /// </summary>
    private void ApplyTextTint(ComponentLayout layout)
    {
        if (IsSticker || layout.TextMaterial <= 0 || _presenter is null)
        {
            RestoreTextTint();
            return;
        }

        // 数据模板会现生现灭文字块（计数片段、预警条目……）：材质开启期间挂一个合并节流的
        // LayoutUpdated 钩子，保证新出现的文字也能补上 tint（Apply 的签名短路不会再每次全树重扫）。
        HookTintUpdates();

        var tint = TryParseColor(string.IsNullOrWhiteSpace(layout.MaterialTint)
            ? DefaultMaterialTint()
            : layout.MaterialTint);
        if (tint is not { } tintColor)
        {
            RestoreTextTint();
            return;
        }

        foreach (var text in _presenter.GetVisualDescendants().OfType<TextBlock>())
        {
            if (!_textTintOriginal.ContainsKey(text))
                _textTintOriginal[text] = text.GetValue(TextBlock.ForegroundProperty);

            var baseColor = (_textTintOriginal[text] as ISolidColorBrush)?.Color ?? tintColor;
            // 档位 2 = 正片叠底，其余（1 / 3）= 滤色
            var blended = layout.TextMaterial == 2
                ? Multiply(baseColor, tintColor)
                : Screen(baseColor, tintColor);

            // 颜色没变就别再写一遍：每次 SetCurrentValue 都会让这段文字失效重绘，
            // 而主题色/材质档位不变时，拖滑块、窗口重排都会重复走到这里。
            if (_textTintColors.TryGetValue(text, out var applied) && applied == blended) continue;
            _textTintColors[text] = blended;

            try { text.SetCurrentValue(TextBlock.ForegroundProperty, GetTintBrush(blended)); }
            catch { /* 控件已销毁 */ }
        }
    }

    /// <summary>每段文字当前被滤成的颜色（用于跳过无变化的重复赋值）。</summary>
    private readonly Dictionary<TextBlock, Color> _textTintColors = new();

    /// <summary>每段文字被高亮之前的背景画刷（关闭高亮 / 组件离树时还原）。</summary>
    private readonly Dictionary<TextBlock, IBrush?> _textHighlightOriginal = new();

    /// <summary>每段文字被高亮之前的 Padding（高亮时左右各留 2px，荧光笔才不会贴着字边）。</summary>
    private readonly Dictionary<TextBlock, Thickness> _textHighlightPadding = new();

    private bool _highlightHooked;
    private bool _highlightRefreshQueued;

    /// <summary>
    /// 重点高亮（1.5.1）：把组件布局里的 AccentColor 当作「荧光笔」底色垫在每段文字背后，
    /// 文字本身的颜色与字重不动 —— 也就是图片里那种「重点文字被标出来」的效果。
    /// 半透明（约 40%）是为了让背景仍能透出来，不至于像贴了一块实心色卡。
    /// </summary>
    private void ApplyTextHighlight(ComponentLayout layout)
    {
        if (_presenter is null) return;

        if (string.IsNullOrWhiteSpace(layout.AccentColor) || TryParseColor(layout.AccentColor) is not { } color)
        {
            RestoreTextHighlight();
            return;
        }

        // 数据模板会现生现灭文字块：高亮开着期间挂一个合并节流的布局钩子，给新文字补上底色。
        HookHighlightUpdates();

        // 用宿主自身的视觉子树找文字（不只 _presenter）：内容可能还没生成完，
        // 钩子会在下一次布局后重试，不会因此永远漏掉。
        var texts = this.GetVisualDescendants().OfType<TextBlock>().ToList();
        if (texts.Count == 0) return;

        var brush = new SolidColorBrush(Color.FromArgb(0x4D, color.R, color.G, color.B));
        foreach (var text in texts)
        {
            if (!_textHighlightOriginal.ContainsKey(text))
            {
                _textHighlightOriginal[text] = text.GetValue(TextBlock.BackgroundProperty);
                _textHighlightPadding[text] = text.Padding;
            }

            try
            {
                text.SetCurrentValue(TextBlock.BackgroundProperty, brush);
                text.SetCurrentValue(TextBlock.PaddingProperty, new Thickness(2, 0, 2, 0));
            }
            catch { /* 控件已销毁 */ }
        }
    }

    private void RestoreTextHighlight()
    {
        UnhookHighlightUpdates();

        foreach (var (text, brush) in _textHighlightOriginal)
        {
            try { text.SetCurrentValue(TextBlock.BackgroundProperty, brush); } catch { }
        }

        foreach (var (text, padding) in _textHighlightPadding)
        {
            try { text.SetCurrentValue(TextBlock.PaddingProperty, padding); } catch { }
        }

        _textHighlightOriginal.Clear();
        _textHighlightPadding.Clear();
    }

    private void HookHighlightUpdates()
    {
        if (_highlightHooked) return;
        _highlightHooked = true;
        LayoutUpdated += OnLayoutUpdatedForHighlight;
    }

    private void UnhookHighlightUpdates()
    {
        if (!_highlightHooked) return;
        _highlightHooked = false;
        LayoutUpdated -= OnLayoutUpdatedForHighlight;
    }

    private void OnLayoutUpdatedForHighlight(object? sender, EventArgs e)
    {
        if (_layout is not { } layout || string.IsNullOrWhiteSpace(layout.AccentColor)) return;
        if (_highlightRefreshQueued) return;

        _highlightRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _highlightRefreshQueued = false;
            if (_layout is { } latest && !string.IsNullOrWhiteSpace(latest.AccentColor)) ApplyTextHighlight(latest);
        }, DispatcherPriority.Background);
    }

    /// <summary>滤色画刷缓存：同一主题色只建一个实例，不再每次 Apply 都 new。</summary>
    private readonly Dictionary<Color, IBrush> _tintBrushes = new();

    private IBrush GetTintBrush(Color color)
    {
        if (_tintBrushes.TryGetValue(color, out var brush)) return brush;
        brush = new SolidColorBrush(color);
        _tintBrushes[color] = brush;
        return brush;
    }

    /// <summary>材质开启期间监听布局，给新出现的文字块补 tint（合并到一次后台优先级回调）。</summary>
    private bool _tintHooked;
    private bool _tintRefreshQueued;

    private void HookTintUpdates()
    {
        if (_tintHooked) return;
        _tintHooked = true;
        LayoutUpdated += OnLayoutUpdatedForTint;
    }

    private void UnhookTintUpdates()
    {
        if (!_tintHooked) return;
        _tintHooked = false;
        LayoutUpdated -= OnLayoutUpdatedForTint;
    }

    private void OnLayoutUpdatedForTint(object? sender, EventArgs e)
    {
        if (_layout is not { } layout || layout.TextMaterial <= 0) return;
        if (_tintRefreshQueued) return;

        _tintRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _tintRefreshQueued = false;
            if (_layout is { } latest && latest.TextMaterial > 0) ApplyTextTint(latest);
        }, DispatcherPriority.Background);
    }

    private void RestoreTextTint()
    {
        UnhookTintUpdates();

        foreach (var (text, brush) in _textTintOriginal)
        {
            if (brush is null) continue;
            try { text.SetCurrentValue(TextBlock.ForegroundProperty, brush); } catch { /* 控件已销毁 */ }
        }
        _textTintOriginal.Clear();
        _textTintColors.Clear();
    }

    /// <summary>Screen（滤色）：结果永远不暗于两个输入，适合把文字提亮到主题色。</summary>
    private static Color Screen(Color baseColor, Color tint) => Color.FromArgb(
        baseColor.A,
        ScreenChannel(baseColor.R, tint.R),
        ScreenChannel(baseColor.G, tint.G),
        ScreenChannel(baseColor.B, tint.B));

    private static byte ScreenChannel(byte b, byte t)
        => (byte)Math.Min(255, 255 - (255 - b) * (255 - t) / 255);

    /// <summary>Multiply（正片叠底）：结果永远不亮于两个输入，适合压暗文字。</summary>
    private static Color Multiply(Color baseColor, Color tint) => Color.FromArgb(
        baseColor.A,
        (byte)(baseColor.R * tint.R / 255),
        (byte)(baseColor.G * tint.G / 255),
        (byte)(baseColor.B * tint.B / 255));

    /// <summary>tint 默认值 = 主题色（与进度条同一套解析）；拿不到时给白色（Screen 后与原色相同）。</summary>
    private static string DefaultMaterialTint()
    {
        var settings = Plugin.Settings;
        return settings is null ? "#FFFFFFFF" : ClockThemeApplier.ResolveProgressColor(settings);
    }

    // ===== 逐组件前景色 =====

    /// <summary>
    /// 逐组件前景色（<see cref="ComponentLayout.AccentColor"/>）：文字与图标都用 SetCurrentValue
    /// 覆盖成自定义颜色，并留原始值快照，改回「跟随主题色」时还原（不断绑定）。
    ///
    /// 文字材质（1.4.3.0 起是混合模式滤色）由 ApplyTextTint 单独套，
    /// 这里只负责把可能残留的逐组件颜色覆盖还原掉。
    /// </summary>
    private void ApplyForeground(ComponentLayout layout)
    {
        // 1.4.3.0：组件颜色强制统一主题色，逐组件自定义色不再生效。
        // 这里只保留「把可能残留在文字/图标上的覆盖还原掉」这件事：
        // 老配置里的 AccentColor 即使有值也当空处理，升级上来不会继续按旧色画。
        ApplyTextAccents(null);
        ApplyIconAccents(null);
        UnhookForegroundUpdates();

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
