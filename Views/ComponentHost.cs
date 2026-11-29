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
///   半透明 / 磨砂 / 真•高光折射，纹理由 <see cref="BackdropLayer"/> 烘，字形即玻璃，见 ApplyGlass）。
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

    /// <summary>负责烘「字形玻璃」纹理的背景层（ClockSurface 里的那一层，按类型在所在 ClockSurface 里找）。</summary>
    private BackdropLayer? _backdrop;

    /// <summary>「背景层还没挂上」时挂的补挂回调（只在材质开启时挂）。</summary>
    private bool _glassRetryHooked;

    /// <summary>字形玻璃的节流定时器：布局 / 缩放 / 位移 / 档位变化合并成一次重烘，不每帧烘。</summary>
    private DispatcherTimer? _glyphTimer;

    /// <summary>是否在听 LayoutUpdated 补「后来才生成的文字块」的字形玻璃（只在材质开启时挂）。</summary>
    private bool _glyphHooked;

    /// <summary>当前请求的文字材质档位（0 = 关闭）。</summary>
    private int _textMaterialMode;

    /// <summary>
    /// 纯矢量材质画刷（按档位缓存，下标 1/2/3）。**完全不经过位图烘培**：
    /// 背景层没解析到、字形矩形算不出来、位图烘失败，都照样能把这套渐变套到 Foreground 上，
    /// 这是「真机上完全看不到材质」的兜底。每块文字共用同一张画刷，不重复 new。
    /// </summary>
    private readonly IBrush?[] _vectorGlyphBrushes = new IBrush?[4];

    /// <summary>位图玻璃退回矢量材质时是否已经记过诊断（只记第一次）。</summary>
    private bool _glyphFallbackLogged;

    /// <summary>磨砂颗粒瓦片（64×64 随机灰度），全进程只生成一次（矢量兜底画刷用）。</summary>
    private static ImageBrush? _noiseBrush;
    private static readonly object NoiseLock = new();

    /// <summary>烘焙好的材质位图缓存：键 =（档位, 设备像素宽, 设备像素高）。矩形不变就不重烘。</summary>
    private readonly Dictionary<(int Mode, int W, int H), GlyphMaterialEntry> _glyphMaterials = new();
    private long _glyphMaterialBytes;
    private long _glyphMaterialClock;

    /// <summary>材质位图缓存上限：数量 / 字节都别放开。</summary>
    private const int GlyphMaterialCacheLimit = 48;
    private const long GlyphMaterialByteLimit = 16L * 1024 * 1024;

    /// <summary>单张材质位图像素上限（与字形玻璃纹理一致，沿用 512²）。</summary>
    private const int GlyphMaterialPixelLimit = 512 * 512;

    /// <summary>一趟刷新最多烘几张新纹理：数据模板批量换血时不至于一下卡住 UI。</summary>
    private const int MaxGlyphBakesPerPass = 8;

    /// <summary>一趟刷新最多烘几张新材质 / 合成图：换背景时避免所有文字同步重烘造成卡顿。</summary>
    private const int MaxMaterialBakesPerPass = 6;

    /// <summary>背景层暂时没就绪时的最大重试趟数（100ms 一趟 ≈ 4 秒），超过就放弃等事件。</summary>
    private const int MaxGlyphRetryPasses = 40;

    /// <summary>当前连续重试次数（只在「背景层暂时没就绪」时累加）。</summary>
    private int _glyphRetryPasses;

    /// <summary>合成图缓存：键 =（材质图缓存项, 真玻璃纹理）。同材质同纹理只合成一次。</summary>
    private readonly Dictionary<(GlyphMaterialEntry Material, Bitmap Glass), GlyphComposedEntry> _glyphComposed = new();
    private long _glyphComposedBytes;
    private long _glyphComposedClock;
    private const int GlyphComposedCacheLimit = 32;
    private const long GlyphComposedByteLimit = 16L * 1024 * 1024;

    /// <summary>文字块 → 它当前的「原始 Foreground + 玻璃纹理」账本。</summary>
    private readonly Dictionary<TextBlock, GlyphState> _glyphStates = new();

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

    /// <summary>当前请求的文字材质档位（0 = 关闭；调试/截图时可据此判断走了哪条路径）。</summary>
    public int TextMaterialMode => _textMaterialMode;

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
        StopGlyphGlass();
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

        // 缩放/拉伸/位移只改 RenderTransform，不触发布局；字形玻璃的矩形得按新变换重算，
        // 所以这里排一次合并刷新（没开材质时它什么也不做，零开销）。
        ScheduleGlyphGlassRefresh();

        // 贴纸只是图片：不套字体、不套文字材质、不改前景色。
        // 这几项在贴纸布局里本来就不该有（老配置的残留由 PluginSettings.MigrateStickerFontDefaults 清掉），
        // 这里再兜一道，保证永远不会往贴纸布局里回写字体相关状态。
        if (IsSticker)
        {
            UnhookForegroundUpdates();
            RestoreTextFonts();
            StopGlyphGlass();
            RestoreTextAccents();
            RestoreIconAccents();
            return;
        }

        ApplyTextFonts(layout);

        // 文字材质（玻璃字形）先接管 Foreground，再套逐组件颜色：
        // 材质生效时文字前景归材质管（ApplyTextAccents 会跳过被玻璃盖住的文字），
        // 材质关掉时 ApplyGlass 先还原原始画刷、ApplyForeground 再按当时的自定义颜色上色。
        ApplyGlass(layout);
        ApplyForeground(layout);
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
            // 材质正在作用：这块文字的前景由字形玻璃接管。此时不要用自定义颜色盖掉玻璃，
            // 也不要更新 AccentState —— 等材质关掉后 ApplyGlass 会先还原原始画刷，
            // ApplyForeground 紧接着按当时的自定义颜色重新上色。
            if (_textMaterialMode > 0 && _glyphStates.TryGetValue(text, out var glyph)
                && ReferenceEquals(text.GetValue(TextBlock.ForegroundProperty), glyph.Applied))
                continue;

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

    // ===== 文字材质：把玻璃作用在字形上 =====
    //
    // 不是给文字垫一块玻璃板：这里取「这块文字在大屏层里的矩形」，向 BackdropLayer 要一张
    // 与矩形等大的玻璃纹理（背景在那里被磨砂 / 折射之后的样子），再用
    //     text.SetCurrentValue(TextBlock.ForegroundProperty, new ImageBrush(texture) { Stretch = Stretch.Fill })
    // 把它当**字形填充**。于是只有笔画里透出玻璃，文字后面没有任何面板 / 边框 / 垫片。
    // 原文字颜色**不参与材质**：它只在关掉材质时被还原（见 GlyphState.Original），
    // 笔画里的颜色 100% 由 BackdropLayer 烘出来的材料决定 —— 用户要的就是「忽略填充的颜色」。

    /// <summary>
    /// 材质档位取 <see cref="ComponentLayout.TextMaterial"/>（0 关闭 / 1 半透明 / 2 磨砂 /
    /// 3 真•高光折射）。档位 0、贴纸、组件离树时把 Foreground 还原成原画刷（不断绑定）。
    ///
    /// 真正干活的是 <see cref="RefreshGlyphGlass"/>：它按布局 / 缩放 / 位移变化节流重算，
    /// 对每块可见 TextBlock 单独取纹理、单独套 Foreground。
    /// </summary>
    private void ApplyGlass(ComponentLayout layout)
    {
        if (IsSticker || layout.TextMaterial <= 0)
        {
            StopGlyphGlass();
            return;
        }

        _textMaterialMode = layout.TextMaterial;

        if (_backdrop is null)
        {
            _backdrop = FindBackdropLayer();
            if (_backdrop is not null)
            {
                _backdrop.GlyphGlassInvalidated += OnGlyphGlassInvalidated;
                _backdrop.BackdropChanged += OnBackdropChanged;
            }
        }
        // 背景层可能比内容晚挂上，甚至真机上根本解析不到：**先照样把矢量材质套上去**
        // （见 RefreshGlyphGlass 的兜底），位图玻璃等找到这一层再作为增强叠上去。
        // 以前这里在 _backdrop 为 null 时直接 return —— 那条路径上整个材质都不会出现。
        if (_backdrop is null)
        {
            // 补挂回调也最多重试 MaxGlyphRetryPasses 次：否则背景层一直不存在时，
            // 每次布局都会把整棵文字树重扫一遍（比 10Hz 还密）。
            if (_glyphRetryPasses < MaxGlyphRetryPasses) HookGlassRetry();
            else UnhookGlassRetry();
        }
        else UnhookGlassRetry();

        HookGlyphGlass();
        ScheduleGlyphGlassRefresh();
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

    /// <summary>材质关闭 / 贴纸 / 组件离树：还原所有 Foreground，放掉纹理，停掉定时器。</summary>
    private void StopGlyphGlass()
    {
        _textMaterialMode = 0;
        UnhookGlyphGlass();
        UnhookGlassRetry();
        RestoreAllGlyphGlass();
        ClearGlyphMaterialCache();

        if (_backdrop is not null)
        {
            _backdrop.GlyphGlassInvalidated -= OnGlyphGlassInvalidated;
            _backdrop.BackdropChanged -= OnBackdropChanged;
            _backdrop = null;
        }
    }

    private void HookGlyphGlass()
    {
        if (_glyphHooked) return;
        _glyphHooked = true;
        LayoutUpdated += OnLayoutUpdatedForGlyphGlass;

        _glyphTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _glyphTimer.Tick -= OnGlyphGlassTimerTick;
        _glyphTimer.Tick += OnGlyphGlassTimerTick;
    }

    private void UnhookGlyphGlass()
    {
        if (!_glyphHooked) return;
        _glyphHooked = false;
        LayoutUpdated -= OnLayoutUpdatedForGlyphGlass;
        _glyphTimer?.Stop();
    }

    private void OnLayoutUpdatedForGlyphGlass(object? sender, EventArgs e) => ScheduleGlyphGlassRefresh();

    private void OnBackdropChanged(object? sender, EventArgs e) => ScheduleGlyphGlassRefresh();

    /// <summary>
    /// 合并重烘：布局 / 缩放 / 位移 / 档位变化一秒可能来几十次，攒到定时器上合并成一次，
    /// 每次最多 10 趟（100ms），绝不每帧烘。已在跑的定时器不重置 —— 那样连续动画期间会一直不触发。
    /// </summary>
    private void ScheduleGlyphGlassRefresh()
    {
        if (!_glyphHooked || _textMaterialMode <= 0 || IsSticker) return;
        if (_glyphTimer is null || _glyphTimer.IsEnabled) return;
        _glyphTimer.Start();
    }

    private void OnGlyphGlassTimerTick(object? sender, EventArgs e)
    {
        _glyphTimer?.Stop();
        RefreshGlyphGlass();
    }

    /// <summary>
    /// 一趟刷新（**矢量兜底优先**）：
    /// 1) 把已经不在树上的文字块还原、放掉；
    /// 2) 每块真可见文字先套**纯矢量材质**（不依赖背景层 / 位图）；
    /// 3) 背景层在、矩形算得出、纹理烘成功时，再换成「矢量底 + 位图玻璃增强」的合成画刷；
    /// 4) 有没烘出来的（背景快照没就绪等）就再排一趟 —— 期间矢量材质一直可见。
    /// </summary>
    private void RefreshGlyphGlass()
    {
        if (!_glyphHooked || _textMaterialMode <= 0 || IsSticker)
        {
            StopGlyphGlass();
            return;
        }
        if (_presenter is null) return;

        if (_backdrop is null)
        {
            _backdrop = FindBackdropLayer();
            if (_backdrop is not null)
            {
                _backdrop.GlyphGlassInvalidated += OnGlyphGlassInvalidated;
                _backdrop.BackdropChanged += OnBackdropChanged;
            }
        }

        // 找不到背景层也继续：矢量材质不依赖它（真机上「完全看不到」的兜底就在这里）。
        if (_backdrop is null)
        {
            // 补挂回调也最多重试 MaxGlyphRetryPasses 次：否则背景层一直不存在时，
            // 每次布局都会把整棵文字树重扫一遍（比 10Hz 还密）。
            if (_glyphRetryPasses < MaxGlyphRetryPasses) HookGlassRetry();
            else UnhookGlassRetry();
        }
        else UnhookGlassRetry();

        var mode = (GlassMode)_textMaterialMode;
        var vectorBrush = GetVectorGlyphBrush(mode);
        var layerSize = _backdrop?.Bounds.Size ?? default;
        var texts = _presenter.GetVisualDescendants().OfType<TextBlock>().ToList();
        var alive = new HashSet<TextBlock>(texts);

        foreach (var stale in _glyphStates.Keys.Where(t => !alive.Contains(t)).ToList())
            ResetGlyphGlass(stale);

        // 真玻璃纹理只是「增强」：背景层不存在 / 没就绪 / 没真实背景都只影响增强 ——
        // 材质位图（渐变 + 颗粒 + 斜高光 + 底阴影）不依赖它，永远照烘。
        //
        // 重试策略（防 10Hz 死循环）：
        //   * 多行 / 多 run 这类**永久性**失败：给块打 SkipGlass 标记，不再尝试纹理、不进 pending；
        //   * 只有「背景层暂时没就绪」才允许排下一趟，且最多 MaxGlyphRetryPasses 次；
        //   * 预算用尽 / 纹理烘失败只留在本趟（预算用尽才排下一趟）。
        var realBackground = _backdrop?.HasRealBackground ?? false;
        var layerUsable = _backdrop?.CanBakeGlyphGlass ?? false;
        var canRetry = _glyphRetryPasses < MaxGlyphRetryPasses;
        var pending = false;
        var retryPending = false;
        var budgetPending = false;
        var bakes = 0;
        var materialBakes = 0;

        foreach (var block in texts)
        {
            // 隐藏的（父级 / 组件）先还原
            if (!block.IsEffectivelyVisible)
            {
                ResetGlyphGlass(block);
                continue;
            }

            var signature = GlyphBlockSignature(block);
            var alreadySkipped = _glyphStates.TryGetValue(block, out var blockState)
                                 && blockState.SkipGlass && blockState.SkipSignature == signature;

            // 1) 先试着要真玻璃纹理（只是增强，失败不影响下面自己烘材质图）。
            var rect = default(Rect);
            var hasRect = false;
            var permanentSkip = false;
            Bitmap? texture = null;

            if (alreadySkipped)
            {
                // 永久性没玻璃（多行 / 多 run）：不再尝试，也不排重试。
            }
            else if (!layerUsable)
            {
                LogGlyphGlassFallback(_backdrop is null ? "no-backdrop" : "layer-not-ready");
                retryPending = true;
            }
            else if (!realBackground)
            {
                // 纯色 / 网页背景：玻璃采样是一片平色，烘了也白烘，直接材质位图。
                LogGlyphGlassFallback("no-real-background");
            }
            else if (!TryGetTextRect(block, layerSize, out rect))
            {
                LogGlyphGlassFallback("no-text-rect");
                permanentSkip = !TryGetGlyphRunLocalRect(block, out _);
                if (!permanentSkip) retryPending = true;   // 布局 / 变换还没就绪，可恢复
            }
            else
            {
                hasRect = true;
                if (bakes < MaxGlyphBakesPerPass || HasGlyphTexture(block))
                {
                    if (_backdrop!.TryBakeGlyphGlass(rect, mode, out var baked) && baked is not null)
                    {
                        texture = baked;
                    }
                    else
                    {
                        // 烘失败：材质兜底，不再每 100ms 重试。
                        LogGlyphGlassFallback("bake-failed");
                    }
                }
                else
                {
                    LogGlyphGlassFallback("bake-budget");
                    budgetPending = true;
                }
            }

            if (permanentSkip) MarkGlyphGlassSkipped(block, signature);

            // 2) 烘「整套材质位图」：颗粒逐像素混进去，不依赖背景层 / TileBrush。
            if (!TryGetGlyphMaterialSize(block, rect, hasRect, texture, out var materialSize))
            {
                LogGlyphGlassFallback("bake-material-failed");
                ApplyGlyphVector(block, vectorBrush);
                continue;
            }

            switch (ApplyGlyphMaterial(block, mode, materialSize, texture, ref materialBakes, MaxMaterialBakesPerPass))
            {
                case GlyphApplyResult.Applied:
                    if (texture is not null) bakes++;
                    break;
                case GlyphApplyResult.Unchanged:
                    break;
                case GlyphApplyResult.Deferred:
                    // 本趟材质/合成额度用尽：先上矢量，下一趟继续（不刷日志，不是失败）。
                    budgetPending = true;
                    if (!HasGlyphMaterial(block)) ApplyGlyphVector(block, vectorBrush);
                    break;
                default:
                    LogGlyphGlassFallback("bake-material-failed");
                    if (!HasGlyphMaterial(block)) ApplyGlyphVector(block, vectorBrush);
                    break;
            }
        }

        if (retryPending && canRetry) _glyphRetryPasses++;
        else if (!retryPending) _glyphRetryPasses = 0;

        if (budgetPending || (retryPending && canRetry)) pending = true;
        if (pending) ScheduleGlyphGlassRefresh();
    }

    /// <summary>
    /// 这块文字在大屏层坐标系里的矩形。**必须按 GlyphRun 的矩形算，不能按 TextBlock.Bounds**：
    /// Avalonia 是把 Foreground 画刷按 GlyphRun.Bounds 铺到每个 run 上的（见 Skia
    /// DrawingContextImpl.DrawGlyphRun → CreatePaint(..., glyphRun.Bounds)）。TextBlock 比文字宽、
    /// 有 padding / 居中对齐时，两者并不重合；按块矩形烘出来的纹理就会被 Stretch.Fill 拉偏。
    ///
    /// 多行 / 多 run 的文字每一行都会各自拿到整张纹理（Avalonia 只认一个 Foreground），
    /// 纹理会被逐行压扁——这类块直接跳过（保持原色、清晰可读），见回报里的已知限制。
    ///
    /// 矩形最后两个角都换算到层坐标（组件外壳的 RenderTransform 有缩放 / 位移，
    /// 只换左上角会把缩放漏掉），再裁到层内（层外没有背景可采）。
    /// </summary>
    private bool TryGetTextRect(TextBlock block, Size layerSize, out Rect rect)
    {
        rect = default;
        if (_backdrop is null || layerSize.Width < 2 || layerSize.Height < 2) return false;

        if (!TryGetGlyphRunLocalRect(block, out var local)) return false;

        try
        {
            var p0 = block.TranslatePoint(local.TopLeft, _backdrop);
            var p1 = block.TranslatePoint(local.BottomRight, _backdrop);
            if (p0 is not { } a || p1 is not { } c) return false;

            rect = new Rect(a, c).Intersect(new Rect(layerSize));
            return rect.Width > 0.5 && rect.Height > 0.5;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 单行单 run 文字里「真正被画出来」的那个 GlyphRun 在 TextBlock 自身坐标系里的矩形：
    /// GlyphRun.Bounds（宽 = 含尾随空白的步进、高 = 行高）+ padding / 行对齐 / 基线对齐偏移。
    /// 多行 / 多 run / 拿不到字形信息时返回 false（这块文字不套材质）。
    /// </summary>
    private static bool TryGetGlyphRunLocalRect(TextBlock block, out Rect rect)
    {
        rect = default;

        try
        {
            var layout = block.TextLayout;
            if (layout.TextLines.Count != 1) return false;

            var line = layout.TextLines[0];
            if (line.TextRuns.Count != 1) return false;
            if (line.TextRuns[0] is not ShapedTextRun shaped) return false;

            var glyph = shaped.GlyphRun;
            if (glyph.GlyphInfos.Count == 0) return false;

            var bounds = glyph.Bounds;
            if (bounds.Width <= 0.5 || bounds.Height <= 0.5) return false;

            var padding = block.Padding;
            var offsetY = line.Baseline - shaped.Baseline;
            var x = padding.Left + line.Start + bounds.X;
            var y = padding.Top + offsetY + bounds.Y;

            // TextBlock 在「块比文字高」时会按 VerticalAlignment 把文字往下挪（见 TextBlock.RenderCore）
            if (block.Bounds.Height < layout.Height)
            {
                y += block.VerticalAlignment switch
                {
                    Avalonia.Layout.VerticalAlignment.Center => (block.Bounds.Height - layout.Height) / 2,
                    Avalonia.Layout.VerticalAlignment.Bottom => block.Bounds.Height - layout.Height,
                    _ => 0,
                };
            }

            rect = new Rect(x, y, bounds.Width, bounds.Height);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool HasGlyphTexture(TextBlock block)
        => _glyphStates.TryGetValue(block, out var state) && state.Texture is not null;

    private bool HasGlyphMaterial(TextBlock block)
        => _glyphStates.TryGetValue(block, out var state) && state.FinalBitmap is not null;

    // ===== 烘焙材质位图（整套材质逐像素烘进一张图，最终只输出一张 ImageBrush）=====

    /// <summary>材质位图的缓存账：Owners = 有几个 Foreground 正在用这张图。</summary>
    private sealed class GlyphMaterialEntry
    {
        public required Bitmap Bitmap { get; init; }
        public long Bytes { get; init; }
        public int Owners;
        public long LastUsed;
    }

    /// <summary>取（或烘）一张材质位图。缓存键 =（档位, 设备像素宽, 设备像素高）；矩形不变不重烘。</summary>
    private GlyphMaterialEntry AcquireGlyphMaterial(GlassMode mode, PixelSize size, out bool isNew)
    {
        var key = ((int)mode, size.Width, size.Height);
        if (_glyphMaterials.TryGetValue(key, out var entry))
        {
            entry.Owners++;
            entry.LastUsed = ++_glyphMaterialClock;
            isNew = false;
            return entry;
        }

        var bitmap = BakeGlyphMaterial(mode, size);
        isNew = true;
        entry = new GlyphMaterialEntry
        {
            Bitmap = bitmap,
            Bytes = (long)size.Width * size.Height * 4,
            Owners = 1,
            LastUsed = ++_glyphMaterialClock,
        };
        _glyphMaterials[key] = entry;
        _glyphMaterialBytes += entry.Bytes;
        TrimGlyphMaterialCache();
        return entry;
    }

    private void ReleaseGlyphMaterial(GlyphMaterialEntry? entry)
    {
        if (entry is null) return;
        if (entry.Owners > 0) entry.Owners--;
        entry.LastUsed = ++_glyphMaterialClock;
    }

    private void TrimGlyphMaterialCache()
    {
        if (_glyphMaterials.Count <= GlyphMaterialCacheLimit && _glyphMaterialBytes <= GlyphMaterialByteLimit) return;

        var evictable = new List<((int, int, int) Key, long LastUsed)>();
        foreach (var pair in _glyphMaterials)
            if (pair.Value.Owners <= 0) evictable.Add((pair.Key, pair.Value.LastUsed));
        evictable.Sort((a, b) => a.LastUsed.CompareTo(b.LastUsed));

        foreach (var item in evictable)
        {
            if (_glyphMaterials.Count <= GlyphMaterialCacheLimit && _glyphMaterialBytes <= GlyphMaterialByteLimit) break;
            if (!_glyphMaterials.Remove(item.Key, out var entry)) continue;
            _glyphMaterialBytes -= entry.Bytes;
            DisposeGlyphBitmapDeferred(entry.Bitmap);
        }
    }

    private void ClearGlyphMaterialCache()
    {
        foreach (var entry in _glyphMaterials.Values) DisposeGlyphBitmapDeferred(entry.Bitmap);
        _glyphMaterials.Clear();
        _glyphMaterialBytes = 0;

        foreach (var entry in _glyphComposed.Values) DisposeGlyphBitmapDeferred(entry.Bitmap);
        _glyphComposed.Clear();
        _glyphComposedBytes = 0;
    }

    /// <summary>合成图的缓存账：Owners = 有几个 Foreground 正在用这张图。</summary>
    private sealed class GlyphComposedEntry
    {
        public required Bitmap Bitmap { get; init; }
        public long Bytes { get; init; }
        public int Owners;
        public long LastUsed;
    }

    /// <summary>取（或烘）「材质 + 真玻璃」的合成图。键 =（材质缓存项, 玻璃纹理），同组合只合成一次。</summary>
    private GlyphComposedEntry? AcquireComposed(GlassMode mode, GlyphMaterialEntry material, Bitmap glass, out bool isNew)
    {
        isNew = false;
        var key = (material, glass);
        if (_glyphComposed.TryGetValue(key, out var entry))
        {
            entry.Owners++;
            entry.LastUsed = ++_glyphComposedClock;
            return entry;
        }

        var bitmap = TryComposeGlyphMaterial(mode, material.Bitmap, glass);
        if (bitmap is null) return null;

        isNew = true;
        entry = new GlyphComposedEntry
        {
            Bitmap = bitmap,
            Bytes = (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4,
            Owners = 1,
            LastUsed = ++_glyphComposedClock,
        };
        _glyphComposed[key] = entry;
        _glyphComposedBytes += entry.Bytes;
        TrimGlyphComposedCache();
        return entry;
    }

    private void ReleaseGlyphComposed(GlyphComposedEntry? entry)
    {
        if (entry is null) return;
        if (entry.Owners > 0) entry.Owners--;
        entry.LastUsed = ++_glyphComposedClock;
    }

    private void TrimGlyphComposedCache()
    {
        if (_glyphComposed.Count <= GlyphComposedCacheLimit && _glyphComposedBytes <= GlyphComposedByteLimit) return;

        var evictable = new List<((GlyphMaterialEntry, Bitmap) Key, long LastUsed)>();
        foreach (var pair in _glyphComposed)
            if (pair.Value.Owners <= 0) evictable.Add((pair.Key, pair.Value.LastUsed));
        evictable.Sort((a, b) => a.LastUsed.CompareTo(b.LastUsed));

        foreach (var item in evictable)
        {
            if (_glyphComposed.Count <= GlyphComposedCacheLimit && _glyphComposedBytes <= GlyphComposedByteLimit) break;
            if (!_glyphComposed.Remove(item.Key, out var entry)) continue;
            _glyphComposedBytes -= entry.Bytes;
            DisposeGlyphBitmapDeferred(entry.Bitmap);
        }
    }

    /// <summary>给一块文字打「永久性没玻璃」标记（多行 / 多 run），避免每趟重扫、制造 10Hz 死循环。</summary>
    private void MarkGlyphGlassSkipped(TextBlock block, int signature)
    {
        if (!_glyphStates.TryGetValue(block, out var state))
        {
            state = new GlyphState();
            _glyphStates[block] = state;
        }
        state.SkipGlass = true;
        state.SkipSignature = signature;
    }

    /// <summary>文字块「形状签名」：文本长度 + 行数 + 首行 run 数。变了才重新判定能不能套玻璃。</summary>
    private static int GlyphBlockSignature(TextBlock block)
    {
        var lineCount = 0;
        var runCount = 0;
        try
        {
            var layout = block.TextLayout;
            if (layout is not null)
            {
                lineCount = layout.TextLines.Count;
                if (lineCount > 0) runCount = layout.TextLines[0].TextRuns.Count;
            }
        }
        catch { /* 布局还没就绪 */ }

        return HashCode.Combine(block.Text?.Length ?? 0, lineCount, runCount);
    }

    /// <summary>延后释放位图：上一帧的绘制指令可能还挂在渲染线程上读它。</summary>
    private static void DisposeGlyphBitmapDeferred(Bitmap bitmap)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try { bitmap.Dispose(); } catch { /* 已被释放 */ }
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// 烘一张「整套材质」位图：竖向主渐变 + 顶部亮边 + 底部内阴影 + 45° 斜高光 + **逐像素颗粒**。
    /// 颗粒是直接写进像素的随机亮度扰动（磨砂 ±0.10 / 折射 ±0.075 / 半透明 ±0.05），
    /// 不依赖 TileBrush 平铺。位图不透明（A=255），交给 ImageBrush 以 Stretch.Fill 铺满字形。
    /// </summary>
    private static Bitmap BakeGlyphMaterial(GlassMode mode, PixelSize size)
    {
        var w = Math.Max(2, size.Width);
        var h = Math.Max(2, size.Height);
        var pixels = new uint[w * h];

        var grain = mode switch
        {
            GlassMode.Frosted => 0.10,
            GlassMode.Liquid => 0.075,
            _ => 0.05,
        };
        var band = mode switch
        {
            GlassMode.Frosted => 0.55,
            GlassMode.Liquid => 0.63,
            _ => 0.31,
        };
        var shadow = mode switch
        {
            GlassMode.Frosted => 0.50,
            GlassMode.Liquid => 0.45,
            _ => 0.35,
        };
        var edge = mode switch
        {
            GlassMode.Frosted => 0.92,
            GlassMode.Liquid => 0.98,
            _ => 0.78,
        };
        var random = new Random(HashCode.Combine((int)mode, w, h, 20261122));

        for (var y = 0; y < h; y++)
        {
            var v = (y + 0.5) / h;
            var (br, bg, bb) = GlyphGradientAt(mode, v);

            // 顶部亮边：字形高度 0.8%~4.5% 的一条白边
            if (v < 0.045)
            {
                var t = (1.0 - v / 0.045) * edge;
                br += (1.0 - br) * t;
                bg += (1.0 - bg) * t;
                bb += (1.0 - bb) * t;
            }

            // 底部内阴影：底部 28% 渐变压深
            if (v > 0.72)
            {
                var k = 1.0 - SmoothStepValue(0.72, 1.0, v) * shadow;
                br *= k;
                bg *= k;
                bb *= k;
            }

            for (var x = 0; x < w; x++)
            {
                // 45° 斜向镜面高光带（沿对角线投影）
                var diagonal = ((x + 0.5) / w + v) * 0.5;
                var hi = GlyphDiagonalBand(diagonal);
                var r = br + (1.0 - br) * hi * band;
                var g = bg + (1.0 - bg) * hi * band;
                var bl = bb + (1.0 - bb) * hi * band;

                // 颗粒：逐像素灰度扰动，正负对称
                var noise = (random.NextDouble() * 2.0 - 1.0) * grain;
                r += noise;
                g += noise;
                bl += noise;

                pixels[y * w + x] = PackGlyphMaterialPixel(r, g, bl);
            }
        }

        return CreateOpaqueGlyphBitmap(w, h, pixels);
    }

    /// <summary>
    /// 把真玻璃纹理合成进同一张材质位图（材质做底 + 玻璃按自身 alpha 做主体），
    /// 合成后再补一次颗粒。尺寸以玻璃纹理为准（调用方先按这个尺寸取材质图）。
    /// </summary>
    private static Bitmap? TryComposeGlyphMaterial(GlassMode mode, Bitmap material, Bitmap glass)
    {
        if (glass is not WriteableBitmap glassWritable) return null;
        if (material is not WriteableBitmap materialWritable) return null;

        var w = glassWritable.PixelSize.Width;
        var h = glassWritable.PixelSize.Height;
        if (w < 1 || h < 1) return null;
        if (materialWritable.PixelSize.Width != w || materialWritable.PixelSize.Height != h) return null;

        var glassPixels = ReadGlyphPixels(glassWritable);
        var materialPixels = ReadGlyphPixels(materialWritable);
        var composed = new uint[w * h];

        var grain = mode switch
        {
            GlassMode.Frosted => 0.10,
            GlassMode.Liquid => 0.075,
            _ => 0.05,
        };
        var random = new Random(HashCode.Combine((int)mode, w, h, 20261122));

        for (var i = 0; i < composed.Length; i++)
        {
            var gm = glassPixels[i];
            var ga = (gm >> 24) / 255.0;
            double gr = 0, gg = 0, gb = 0;
            if (ga > 0.0001)
            {
                gr = ((gm >> 16) & 0xFF) / 255.0 / ga;
                gg = ((gm >> 8) & 0xFF) / 255.0 / ga;
                gb = (gm & 0xFF) / 255.0 / ga;
            }

            var mp = materialPixels[i];
            var mr = ((mp >> 16) & 0xFF) / 255.0;
            var mg = ((mp >> 8) & 0xFF) / 255.0;
            var mb = (mp & 0xFF) / 255.0;

            var r = gr * ga + mr * (1.0 - ga);
            var g = gg * ga + mg * (1.0 - ga);
            var bl = gb * ga + mb * (1.0 - ga);

            var noise = (random.NextDouble() * 2.0 - 1.0) * grain;
            r += noise;
            g += noise;
            bl += noise;

            composed[i] = PackGlyphMaterialPixel(r, g, bl);
        }

        return CreateOpaqueGlyphBitmap(w, h, composed);
    }

    /// <summary>竖向主渐变（与矢量画刷同一套色带），返回渐变空间 (r,g,b)。</summary>
    private static (double R, double G, double B) GlyphGradientAt(GlassMode mode, double v)
    {
        if (mode == GlassMode.Liquid)
        {
            if (v < 0.08) return (1, 1, 1);
            if (v < 0.40) return MixGlyphColor((1, 1, 1), (0.918, 0.945, 0.988), (v - 0.08) / 0.32);
            if (v < 0.42) return MixGlyphColor((0.918, 0.945, 0.988), (0.788, 0.839, 0.910), (v - 0.40) / 0.02);
            if (v < 0.72) return MixGlyphColor((0.788, 0.839, 0.910), (0.580, 0.639, 0.729), (v - 0.42) / 0.30);
            return MixGlyphColor((0.580, 0.639, 0.729), (0.420, 0.471, 0.565), (v - 0.72) / 0.28);
        }

        if (mode == GlassMode.Frosted)
        {
            if (v < 0.06) return (1, 1, 1);
            if (v < 0.14) return MixGlyphColor((1, 1, 1), (0.863, 0.902, 0.961), (v - 0.06) / 0.08);
            if (v < 0.42) return MixGlyphColor((0.863, 0.902, 0.961), (0.788, 0.839, 0.910), (v - 0.14) / 0.28);
            if (v < 0.72) return MixGlyphColor((0.788, 0.839, 0.910), (0.659, 0.714, 0.800), (v - 0.42) / 0.30);
            return MixGlyphColor((0.659, 0.714, 0.800), (0.435, 0.486, 0.573), (v - 0.72) / 0.28);
        }

        // 半透明：更薄的浅色带
        if (v < 0.10) return (1, 1, 1);
        if (v < 0.42) return MixGlyphColor((1, 1, 1), (0.918, 0.945, 0.988), (v - 0.10) / 0.32);
        if (v < 0.72) return MixGlyphColor((0.918, 0.945, 0.988), (0.788, 0.839, 0.910), (v - 0.42) / 0.30);
        return MixGlyphColor((0.788, 0.839, 0.910), (0.620, 0.660, 0.720), (v - 0.72) / 0.28);
    }

    private static (double R, double G, double B) MixGlyphColor(
        (double R, double G, double B) a, (double R, double G, double B) b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return (a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
    }

    /// <summary>45° 高光带：对角线投影 d 落在 0.38~0.56 最亮，两端淡出。</summary>
    private static double GlyphDiagonalBand(double d)
    {
        if (d <= 0.30 || d >= 0.68) return 0;
        if (d < 0.38) return SmoothStepValue(0.30, 0.38, d);
        if (d <= 0.56) return 1;
        return 1.0 - SmoothStepValue(0.56, 0.68, d);
    }

    private static double SmoothStepValue(double edge0, double edge1, double x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static uint PackGlyphMaterialPixel(double r, double g, double b)
    {
        var rb = (uint)Math.Clamp(Math.Round(r * 255), 0, 255);
        var gb = (uint)Math.Clamp(Math.Round(g * 255), 0, 255);
        var bb = (uint)Math.Clamp(Math.Round(b * 255), 0, 255);
        return bb | (gb << 8) | (rb << 16) | (255u << 24);   // 小端：B G R A，恒定不透明
    }

    private static Bitmap CreateOpaqueGlyphBitmap(int w, int h, uint[] pixels)
    {
        var bitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Premul);
        var row = new int[w];
        using (var frame = bitmap.Lock())
        {
            var rowBytes = frame.RowBytes;
            for (var y = 0; y < h; y++)
            {
                var offset = y * w;
                for (var x = 0; x < w; x++) row[x] = unchecked((int)pixels[offset + x]);
                Marshal.Copy(row, 0, IntPtr.Add(frame.Address, y * rowBytes), w);
            }
        }
        return bitmap;
    }

    private static uint[] ReadGlyphPixels(WriteableBitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var pixels = new uint[size.Width * size.Height];
        var row = new int[size.Width];
        using (var frame = bitmap.Lock())
        {
            var rowBytes = frame.RowBytes;
            for (var y = 0; y < size.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(frame.Address, y * rowBytes), row, 0, size.Width);
                var offset = y * size.Width;
                for (var x = 0; x < size.Width; x++) pixels[offset + x] = unchecked((uint)row[x]);
            }
        }
        return pixels;
    }

    /// <summary>
    /// 定材质位图尺寸：优先用真玻璃纹理的实际像素尺寸；否则按矩形 / GlyphRun / TextBlock 的
    /// 逻辑尺寸乘屏幕倍率，超过 512² 就等比缩下来（与字形玻璃纹理同一个上限）。
    /// </summary>
    private bool TryGetGlyphMaterialSize(TextBlock block, Rect rect, bool hasRect, Bitmap? texture,
                                         out PixelSize size)
    {
        size = default;
        if (texture is not null)
        {
            size = texture.PixelSize;
            return size.Width >= 1 && size.Height >= 1;
        }

        // 尺寸优先级：texture → GlyphRun → 矩形 → TextBlock.Bounds。
        // 必须让 GlyphRun 优先：Foreground 的 ImageBrush 是按 GlyphRun.Bounds 铺的，
        // 用 TextBlock.Bounds 会把纹理横向拉横。
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        double w, h;
        if (TryGetGlyphRunLocalRect(block, out var local))
        {
            w = local.Width * scale;
            h = local.Height * scale;
        }
        else if (hasRect)
        {
            w = rect.Width * scale;
            h = rect.Height * scale;
        }
        else if (block.Bounds.Width > 0.5 && block.Bounds.Height > 0.5)
        {
            w = block.Bounds.Width * scale;
            h = block.Bounds.Height * scale;
        }
        else
        {
            return false;
        }

        var iw = Math.Max(2, (int)Math.Round(w));
        var ih = Math.Max(2, (int)Math.Round(h));
        var area = (long)iw * ih;
        if (area > GlyphMaterialPixelLimit)
        {
            var k = Math.Sqrt(GlyphMaterialPixelLimit / (double)area);
            iw = Math.Max(2, (int)Math.Round(iw * k));
            ih = Math.Max(2, (int)Math.Round(ih * k));
        }

        size = new PixelSize(iw, ih);
        return true;
    }

    /// <summary>把「渐变 + 底部内阴影 + 磨砂颗粒 + 斜高光 + 顶部亮边」逐层加进一个 DrawingGroup。</summary>
    private static void AddVectorMaterialLayers(DrawingGroup group, GlassMode mode)
    {
        var full = new Rect(0, 0, 1, 1);

        group.Children.Add(new GeometryDrawing
        {
            Brush = CreateBaseGradient(mode),
            Geometry = new RectangleGeometry(full),
        });
        group.Children.Add(new GeometryDrawing
        {
            Brush = CreateBottomShadow(mode),
            Geometry = new RectangleGeometry(full),
        });
        group.Children.Add(CreateNoiseLayer(mode, full));
        group.Children.Add(new GeometryDrawing
        {
            Brush = CreateDiagonalHighlight(mode),
            Geometry = new RectangleGeometry(full),
        });
        group.Children.Add(new GeometryDrawing
        {
            Brush = CreateTopEdgeHighlight(mode),
            Geometry = new RectangleGeometry(full),
        });
    }

    /// <summary>
    /// 只套矢量材质（不碰位图）。已经就是这张画刷时返回 false；换走旧位图纹理时
    /// **先换后放**（先挂上新画刷、再释放旧位图）。
    /// </summary>
    private bool ApplyGlyphVector(TextBlock block, IBrush brush)
    {
        if (_glyphStates.TryGetValue(block, out var state))
        {
            if (state.Texture is null && ReferenceEquals(state.Applied, brush))
            {
                // 已经是这张矢量画刷：只把被外部改掉的前景盖回去
                var current = block.GetValue(TextBlock.ForegroundProperty);
                if (!ReferenceEquals(current, brush))
                {
                    try { block.SetCurrentValue(TextBlock.ForegroundProperty, brush); }
                    catch { return false; }
                }
                return false;
            }
        }
        else
        {
            state = new GlyphState();
            _glyphStates[block] = state;
        }

        var before = block.GetValue(TextBlock.ForegroundProperty);
        if (state.Applied is null || !ReferenceEquals(before, state.Applied)) state.Original = before;

        try { block.SetCurrentValue(TextBlock.ForegroundProperty, brush); }
        catch { return false; }

        var oldTexture = state.Texture;
        var oldMaterial = state.Material;
        var oldComposed = state.ComposedEntry;
        state.Applied = brush;
        state.Texture = null;
        state.Material = null;
        state.ComposedEntry = null;
        state.FinalBitmap = null;
        if (oldTexture is not null) _backdrop?.ReleaseGlyphGlass(oldTexture);
        if (oldMaterial is not null) ReleaseGlyphMaterial(oldMaterial);
        if (oldComposed is not null) ReleaseGlyphComposed(oldComposed);
        return true;
    }

    /// <summary>位图玻璃退回矢量材质时记一条诊断（只记第一次），真机日志据此判断走的是哪条路。</summary>
    private void LogGlyphGlassFallback(string reason)
    {
        if (_glyphFallbackLogged) return;
        _glyphFallbackLogged = true;
        BackgroundDiagnostics.Write("glyph-glass-fallback",
            $"reason={reason} hasBackdrop={_backdrop is not null} mode={_textMaterialMode}");
    }

    /// <summary>按档位缓存矢量材质画刷：每档只建一次，不每块文字 new。</summary>
    private IBrush GetVectorGlyphBrush(GlassMode mode)
    {
        var index = mode switch
        {
            GlassMode.Translucent => 1,
            GlassMode.Frosted => 2,
            GlassMode.Liquid => 3,
            _ => 0,
        };
        return _vectorGlyphBrushes[index] ??= CreateVectorGlyphBrush(mode);
    }

    /// <summary>
    /// 纯矢量玻璃材质：竖向渐变色带 + 底部内阴影 + 磨砂颗粒 + 斜向镜面高光 + 顶部亮边。
    /// 磨砂颗粒是「有纹理」最直观的特征，纯渐变替代不了。整张画刷只建一次、按档位缓存。
    /// </summary>
    private static DrawingBrush CreateVectorGlyphBrush(GlassMode mode)
    {
        var group = new DrawingGroup();
        AddVectorMaterialLayers(group, mode);
        return new DrawingBrush { Drawing = group, Stretch = Stretch.Fill };
    }

    /// <summary>竖向主渐变（白 → 冷灰 → 深灰）：负责「玻璃是白的」这个基本观感。</summary>
    private static LinearGradientBrush CreateBaseGradient(GlassMode mode)
    {
        var stops = new GradientStops();

        if (mode == GlassMode.Liquid)
        {
            // 折射档：顶部 40% 强白高光，中段偏冷灰，底部更深。
            stops.Add(new GradientStop(Color.FromArgb(255, 0xFF, 0xFF, 0xFF), 0.00));
            stops.Add(new GradientStop(Color.FromArgb(255, 0xFF, 0xFF, 0xFF), 0.08));
            stops.Add(new GradientStop(Color.FromArgb(250, 0xEA, 0xF1, 0xFC), 0.40));
            stops.Add(new GradientStop(Color.FromArgb(245, 0xC9, 0xD6, 0xE8), 0.42));
            stops.Add(new GradientStop(Color.FromArgb(235, 0x94, 0xA3, 0xBA), 0.72));
            stops.Add(new GradientStop(Color.FromArgb(235, 0x6B, 0x78, 0x90), 1.00));
        }
        else if (mode == GlassMode.Frosted)
        {
            // 磨砂档：整体不透明度 ≥0.9，顶部 6%~10% 再加一条纯白窄带。
            stops.Add(new GradientStop(Color.FromArgb(247, 0xFF, 0xFF, 0xFF), 0.00));
            stops.Add(new GradientStop(Color.FromArgb(255, 0xFF, 0xFF, 0xFF), 0.06));
            stops.Add(new GradientStop(Color.FromArgb(242, 0xDC, 0xE6, 0xF5), 0.14));
            stops.Add(new GradientStop(Color.FromArgb(235, 0xC9, 0xD6, 0xE8), 0.42));
            stops.Add(new GradientStop(Color.FromArgb(232, 0xA8, 0xB6, 0xCC), 0.72));
            stops.Add(new GradientStop(Color.FromArgb(232, 0x6F, 0x7C, 0x92), 1.00));
        }
        else
        {
            // 半透明档：同样渐变，整体 alpha ≈0.65。
            stops.Add(new GradientStop(Color.FromArgb(165, 0xFF, 0xFF, 0xFF), 0.00));
            stops.Add(new GradientStop(Color.FromArgb(172, 0xFF, 0xFF, 0xFF), 0.10));
            stops.Add(new GradientStop(Color.FromArgb(165, 0xDC, 0xE6, 0xF5), 0.42));
            stops.Add(new GradientStop(Color.FromArgb(160, 0xA8, 0xB6, 0xCC), 0.72));
            stops.Add(new GradientStop(Color.FromArgb(160, 0x6F, 0x7C, 0x92), 1.00));
        }

        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = stops,
        };
    }

    /// <summary>底部 28% 深色内阴影：给玻璃加「厚度」，磨砂档最重、半透明最轻。</summary>
    private static LinearGradientBrush CreateBottomShadow(GlassMode mode)
    {
        var strength = mode switch
        {
            GlassMode.Frosted => (byte)128,      // α0.50
            GlassMode.Liquid => (byte)115,       // α0.45
            _ => (byte)90,                       // 半透明 α0.35
        };
        var stops = new GradientStops
        {
            new GradientStop(Color.FromArgb(0, 10, 16, 28), 0.00),
            new GradientStop(Color.FromArgb(0, 10, 16, 28), 0.72),
            new GradientStop(Color.FromArgb((byte)(strength / 2), 10, 16, 28), 0.85),
            new GradientStop(Color.FromArgb(strength, 10, 16, 28), 1.00),
        };
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = stops,
        };
    }

    /// <summary>
    /// 斜向（45°）镜面高光带：一条白色、两端透明的窄带，磨砂 α0.55、折射 α0.63、半透明 α0.31。
    /// 这是「玻璃反光」最容易被一眼认出的特征。
    /// </summary>
    private static LinearGradientBrush CreateDiagonalHighlight(GlassMode mode)
    {
        var band = mode switch
        {
            GlassMode.Liquid => (byte)160,
            GlassMode.Frosted => (byte)140,
            _ => (byte)80,
        };
        var stops = new GradientStops
        {
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.00),
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.30),
            new GradientStop(Color.FromArgb((byte)(band / 2), 255, 255, 255), 0.38),
            new GradientStop(Color.FromArgb(band, 255, 255, 255), 0.48),
            new GradientStop(Color.FromArgb(band, 255, 255, 255), 0.56),
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.68),
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.00),
        };
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = stops,
        };
    }

    /// <summary>顶部 1~2 个设备像素的亮边（按字形高度比例给 0.8%~4.5%）。</summary>
    private static LinearGradientBrush CreateTopEdgeHighlight(GlassMode mode)
    {
        var alpha = mode switch
        {
            GlassMode.Liquid => (byte)250,
            GlassMode.Frosted => (byte)235,
            _ => (byte)200,
        };
        var stops = new GradientStops
        {
            new GradientStop(Color.FromArgb(alpha, 255, 255, 255), 0.000),
            new GradientStop(Color.FromArgb((byte)(alpha * 0.8), 255, 255, 255), 0.008),
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.045),
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.000),
        };
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = stops,
        };
    }

    /// <summary>磨砂颗粒层：64×64 随机灰度瓦片以 ImageBrush 平铺，磨砂档 0.15 / 折射 0.11 / 半透明 0.08。</summary>
    private static DrawingGroup CreateNoiseLayer(GlassMode mode, Rect rect)
    {
        var layer = new DrawingGroup { Opacity = NoiseOpacity(mode) };
        layer.Children.Add(new GeometryDrawing
        {
            Brush = GetNoiseBrush(),
            Geometry = new RectangleGeometry(rect),
        });
        return layer;
    }

    private static double NoiseOpacity(GlassMode mode) => mode switch
    {
        GlassMode.Frosted => 0.15,      // 要求 0.10~0.18，磨砂最明显
        GlassMode.Liquid => 0.11,
        GlassMode.Translucent => 0.08,
        _ => 0.12,
    };

    /// <summary>
    /// 生成/缓存磨砂颗粒瓦片：64×64、随机灰度（88~255）、完全不透明，靠外面那层 DrawingGroup.Opacity
    /// 控制总强度。用 ImageBrush 的 TileMode.Tile 平铺，DestinationRect 取字形的 1/4 —— 一个瓦片
    /// 落到字形高度的 1/4，64 个噪点像素就压到约 1~2 个设备像素，看起来才是「霜」而不是「噪点块」。
    /// </summary>
    private static ImageBrush GetNoiseBrush()
    {
        if (_noiseBrush is { } cached) return cached;

        lock (NoiseLock)
        {
            if (_noiseBrush is { } existing) return existing;

            const int size = 64;
            var pixels = new int[size * size];
            var random = new Random(20261122);
            for (var i = 0; i < pixels.Length; i++)
            {
                var v = (byte)random.Next(88, 256);
                pixels[i] = unchecked((int)(0xFF000000u | ((uint)v << 16) | ((uint)v << 8) | v));
            }

            var bitmap = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using (var frame = bitmap.Lock())
            {
                var rowBytes = frame.RowBytes;
                for (var y = 0; y < size; y++)
                    Marshal.Copy(pixels, y * size, IntPtr.Add(frame.Address, y * rowBytes), size);
            }

            _noiseBrush = new ImageBrush(bitmap)
            {
                TileMode = TileMode.Tile,
                Stretch = Stretch.Fill,
                DestinationRect = new RelativeRect(0, 0, 0.25, 0.25, RelativeUnit.Relative),
            };
            return _noiseBrush;
        }
    }

    private enum GlyphApplyResult
    {
        Applied,
        Unchanged,
        Deferred,   // 本趟材质 / 合成预算用尽：先保持旧视觉（或矢量），下一趟继续
        Failed,
    }

    /// <summary>
    /// 给这块文字烘/取一张「整套材质位图」当 Foreground：渐变 + 颗粒 + 斜高光 + 底阴影 + 顶亮边
    /// 全部直接写进像素；真玻璃纹理可用时合成进同一张图。**最终只输出一张 ImageBrush**。
    /// 材质烘焙与合成受每趟 <paramref name="materialBudget"/> 限制；合成结果按（材质图, 纹理）缓存。
    /// </summary>
    private GlyphApplyResult ApplyGlyphMaterial(TextBlock block, GlassMode mode, PixelSize size,
                                                Bitmap? glassTexture, ref int materialBakes, int materialBudget)
    {
        // 档位 / 纹理都没变：不重烘（保留颗粒），只把被外部改掉的前景重盖回去
        if (_glyphStates.TryGetValue(block, out var existing)
            && existing.FinalBitmap is not null
            && existing.Mode == (int)mode
            && ReferenceEquals(existing.Texture, glassTexture))
        {
            var current = block.GetValue(TextBlock.ForegroundProperty);
            if (existing.Applied is not null && !ReferenceEquals(current, existing.Applied))
            {
                existing.Original = current;
                try { block.SetCurrentValue(TextBlock.ForegroundProperty, existing.Applied); }
                catch { /* 控件已销毁：保持现状 */ }
            }
            return GlyphApplyResult.Unchanged;
        }

        GlyphMaterialEntry? entry = null;
        GlyphComposedEntry? composedEntry = null;
        var usedGlass = glassTexture;
        var cost = 0;

        try
        {
            entry = AcquireGlyphMaterial(mode, size, out var newMaterial);
            if (newMaterial) cost++;

            if (usedGlass is not null)
            {
                composedEntry = AcquireComposed(mode, entry, usedGlass, out var newComposed);
                if (composedEntry is null) usedGlass = null;   // 合成不了就只用材质图
                else if (newComposed) cost++;
            }

            if (cost > 0 && materialBakes + cost > materialBudget)
            {
                ReleaseGlyphMaterial(entry);
                if (composedEntry is not null) ReleaseGlyphComposed(composedEntry);
                return GlyphApplyResult.Deferred;
            }
            materialBakes += cost;
        }
        catch (Exception ex)
        {
            if (entry is not null) ReleaseGlyphMaterial(entry);
            if (composedEntry is not null) ReleaseGlyphComposed(composedEntry);
            BackgroundDiagnostics.Write("glyph-material-error", $"mode={mode} size={size}", ex);
            return GlyphApplyResult.Failed;
        }

        var final = composedEntry?.Bitmap ?? entry.Bitmap;
        var state = existing ?? new GlyphState();
        if (existing is null) _glyphStates[block] = state;

        // 记下「没有材质时这块文字该长什么样」：外部刚改过就以外部为准。原色只用于还原。
        var before = block.GetValue(TextBlock.ForegroundProperty);
        if (state.Applied is null || !ReferenceEquals(before, state.Applied)) state.Original = before;

        IBrush brush;
        try { brush = new ImageBrush(final) { Stretch = Stretch.Fill }; }
        catch
        {
            ReleaseGlyphMaterial(entry);
            if (composedEntry is not null) ReleaseGlyphComposed(composedEntry);
            return GlyphApplyResult.Failed;
        }

        try { block.SetCurrentValue(TextBlock.ForegroundProperty, brush); }
        catch
        {
            ReleaseGlyphMaterial(entry);
            if (composedEntry is not null) ReleaseGlyphComposed(composedEntry);
            return GlyphApplyResult.Failed;
        }

        // 先换后放
        var oldTexture = state.Texture;
        var oldMaterial = state.Material;
        var oldComposed = state.ComposedEntry;

        state.Applied = brush;
        state.Mode = (int)mode;
        state.Texture = usedGlass;
        state.FinalBitmap = final;
        state.Material = entry;
        state.ComposedEntry = composedEntry;

        if (usedGlass is not null) _backdrop?.RetainGlyphGlass(usedGlass);
        if (oldTexture is not null && !ReferenceEquals(oldTexture, usedGlass)) _backdrop?.ReleaseGlyphGlass(oldTexture);
        if (oldMaterial is not null && !ReferenceEquals(oldMaterial, entry)) ReleaseGlyphMaterial(oldMaterial);
        if (oldComposed is not null && !ReferenceEquals(oldComposed, composedEntry)) ReleaseGlyphComposed(oldComposed);
        return GlyphApplyResult.Applied;
    }

    /// <summary>还原一块文字的原 Foreground，并放掉它占的纹理 / 材质图（先还原、后释放）。</summary>
    private void ResetGlyphGlass(TextBlock block)
    {
        if (!_glyphStates.TryGetValue(block, out var state)) return;
        _glyphStates.Remove(block);
        RestoreGlyphForeground(block, state);
        _backdrop?.ReleaseGlyphGlass(state.Texture);
        if (state.Material is not null) ReleaseGlyphMaterial(state.Material);
        if (state.ComposedEntry is not null) ReleaseGlyphComposed(state.ComposedEntry);
        state.Texture = null;
        state.Material = null;
        state.ComposedEntry = null;
        state.FinalBitmap = null;
        state.Applied = null;
        state.SkipGlass = false;
        state.SkipSignature = 0;
    }

    private void RestoreAllGlyphGlass()
    {
        if (_glyphStates.Count == 0) return;
        foreach (var block in _glyphStates.Keys.ToList()) ResetGlyphGlass(block);
        _glyphStates.Clear();
    }

    /// <summary>
    /// 用 SetCurrentValue 还原（不断绑定）。外部已经改过前景时以外部为准 —— 和字体 / 颜色
    /// 那套「别用旧快照盖掉已经变过的文字」的规矩一致。
    /// </summary>
    private static void RestoreGlyphForeground(TextBlock block, GlyphState state)
    {
        try
        {
            var current = block.GetValue(TextBlock.ForegroundProperty);
            if (state.Applied is null || !ReferenceEquals(current, state.Applied)) state.Original = current;
            block.SetCurrentValue(TextBlock.ForegroundProperty, state.Original);
        }
        catch { /* 控件已销毁 */ }
    }

    /// <summary>
    /// 背景层把字形玻璃缓存整个作废了（换背景底图 / 离树）：它已经释放了位图，这里只把
    /// Foreground 还原、丢掉引用，**不能**再调 ReleaseGlyphGlass。下一趟刷新会重新烘。
    /// </summary>
    private void OnGlyphGlassInvalidated(object? sender, EventArgs e)
    {
        foreach (var block in _glyphStates.Keys.ToList())
        {
            var state = _glyphStates[block];
            _glyphStates.Remove(block);
            RestoreGlyphForeground(block, state);
            if (state.Material is not null) ReleaseGlyphMaterial(state.Material);
            if (state.ComposedEntry is not null) ReleaseGlyphComposed(state.ComposedEntry);
            state.Texture = null;
            state.Material = null;
            state.ComposedEntry = null;
            state.FinalBitmap = null;
            state.Applied = null;
        }
        ScheduleGlyphGlassRefresh();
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

    /// <summary>一块文字的字形玻璃账本：原 Foreground、当前画刷、纹理 / 材质位图。</summary>
    private sealed class GlyphState
    {
        public IBrush? Original;
        public IBrush? Applied;
        public int Mode;
        public bool SkipGlass;           // 多行 / 多 run：永久性不套真玻璃纹理
        public int SkipSignature;        // 打标记时的形状签名，文字结构变了才重新尝试
        public Bitmap? Texture;          // 真玻璃纹理（BackdropLayer 持有引用计数）
        public Bitmap? FinalBitmap;      // 传给 Foreground 的那张（材质图或合成图）
        public GlyphMaterialEntry? Material;      // 缓存里的材质图（自己持有一次引用）
        public GlyphComposedEntry? ComposedEntry; // 缓存里的合成图（自己持有一次引用）
    }
}
