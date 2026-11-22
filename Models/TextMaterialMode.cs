namespace LargeScreenClockRevived.Models;

/// <summary>
/// 组件「文字材质」的三种档位（<see cref="ComponentLayout.TextMaterial"/>）。
///
/// 材质**只作用在文字字形本身**：改的是 <see cref="Avalonia.Controls.TextBlock"/> 的 Foreground 画刷
/// 与 Effect，既不在文字背后垫薄片/外框，也不铺满组件整块区域。
/// 实现见 <c>Views/TextMaterialLayer.cs</c>（1.4.10 起只处理文字，图标不加 Effect）。
/// </summary>
public enum TextMaterialMode
{
    /// <summary>不叠材质，文字直接用主题色画在背景上（默认，零开销）。</summary>
    None = 0,

    /// <summary>磨砂：字形填充换成半透明纵向渐变，再加很轻的边缘模糊。</summary>
    Frosted = 1,

    /// <summary>液态玻璃：字形渐变加白色高光 + 字下半透明投影，做出「玻璃厚度」的感觉。</summary>
    LiquidGlass = 2,
}
