using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Views;

public class ComponentHost : ContentControl
{

    public static readonly StyledProperty<string> ComponentIdProperty =
        AvaloniaProperty.Register<ComponentHost, string>(nameof(ComponentId), string.Empty);

    private ComponentLayout? _layout;
    private ClockSurface? _surface;
    private bool _hooked;

    private (double Scale, double StretchX, double StretchY, double OffsetX, double OffsetY, double Opacity,
            string? FontFamily, double FontSize, int FontWeight, int TextMaterial,
            string? ColorOverlay, double ColorOverlayOpacity,
            double MaterialBrightness, int Width, int Height) _appliedSignature;

    private bool _hasAppliedSignature;

    private (double Scale, double StretchX, double StretchY, double OffsetX, double OffsetY,
            int SurfaceWidth, int SurfaceHeight) _appliedPlacementSignature;

    private bool _hasPlacementSignature;

    private PluginSettings? _settings;

    private ContentPresenter? _presenter;

    private GlassTextOverlay? _glassOverlay;

    private ComponentColorOverlay? _colorOverlay;

    private readonly Dictionary<TextBlock, FontState> _textFonts = new();

    private bool _fontsHooked;

    public ComponentHost()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        RenderTransformOrigin = RelativePoint.Center;
        Template = new FuncControlTemplate<ComponentHost>(CreateTemplate);
        PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
                _glassOverlay?.RefreshPlacement();
        };
        DataContextChanged += (_, _) =>
        {
            if (!this.IsAttachedToVisualTree()) return;
            if (_hooked && ReferenceEquals(_settings, ResolveSettings())) return;
            UnhookLayout();
            HookLayout();
        };
    }

    public string ComponentId
    {
        get => GetValue(ComponentIdProperty);
        set => SetValue(ComponentIdProperty, value);
    }

    private bool IsSticker => ComponentIds.TryGetImageInstanceId(ComponentId, out _);

    private static Control CreateTemplate(ComponentHost host, INameScope scope)
    {
        var presenter = new ContentPresenter { Name = "PART_ContentPresenter" };
        presenter[!ContentPresenter.ContentProperty] = host[!ContentProperty];
        presenter[!ContentPresenter.HorizontalContentAlignmentProperty] =
            host[!HorizontalContentAlignmentProperty];
        presenter[!ContentPresenter.VerticalContentAlignmentProperty] =
            host[!VerticalContentAlignmentProperty];

        var overlay = new GlassTextOverlay();
        var colorOverlay = new ComponentColorOverlay();
        var panel = new Panel();
        panel.Children.Add(presenter);
        panel.Children.Add(overlay);
        panel.Children.Add(colorOverlay);

        host._presenter = presenter;
        host._glassOverlay = overlay;
        host._colorOverlay = colorOverlay;
        return panel;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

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

    private void ApplyCatalogZIndex()
    {
        var zIndex = CatalogZIndex(ComponentId);
        if (ZIndex != zIndex) ZIndex = zIndex;
    }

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
        if (ResolveSettings() is not { } settings) return;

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

        RestoreTextFonts();
        RestoreGlassText();
        _hasAppliedSignature = false;

        _glassOverlay?.Configure(null, false, 0, Colors.White, 0);
        _colorOverlay?.Configure(null, false, Colors.White, 0);
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName)
            && e.PropertyName != nameof(PluginSettings.ComponentLayouts))
        {
            if (e.PropertyName == nameof(PluginSettings.GlassMaterialBrightness))
                Apply();
            return;
        }

        if (_settings is not { } settings || string.IsNullOrEmpty(ComponentId)) return;
        var live = settings.GetComponentLayout(ComponentId);
        if (ReferenceEquals(live, _layout))
        {
            Apply();
            return;
        }

        // 设置事务每次提交都会克隆 ComponentLayouts；只替换监听的布局对象并重新套用，
        // 不能走 UnhookLayout/HookLayout，否则毛玻璃覆盖层会被反复关闭重开而闪烁。
        if (live is null)
        {
            UnhookLayout();
            return;
        }

        if (_layout is not null) _layout.PropertyChanged -= OnLayoutPropertyChanged;
        _layout = live;
        _layout.PropertyChanged += OnLayoutPropertyChanged;
        Apply();
    }

    private PluginSettings? ResolveSettings()
        => (DataContext as ViewModels.FullScreenClockViewModel)?.Settings ?? _surface?.Settings;

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e) => Apply();

    private void OnSurfaceSizeChanged(object? sender, SizeChangedEventArgs e) => Apply();

    private void Apply()
    {
        if (_layout is not { } layout) return;

        ApplyTemplate();

        var surfaceWidth = _surface?.Bounds.Width ?? 0;
        var surfaceHeight = _surface?.Bounds.Height ?? 0;
        var colorOverlay = layout.ColorOverlay ?? "";
        var glassBrightness = _settings?.GlassMaterialBrightness ?? 0;
        var signature = (layout.Scale, layout.StretchX, layout.StretchY, layout.OffsetX, layout.OffsetY,
            layout.Opacity, layout.FontFamily, layout.FontSize, layout.FontWeight, layout.TextMaterial,
            colorOverlay, layout.ColorOverlayOpacity, glassBrightness,
            (int)Math.Round(surfaceWidth), (int)Math.Round(surfaceHeight));
        if (_hasAppliedSignature && signature == _appliedSignature && _presenter is not null) return;
        _hasAppliedSignature = true;
        _appliedSignature = signature;

        Opacity = layout.Opacity;

        var placementSignature = (layout.Scale, layout.StretchX, layout.StretchY,
            layout.OffsetX, layout.OffsetY, (int)Math.Round(surfaceWidth), (int)Math.Round(surfaceHeight));
        if (!_hasPlacementSignature || placementSignature != _appliedPlacementSignature)
        {
            _hasPlacementSignature = true;
            _appliedPlacementSignature = placementSignature;
            ApplyTransform(layout);
            _glassOverlay?.RefreshPlacement();
        }

        if (IsSticker)
        {
            RestoreTextFonts();
            RestoreGlassText();
            _glassOverlay?.Configure(null, false, 0, Colors.White, 0);
        }
        else
        {
            ApplyTextFonts(layout);
            ApplyGlassMaterial(layout);
        }

        ApplyColorOverlay(layout);
    }

    private bool IsGlassMaterialActive(ComponentLayout layout)
        => layout.TextMaterial == ComponentLayout.TextMaterialGlass
           && ComponentIds.IsClockComponent(ComponentId);

    private void ApplyGlassMaterial(ComponentLayout layout)
    {
        if (_glassOverlay is null || _presenter is null) return;
        var active = IsGlassMaterialActive(layout);
        var brightness = active ? (_settings?.GlassMaterialBrightness ?? 0) : 0;
        _glassOverlay.Configure(
            _presenter, active, brightness,
            ResolveOverlayColor(layout), active ? layout.ColorOverlayOpacity : 0);
        ApplyGlassTextMask(active);
    }

    private static Color ResolveOverlayColor(ComponentLayout layout)
        => Color.TryParse(layout.ColorOverlay, out var color) ? color : Colors.White;

    private void ApplyColorOverlay(ComponentLayout layout)
    {
        if (_colorOverlay is null || _presenter is null) return;
        var active = !IsGlassMaterialActive(layout);
        _colorOverlay.Configure(
            _presenter, active, ResolveOverlayColor(layout), active ? layout.ColorOverlayOpacity : 0);
    }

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

        RenderTransform = new MatrixTransform(
                    Matrix.CreateScale(scaleX, scaleY) * Matrix.CreateTranslation(dx, dy));
    }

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

    private void OnLayoutUpdatedForFonts(object? sender, EventArgs e)
    {
        if (_layout is null) return;

        if (_fontsRefreshQueued) return;
        _fontsRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _fontsRefreshQueued = false;
            if (_layout is { } latest) ApplyTextFontsToTree(latest);
        }, DispatcherPriority.Background);
    }

    private bool _fontsRefreshQueued;

    private void ApplyTextFontsToTree(ComponentLayout layout)
    {
        if (_presenter is null) return;
        if (!_fontsHooked) return;

        var texts = _presenter.GetVisualDescendants().OfType<TextBlock>().ToList();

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

                var family = FontNameMatcher.Resolve(layout.FontFamily, state.OriginalFamily);
                text.SetCurrentValue(TextBlock.FontFamilyProperty, family);
                state.AppliedFamily = family;
                state.FamilyOverridden = true;
            }
            else if (state.FamilyOverridden)
            {
                try { text.SetCurrentValue(TextBlock.FontFamilyProperty, state.OriginalFamily); } catch { /* 文本可能已被移出可视树,还原原始字体属于尽力而为 */ }
                state.FamilyOverridden = false;
            }

            if (layout.FontSize > 0)
            {

                text.SetCurrentValue(TextBlock.FontSizeProperty, layout.FontSize);
                state.AppliedSize = layout.FontSize;
                state.SizeOverridden = true;
            }
            else if (state.SizeOverridden)
            {
                try { text.SetCurrentValue(TextBlock.FontSizeProperty, state.OriginalSize); } catch { /* 文本可能已被移出可视树,还原原始字号属于尽力而为 */ }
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
                try { text.SetCurrentValue(TextBlock.FontWeightProperty, state.OriginalWeight); } catch { /* 文本可能已被移出可视树,还原原始字重属于尽力而为 */ }
                state.WeightOverridden = false;
            }
        }
    }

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

            RefreshExternalFontValues(text, state);

            if (state.FamilyOverridden)
                try { text.SetCurrentValue(TextBlock.FontFamilyProperty, state.OriginalFamily); } catch { /* 容器销毁阶段文本可能已失效,还原原始字体属于尽力而为 */ }
            if (state.SizeOverridden)
                try { text.SetCurrentValue(TextBlock.FontSizeProperty, state.OriginalSize); } catch { /* 容器销毁阶段文本可能已失效,还原原始字号属于尽力而为 */ }
            if (state.WeightOverridden)
                try { text.SetCurrentValue(TextBlock.FontWeightProperty, state.OriginalWeight); } catch { /* 容器销毁阶段文本可能已失效,还原原始字重属于尽力而为 */ }
        }

        _textFonts.Clear();
    }

    private readonly Dictionary<TextBlock, double> _textGlassOriginalOpacity = new();

    private readonly Dictionary<TextBlock, IBrush?> _textGlassOriginalForeground = new();

    private bool _glassTextHooked;

    private void ApplyGlassTextMask(bool active)
    {
        if (!active || _presenter is null)
        {
            RestoreGlassText();
            return;
        }

        HookGlassTextUpdates();

        var texts = _presenter.GetVisualDescendants().OfType<TextBlock>().ToList();
        var textSet = texts.ToHashSet();

        if (_textGlassOriginalOpacity.Count > 0)
        {
            foreach (var stale in _textGlassOriginalOpacity.Keys.Where(t => !textSet.Contains(t)).ToList())
            {
                RestoreGlassTextFor(stale);
                _textGlassOriginalOpacity.Remove(stale);
                _textGlassOriginalForeground.Remove(stale);
            }
        }

        foreach (var text in texts)
        {
            if (_textGlassOriginalOpacity.ContainsKey(text)) continue;

            _textGlassOriginalOpacity[text] = text.Opacity;
            var originalForeground = text.GetValue(TextBlock.ForegroundProperty);
            _textGlassOriginalForeground[text] = originalForeground;

            try { text.SetCurrentValue(Visual.OpacityProperty, 0.0); } catch { /* 文本可能已在遍历期间被移除,置透明失败时下次布局会重建蒙版 */ }

            // 毛玻璃只需要不透明的字形蒙版，白色只用于生成覆盖层的 Alpha。
            var alpha = (originalForeground as ISolidColorBrush)?.Color.A ?? (byte)255;
            try
            {
                text.SetCurrentValue(TextBlock.ForegroundProperty,
                    new SolidColorBrush(Color.FromArgb(alpha == 0 ? (byte)255 : alpha, 255, 255, 255)));
            }
            catch
            {
                // 文本可能已在遍历期间被移除,设置白色蒙版失败时下次布局会重试
            }
        }
    }

    private void RestoreGlassTextFor(TextBlock text)
    {
        if (_textGlassOriginalOpacity.TryGetValue(text, out var opacity))
        {
            try { text.SetCurrentValue(Visual.OpacityProperty, opacity); } catch { /* 文本可能已从可视树卸载,还原透明度属于尽力而为 */ }
        }

        if (_textGlassOriginalForeground.TryGetValue(text, out var foreground))
        {
            try { text.SetCurrentValue(TextBlock.ForegroundProperty, foreground); } catch { /* 文本可能已从可视树卸载,还原前景色属于尽力而为 */ }
        }
    }

    private void RestoreGlassText()
    {
        UnhookGlassTextUpdates();

        foreach (var text in _textGlassOriginalOpacity.Keys.ToList())
            RestoreGlassTextFor(text);

        _textGlassOriginalOpacity.Clear();
        _textGlassOriginalForeground.Clear();
    }

    private void HookGlassTextUpdates()
    {
        if (_glassTextHooked) return;
        _glassTextHooked = true;
        LayoutUpdated += OnLayoutUpdatedForGlass;
    }

    private void UnhookGlassTextUpdates()
    {
        if (!_glassTextHooked) return;
        _glassTextHooked = false;
        LayoutUpdated -= OnLayoutUpdatedForGlass;
    }

    private void OnLayoutUpdatedForGlass(object? sender, EventArgs e)
    {
        if (_layout is { } layout && IsGlassMaterialActive(layout))
            ApplyGlassTextMask(true);
    }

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

}
