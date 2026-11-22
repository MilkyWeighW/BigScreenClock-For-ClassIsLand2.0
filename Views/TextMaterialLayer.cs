using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Views;

/// <summary>
/// 组件「文字材质」：直接改文字**字形填充**的观感（前景画刷 + 轻微效果），
/// 不是给文字背后垫一块外框薄片 —— 用户明确不要「背后一块玻璃」，要的是字本身像磨砂玻璃/液态玻璃。
///
/// 为什么这么做：
/// - Avalonia 没有 BackdropFilter，拿不到「文字下面已经画好的背景像素」。真要把背景磨砂等于每帧截屏送
///   D2D/Skia，4K 上几十毫秒一次，大屏扛不住。所以「玻璃感」只能落在文字自身：
///   用半透明渐变做出厚薄与高光、用小半径模糊/投影柔化字形边缘；
/// - DWM 原生透明窗口（<c>BackgroundKind.NativeBlur</c>）仍可以作为底层磨砂 —— 文字半透明，
///   透出来的就是窗口后面被 DWM 模糊过的背景。但**材质本身不吃背景像素**，只是把字做得像玻璃。
///
/// 实现约定：
/// - 本类不是控件、没有视觉节点：由 <see cref="ComponentHost"/> 在组件内容层上调用它；
/// - 对每个 <see cref="TextBlock"/> 快照 (Foreground, Effect)，用 SetCurrentValue 盖上材质画刷与效果
///   （保留绑定：换主题/改颜色时绑定仍会更新，本类检测到再按新颜色重建）；
/// - 快照按「这块文字自己最后一次的原始值」记录：绑定后来换过颜色（主题切换、逐组件自定义颜色），
///   就以新值为准更新快照，绝不用第一次见到的旧值把已经变过的文字还原回去；
/// - 逐组件自定义颜色通过 <see cref="SetAccentColor"/> 传进来当基准色，不另写文字前景 ——
///   这样快照里始终是「没套材质时这块文字本该有的颜色」，换色/还原都不会串；
/// - 原 Foreground 不是纯色的文字块（渐变/图片画刷）跳过，不硬改；
/// - 只处理文字：图标不套 Effect（模糊/投影会让图标边缘发虚、读不清），图标上色由 ComponentHost 负责；
/// - Mode = None / Detach 时按快照恢复；
/// - 画刷按 (材质档位, 基准色) 缓存，布局回调里不 new；效果对象按文字块各建一份（Avalonia 的 Effect
///   实例不跨控件共用），但只在档位/基准色变化时创建，正常刷新不重建。
/// </summary>
public sealed class TextMaterialLayer
{
    /// <summary>磨砂档的字形边缘模糊半径：只柔化边缘，保证小字号仍读得清。</summary>
    private const double FrostedBlurRadius = 0.8;

    /// <summary>液态玻璃档的投影模糊半径：模拟玻璃厚度在字下形成的影子。</summary>
    private const double LiquidShadowBlur = 5;

    /// <summary>液态玻璃档的投影垂直偏移。</summary>
    private const double LiquidShadowOffsetY = 1;

    /// <summary>液态玻璃档投影颜色（半透明黑）。</summary>
    private static readonly Color LiquidShadowColor = Color.FromArgb(0x80, 0x00, 0x00, 0x00);

    /// <summary>基准色 → 渐变画刷（同色文字共用；换主题时新的基准色自然命中另一项）。</summary>
    private readonly Dictionary<(TextMaterialMode Mode, uint Argb), LinearGradientBrush> _brushCache = new();

    /// <summary>已经套过材质的文字块 → 该块自己的原始值与当前套上去的画刷/效果。</summary>
    private readonly Dictionary<TextBlock, AppliedText> _applied = new();

    private Visual? _source;
    private TextMaterialMode _mode = TextMaterialMode.None;
    private Color? _accentColor;
    private bool _hooked;

