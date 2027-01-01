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
            string? FontFamily, double FontSize, int FontWeight, int TextMaterial, string? MaterialTint,
            int Width, int Height) _appliedSignature;

    private bool _hasAppliedSignature;

    private PluginSettings? _settings;

    private ContentPresenter? _presenter;

    private readonly Dictionary<TextBlock, FontState> _textFonts = new();

    private bool _fontsHooked;

    public ComponentHost()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        RenderTransformOrigin = RelativePoint.Center;
        Template = new FuncControlTemplate<ComponentHost>(CreateTemplate);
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

        host._presenter = presenter;
        return presenter;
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
        _hasAppliedSignature = false;

        RestoreTextTint();
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName)
            && e.PropertyName != nameof(PluginSettings.ComponentLayouts))
        {
            if (_layout is { TextMaterial: > 0 } && string.IsNullOrWhiteSpace(_layout.MaterialTint)) Apply();
            return;
        }

        if (_settings is not { } settings || string.IsNullOrEmpty(ComponentId)) return;
        if (!string.IsNullOrEmpty(e.PropertyName)
            && ReferenceEquals(settings.GetComponentLayout(ComponentId), _layout))
            return;

        UnhookLayout();
        HookLayout();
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
        var materialTint = layout.TextMaterial > 0
            ? (string.IsNullOrWhiteSpace(layout.MaterialTint) ? DefaultMaterialTint() : layout.MaterialTint)
            : "";
        var signature = (layout.Scale, layout.StretchX, layout.StretchY, layout.OffsetX, layout.OffsetY,
            layout.Opacity, layout.FontFamily, layout.FontSize, layout.FontWeight, layout.TextMaterial,
            materialTint,
            (int)Math.Round(surfaceWidth), (int)Math.Round(surfaceHeight));
        if (_hasAppliedSignature && signature == _appliedSignature && _presenter is not null) return;
        _hasAppliedSignature = true;
        _appliedSignature = signature;

        Opacity = layout.Opacity;

        ApplyTransform(layout);

        if (IsSticker)
        {
            RestoreTextFonts();
            RestoreTextTint();
            return;
        }

        ApplyTextFonts(layout);
        ApplyTextTint(layout);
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
                try { text.SetCurrentValue(TextBlock.FontFamilyProperty, state.OriginalFamily); } catch { }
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
                try { text.SetCurrentValue(TextBlock.FontSizeProperty, state.OriginalSize); } catch { }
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
                try { text.SetCurrentValue(TextBlock.FontWeightProperty, state.OriginalWeight); } catch { }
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
                try { text.SetCurrentValue(TextBlock.FontFamilyProperty, state.OriginalFamily); } catch { }
            if (state.SizeOverridden)
                try { text.SetCurrentValue(TextBlock.FontSizeProperty, state.OriginalSize); } catch { }
            if (state.WeightOverridden)
                try { text.SetCurrentValue(TextBlock.FontWeightProperty, state.OriginalWeight); } catch { }
        }

        _textFonts.Clear();
    }

    private readonly Dictionary<TextBlock, IBrush?> _textTintOriginal = new();

    private readonly Dictionary<TextBlock, IBrush> _textTintApplied = new();

    private bool _applyingTint;

    private void ApplyTextTint(ComponentLayout layout)
    {
        if (IsSticker || layout.TextMaterial <= 0 || _presenter is null)
        {
            RestoreTextTint();
            return;
        }

        HookTintUpdates();

        var tint = TryParseColor(string.IsNullOrWhiteSpace(layout.MaterialTint)
            ? DefaultMaterialTint()
            : layout.MaterialTint);
        if (tint is not { } tintColor)
        {
            RestoreTextTint();
            return;
        }

        var texts = _presenter.GetVisualDescendants().OfType<TextBlock>().ToList();
        var textSet = texts.ToHashSet();

        if (_textTintOriginal.Count > 0)
        {
            foreach (var stale in _textTintOriginal.Keys.Where(t => !textSet.Contains(t)).ToList())
            {
                stale.PropertyChanged -= OnTextForegroundChanged;
                _textTintOriginal.Remove(stale);
                _textTintColors.Remove(stale);
                _textTintApplied.Remove(stale);
            }
        }

        foreach (var text in texts)
        {
            var current = text.GetValue(TextBlock.ForegroundProperty);
            var applied = _textTintApplied.TryGetValue(text, out var appliedBrush);

            if (!applied || !ReferenceEquals(current, appliedBrush))
            {
                if (!_textTintOriginal.ContainsKey(text))
                    text.PropertyChanged += OnTextForegroundChanged;
                _textTintOriginal[text] = current;
            }

            var baseColor = (_textTintOriginal[text] as ISolidColorBrush)?.Color ?? tintColor;
            var blended = BlendTint(baseColor, tintColor, layout.TextMaterial);
            var brush = GetTintBrush(blended);

            if (applied && ReferenceEquals(current, brush)) continue;
            _textTintColors[text] = blended;
            _textTintApplied[text] = brush;

            _applyingTint = true;
            try { text.SetCurrentValue(TextBlock.ForegroundProperty, brush); }
            catch { }
            finally { _applyingTint = false; }
        }
    }

    private readonly Dictionary<TextBlock, Color> _textTintColors = new();

    private readonly Dictionary<Color, IBrush> _tintBrushes = new();

    private IBrush GetTintBrush(Color color)
    {
        if (_tintBrushes.TryGetValue(color, out var brush)) return brush;
        brush = new SolidColorBrush(color);
        _tintBrushes[color] = brush;
        return brush;
    }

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
        => QueueTintRefresh();

    private void OnTextForegroundChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != TextBlock.ForegroundProperty || _applyingTint) return;
        if (_layout is not { TextMaterial: > 0 }) return;
        QueueTintRefresh();
    }

    private void QueueTintRefresh()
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
            text.PropertyChanged -= OnTextForegroundChanged;
            if (!_textTintApplied.TryGetValue(text, out var applied)) continue;
            if (!ReferenceEquals(text.GetValue(TextBlock.ForegroundProperty), applied)) continue;
            try { text.SetCurrentValue(TextBlock.ForegroundProperty, brush); } catch { }
        }
        _textTintOriginal.Clear();
        _textTintColors.Clear();
        _textTintApplied.Clear();
    }

    private static Color BlendTint(Color baseColor, Color tint, int mode)
    {
        var weight = tint.A / 255.0;
        if (mode == 2) return Mix(baseColor, Multiply(baseColor, tint), weight);
        var amount = (mode == 3 ? 0.72 : 0.42) * weight;
        return Mix(baseColor, Color.FromRgb(tint.R, tint.G, tint.B), amount);
    }

    private static Color Multiply(Color baseColor, Color tint) => Color.FromArgb(
            baseColor.A,
            (byte)(baseColor.R * tint.R / 255),
            (byte)(baseColor.G * tint.G / 255),
            (byte)(baseColor.B * tint.B / 255));

    private static Color Mix(Color from, Color to, double amount)
        => Color.FromArgb(
            from.A,
            (byte)(from.R + (to.R - from.R) * amount),
            (byte)(from.G + (to.G - from.G) * amount),
            (byte)(from.B + (to.B - from.B) * amount));

    private static Color? TryParseColor(string hex)
        => string.IsNullOrWhiteSpace(hex) ? null : Color.TryParse(hex, out var color) ? color : null;

    private string DefaultMaterialTint()
    {
        return _settings is null ? "#FFFFFFFF" : ClockThemeApplier.ResolveProgressColor(_settings);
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