    /// <summary>本类当前套的材质档位（0 无 / 1 磨砂 / 2 液态玻璃）。</summary>
    public TextMaterialMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            // 换档位要先按旧快照还原，再按新档位重新套：快照里记的是原始 Foreground/Effect
            RestoreAll();
            _mode = value;
            ApplyAll();
        }
    }

    /// <summary>
    /// 组件自定义前景色（null = 用文字自己的前景色当基准）。由 <see cref="ComponentHost"/> 在每次 Apply 时同步。
    /// 换色只重建画刷，不动快照 —— 快照里始终是「没套材质时本该有的颜色」。
    /// </summary>
    public void SetAccentColor(Color? accentColor)
    {
        if (_accentColor == accentColor) return;
        _accentColor = accentColor;
        if (_mode == TextMaterialMode.None || _source is null) return;

        foreach (var (text, state) in _applied)
        {
            RefreshOriginalIfExternal(text, state);
            if (!ApplyMaterial(text, state)) RestoreEffect(text, state);
        }
    }

    /// <summary>
    /// 接上要处理的文字所在的内容根（通常是组件的 ContentPresenter）。
    /// 文字会现生现灭（计数片段、音量五档、预警条目……），所以挂 LayoutUpdated 兜住新出现的文字块；
    /// 布局回调里只做「引用比较 + 必要时重套」，正常刷新不重建画刷。
    /// </summary>
    public void AttachSource(Visual source)
    {
        if (ReferenceEquals(_source, source))
        {
            ApplyAll();
            return;
        }

        DetachSource();
        _source = source;
        if (source is Control control)
        {
            control.LayoutUpdated += OnSourceLayoutUpdated;
            _hooked = true;
        }

        ApplyAll();
    }

    /// <summary>断开内容根并还原所有被改过的文字（组件摘掉材质 / 离开可视树时调用）。</summary>
    public void DetachSource()
    {
        if (_source is Control control && _hooked) control.LayoutUpdated -= OnSourceLayoutUpdated;
        _hooked = false;

        RestoreAll();
        _source = null;
    }

    private void OnSourceLayoutUpdated(object? sender, EventArgs e) => ApplyAll();

    /// <summary>
    /// 遍历内容层里的文字块，该套的套上、该按新颜色重建的重建。
    /// 已经套过且画刷还是我们那一份的，直接跳过（绝大多数刷新都走这条，不产生分配）。
    /// </summary>
    private void ApplyAll()
    {
        if (_mode == TextMaterialMode.None) return;
        if (_source is not { } source) return;

        // 文字块被数据模板销毁后，快照留着会攥住旧控件；不再挂树上的直接丢掉（控件已销毁，不必还原）
        if (_applied.Count > 0)
        {
            foreach (var stale in _applied.Keys.Where(t => !t.IsAttachedToVisualTree()).ToList())
                _applied.Remove(stale);
        }

        foreach (var text in source.GetVisualDescendants().OfType<TextBlock>())
            ApplyToText(text);
    }

    private void ApplyToText(TextBlock text)
    {
        if (_applied.TryGetValue(text, out var state))
        {
            RefreshOriginalIfExternal(text, state);

            // 画刷还是我们放的那一份 → 没动过，跳过（基准色变化由 SetAccentColor 直接重建）
            if (state.Brush is not null
                && ReferenceEquals(text.GetValue(TextBlock.ForegroundProperty), state.Brush))
                return;

            if (!ApplyMaterial(text, state)) RestoreEffect(text, state);
            return;
        }

        // 第一次处理：记下「没套材质时这块文字本来的值」，以后还原就回到这里
        var created = new AppliedText
        {
            OriginalForeground = text.GetValue(TextBlock.ForegroundProperty),
            OriginalEffect = text.GetValue(Visual.EffectProperty),
        };
        if (ApplyMaterial(text, created)) _applied[text] = created;
    }

    /// <summary>
    /// 前景/效果被外部改过（绑定更新、主题切换）时，把外部这份记成新的原始值。
    /// 这是「还原快照按每块文字自己的原始值记录」的关键：旧实现一直用第一次见到的值还原，
    /// 于是换过主题之后再关材质，文字会退回上一套主题色。
    /// </summary>
    private static void RefreshOriginalIfExternal(TextBlock text, AppliedText state)
    {
        var currentForeground = text.GetValue(TextBlock.ForegroundProperty);
        if (state.Brush is null || !ReferenceEquals(currentForeground, state.Brush))
            state.OriginalForeground = currentForeground;

        var currentEffect = text.GetValue(Visual.EffectProperty);
        if (state.Effect is null || !ReferenceEquals(currentEffect, state.Effect))
            state.OriginalEffect = currentEffect;
    }

    /// <summary>
    /// 按当前基准色套一次材质。返回 false 表示这块文字不适用（前景不是纯色且没有组件颜色），
    /// 调用方负责把效果还原掉。
    /// </summary>
    private bool ApplyMaterial(TextBlock text, AppliedText state)
    {
        var baseColor = _accentColor ?? (state.OriginalForeground as ISolidColorBrush)?.Color;
        if (baseColor is not { } color)
        {
            state.Brush = null;
            state.Effect = null;
            return false;
        }

        state.BaseColor = color;
        state.Brush = GetBrush(color);
        state.Effect = BuildEffect();

        try { text.SetCurrentValue(TextBlock.ForegroundProperty, state.Brush); } catch { /* 控件正在销毁 */ }
        try { text.SetCurrentValue(Visual.EffectProperty, state.Effect); } catch { /* 控件正在销毁 */ }
        return true;
    }

    /// <summary>只还原效果、把前景留给文字自己（基准色不是纯色、做不出同色系玻璃时）。</summary>
    private static void RestoreEffect(TextBlock text, AppliedText state)
    {
        if (state.Effect is not null)
        {
            try
            {
                if (ReferenceEquals(text.GetValue(Visual.EffectProperty), state.Effect))
                    text.SetCurrentValue(Visual.EffectProperty, state.OriginalEffect);
            }
            catch { /* 控件已销毁 */ }
        }

        state.Effect = null;
        state.Brush = null;
    }

    /// <summary>按当前档位造一个「字形效果」：磨砂柔边 / 液态玻璃投影。每块文字各一份实例。</summary>
    private IEffect? BuildEffect()
    {
        return _mode switch
        {
            // 磨砂字：极轻的模糊只柔化字形边缘，看起来像蒙了一层细砂，又不至于糊掉笔画
            TextMaterialMode.Frosted => new BlurEffect { Radius = FrostedBlurRadius },
            // 液态玻璃字：字下一点半透明投影，像玻璃有厚度；渐变高光负责「表面反光」
            TextMaterialMode.LiquidGlass => new DropShadowEffect
            {
                Color = LiquidShadowColor,
                BlurRadius = LiquidShadowBlur,
                OffsetY = LiquidShadowOffsetY,
            },
            _ => null,
        };
    }

    /// <summary>取（并缓存）以基准色为基调的渐变画刷。</summary>
    private LinearGradientBrush GetBrush(Color baseColor)
    {
        var key = (_mode, baseColor.ToUInt32());
        if (_brushCache.TryGetValue(key, out var cached)) return cached;

        var brush = BuildBrush(baseColor);
        _brushCache[key] = brush;
        return brush;
    }

    private LinearGradientBrush BuildBrush(Color baseColor)
    {
        var stops = new GradientStops();

        if (_mode == TextMaterialMode.LiquidGlass)
        {
            // 液态玻璃：顶部白色高光（像玻璃表面反光）→ 中段原色 → 底部略透，形成厚度感
            stops.Add(new GradientStop(WithAlpha(Colors.White, 0x8C), 0.0));
            stops.Add(new GradientStop(WithAlpha(baseColor, 0xE6), 0.42));
            stops.Add(new GradientStop(WithAlpha(baseColor, 0xB3), 1.0));
        }
        else
        {
            // 磨砂：顶部更实、底部略淡，整体半透明 —— 叠在 DWM 模糊背景上就是磨砂玻璃上的字
            stops.Add(new GradientStop(WithAlpha(baseColor, 0xF2), 0.0));
            stops.Add(new GradientStop(WithAlpha(baseColor, 0xBF), 1.0));
        }

        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = stops,
        };
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    /// <summary>还原所有套过材质的文字块（Mode=None / 换档位 / 断开内容根时）。</summary>
    private void RestoreAll()
    {
        if (_applied.Count == 0) return;

        foreach (var (text, state) in _applied)
            Restore(text, state);

        _applied.Clear();
    }

    /// <summary>把一块文字还原成材质之前的 Foreground / Effect（用 SetCurrentValue，绑定不会丢）。</summary>
    private static void Restore(TextBlock text, AppliedText state)
    {
        try
        {
            // 只有前景还是我们放的才按快照还原；外部已经改过（主题/组件颜色）就以外部为准，
            // 不能拿旧快照把新颜色盖掉。
            if (state.Brush is null
                || ReferenceEquals(text.GetValue(TextBlock.ForegroundProperty), state.Brush))
                text.SetCurrentValue(TextBlock.ForegroundProperty, state.OriginalForeground);
        }
        catch { /* 控件已销毁 */ }

        try
        {
            if (state.Effect is null
                || ReferenceEquals(text.GetValue(Visual.EffectProperty), state.Effect))
                text.SetCurrentValue(Visual.EffectProperty, state.OriginalEffect);
        }
        catch { /* 控件已销毁 */ }
    }

    /// <summary>一块文字自己的原始值与当前套上去的画刷/效果（判断是否被外部改过、还原用）。</summary>
    private sealed class AppliedText
    {
        public Color BaseColor;
        public IBrush? Brush;
        public IEffect? Effect;
        public IBrush? OriginalForeground;
        public IEffect? OriginalEffect;
    }
}
