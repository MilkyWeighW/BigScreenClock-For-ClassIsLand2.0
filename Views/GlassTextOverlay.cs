using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Views;

/// <summary>
/// 毛玻璃文字材质：用组件内文字的字形作为不透明度蒙版，
/// 把背景采样纹理 + 斜向白色高光裁剪到文字形状内。
/// </summary>
public sealed class GlassTextOverlay : Control
{
    private Visual? _maskSource;
    private ClockSurface? _surface;
    private RenderTargetBitmap? _maskBitmap;
    private readonly ImageBrush _maskBrush = new() { Stretch = Stretch.Fill };
    private bool _active;
    private bool _tracking;
    private double _brightness;
    private byte _brightnessAlpha;
    private SolidColorBrush? _brightnessBrush;
    private Color _overlayColor = Colors.White;
    private double _overlayOpacity;
    private SolidColorBrush? _overlayBrush;
    private byte _overlayAlpha;
    private Color _overlayBrushColor;
    private string _signature = "";

    private double _sheenWidth = -1;
    private double _sheenHeight = -1;
    private LinearGradientBrush? _sheenBrush;

    public GlassTextOverlay()
    {
        IsHitTestVisible = false;
        IsVisible = false;
        ClipToBounds = true;
    }

    public void Configure(Visual? maskSource, bool active, double brightness,
        Color overlayColor, double overlayOpacityPercent)
    {
        var sourceChanged = !ReferenceEquals(_maskSource, maskSource);
        if (sourceChanged)
        {
            StopTracking();
            _maskSource = maskSource;
            _signature = "";
        }

        var normalized = active
            ? Math.Clamp(brightness, PluginSettings.MinGlassMaterialBrightness, PluginSettings.MaxGlassMaterialBrightness)
            : 0;
        var overlayOpacity = active
            ? Math.Clamp(overlayOpacityPercent / 100.0, 0, 1)
            : 0;
        if (Math.Abs(_brightness - normalized) > 0.01
            || _overlayColor != overlayColor
            || Math.Abs(_overlayOpacity - overlayOpacity) > 0.001)
        {
            _brightness = normalized;
            _overlayColor = overlayColor;
            _overlayOpacity = overlayOpacity;
            if (_active) InvalidateVisual();
        }

        EnsureSurface();

        if (!active || maskSource is null)
        {
            SetActive(false);
            return;
        }

        var wasActive = _active;
        SetActive(true);
        StartTracking();
        if (!wasActive || sourceChanged)
        {
            // 数字文本变化与布局同帧同步重绘蒙版，避免先露出底层文字、下一帧才变成毛玻璃。
            RefreshMask(force: true);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EnsureSurface();
        if (_active && _maskSource is not null)
        {
            StartTracking();
            RefreshMask(force: true);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopTracking();
        if (_surface is not null)
        {
            _surface.GlassBackdrop.TextureChanged -= OnTextureChanged;
            _surface = null;
        }

        ReleaseMask();
    }

    private void EnsureSurface()
    {
        var surface = this.FindAncestorOfType<ClockSurface>();
        if (ReferenceEquals(surface, _surface)) return;

        if (_surface is not null)
            _surface.GlassBackdrop.TextureChanged -= OnTextureChanged;
        _surface = surface;
        if (_surface is not null)
            _surface.GlassBackdrop.TextureChanged += OnTextureChanged;
    }

    public void RefreshPlacement()
    {
        if (_active) InvalidateVisual();
    }

    private void OnTextureChanged(object? sender, EventArgs e)
    {
        if (_active) InvalidateVisual();
    }

    private void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        IsVisible = active;
        if (!active)
        {
            StopTracking();
            ReleaseMask();
        }

        InvalidateVisual();
    }

    private void StartTracking()
    {
        if (_tracking || _maskSource is null) return;
        if (_maskSource is Layoutable layoutable)
        {
            layoutable.LayoutUpdated += OnMaskSourceLayoutUpdated;
            _tracking = true;
        }
        else
        {
            _tracking = false;
        }
    }

    private void StopTracking()
    {
        if (!_tracking) return;
        if (_maskSource is Layoutable layoutable)
            layoutable.LayoutUpdated -= OnMaskSourceLayoutUpdated;
        _tracking = false;
    }

    private void OnMaskSourceLayoutUpdated(object? sender, EventArgs e) => RefreshMask(force: false);

    private void RefreshMask(bool force)
    {
        if (!_active || _maskSource is not Visual source) return;
        if (!source.IsAttachedToVisualTree()) return;

        var size = source.Bounds.Size;
        if (size.Width < 0.5 || size.Height < 0.5) return;

        var signature = BuildSignature(source, size);
        if (!force && string.Equals(signature, _signature, StringComparison.Ordinal)) return;

        var pixelSize = new PixelSize(
            Math.Max(1, (int)Math.Ceiling(size.Width)),
            Math.Max(1, (int)Math.Ceiling(size.Height)));

        RenderTargetBitmap? next = null;
        try
        {
            next = new RenderTargetBitmap(pixelSize);
            RenderTextMask(next, source);
        }
        catch
        {
            next?.Dispose();
            // 渲染失败时清空签名，下一次布局或文本变化会重试，避免文字永久不可见。
            _signature = "";
            return;
        }

        _signature = signature;
        var old = _maskBitmap;
        _maskBitmap = next;
        _maskBrush.Source = next;
        IsVisible = true;
        InvalidateVisual();
        DisposeLater(old);
    }

    private static void RenderTextMask(RenderTargetBitmap target, Visual source)
    {
        using var context = target.CreateDrawingContext();
        foreach (var text in source.GetVisualDescendants().OfType<TextBlock>())
        {
            if (!text.IsVisible) continue;

            // 毛玻璃模式下原文字会被设为透明以隐藏底色；蒙版只继承祖先的不透明度。
            var opacity = 1.0;
            for (Visual? visual = text.GetVisualParent();
                 visual is not null && !ReferenceEquals(visual, source);
                 visual = visual.GetVisualParent())
            {
                if (!visual.IsVisible)
                {
                    opacity = 0;
                    break;
                }

                opacity *= visual.Opacity;
            }

            if (opacity <= 0) continue;

            var transform = text.TransformToVisual(source);
            if (transform is not { } matrix) continue;

            var layout = text.TextLayout;
            if (layout is null) continue;

            var padding = text.Padding;
            var top = padding.Top;
            var textHeight = layout.Height;
            if (text.Bounds.Height < textHeight)
            {
                switch (text.VerticalAlignment)
                {
                    case VerticalAlignment.Center:
                        top += (text.Bounds.Height - textHeight) / 2;
                        break;
                    case VerticalAlignment.Bottom:
                        top += text.Bounds.Height - textHeight;
                        break;
                }
            }

            using (context.PushOpacity(Math.Clamp(opacity, 0, 1)))
            using (context.PushTransform(matrix))
            using (context.PushClip(new Rect(0, 0, text.Bounds.Width, text.Bounds.Height)))
            {
                layout.Draw(context, new Point(padding.Left, top));
            }
        }
    }

    private static string BuildSignature(Visual source, Size size)
    {
        var builder = new StringBuilder(128);
        var inv = CultureInfo.InvariantCulture;
        builder.Append(size.Width.ToString("0.##", inv)).Append('x')
            .Append(size.Height.ToString("0.##", inv)).Append('|');

        foreach (var text in source.GetVisualDescendants().OfType<TextBlock>())
        {
            var point = text.TranslatePoint(new Point(0, 0), source) ?? default;
            builder.Append(text.Text ?? "").Append('\u001f')
                .Append(point.X.ToString("0.##", inv)).Append(',')
                .Append(point.Y.ToString("0.##", inv)).Append(',')
                .Append(text.Bounds.Width.ToString("0.##", inv)).Append(',')
                .Append(text.Bounds.Height.ToString("0.##", inv)).Append(',')
                .Append(text.FontSize.ToString("0.##", inv)).Append(',')
                .Append(text.FontWeight).Append(',')
                .Append(text.FontFamily?.Name ?? "").Append(',')
                .Append(text.Opacity.ToString("0.##", inv)).Append(',')
                .Append(text.IsVisible ? '1' : '0').Append(',')
                .Append((text.Foreground as ISolidColorBrush)?.Color.A ?? 255).Append(';');
        }

        return builder.ToString();
    }

    private void ReleaseMask()
    {
        var old = _maskBitmap;
        _maskBitmap = null;
        _maskBrush.Source = null;
        _signature = "";
        DisposeLater(old);
    }

    private static void DisposeLater(RenderTargetBitmap? bitmap)
    {
        if (bitmap is null) return;
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                try { bitmap.Dispose(); } catch { /* 派发执行时蒙版可能已被提前释放,释放失败仅延迟回收 */ }
            }, DispatcherPriority.ContextIdle);
        }
        catch
        {
            try { bitmap.Dispose(); } catch { /* 无法投递到 UI 线程时同步释放;失败同样仅延迟回收 */ }
        }
    }

    public override void Render(DrawingContext context)
    {
        if (!_active) return;
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        if (_maskBrush.Source is null) return;

        using (context.PushClip(bounds))
        using (context.PushOpacityMask(_maskBrush, bounds))
        {
            var surface = _surface ?? this.FindAncestorOfType<ClockSurface>();
            var texture = surface?.GlassBackdrop.Texture;
            if (texture is not null && surface is not null)
            {
                var transform = this.TransformToVisual(surface);
                if (transform is { } matrix && matrix.TryInvert(out var inverse))
                {
                    using (context.PushTransform(inverse))
                    {
                        context.DrawImage(texture,
                            new Rect(0, 0, Math.Max(1, surface.Bounds.Width), Math.Max(1, surface.Bounds.Height)));
                    }
                }
            }

            if (_brightness > 0.01)
            {
                var alpha = (byte)Math.Round(Math.Clamp(_brightness / 100.0, 0, 1) * 255);
                if (_brightnessBrush is null || _brightnessAlpha != alpha)
                {
                    _brightnessAlpha = alpha;
                    _brightnessBrush = new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255));
                }

                context.DrawRectangle(_brightnessBrush, null, bounds);
            }

            context.DrawRectangle(GetSheenBrush(bounds.Width, bounds.Height), null, bounds);

            if (_overlayOpacity > 0.001 && _overlayColor.A > 0)
            {
                var alpha = (byte)Math.Round(
                    Math.Clamp(_overlayOpacity * (_overlayColor.A / 255.0), 0, 1) * 255);
                if (alpha > 0)
                {
                    if (_overlayBrush is null || _overlayAlpha != alpha || _overlayBrushColor != _overlayColor)
                    {
                        _overlayAlpha = alpha;
                        _overlayBrushColor = _overlayColor;
                        _overlayBrush = new SolidColorBrush(
                            Color.FromArgb(alpha, _overlayColor.R, _overlayColor.G, _overlayColor.B));
                    }

                    context.DrawRectangle(_overlayBrush, null, bounds);
                }
            }
        }
    }

    private LinearGradientBrush GetSheenBrush(double width, double height)
    {
        if (Math.Abs(width - _sheenWidth) < 0.5
            && Math.Abs(height - _sheenHeight) < 0.5
            && _sheenBrush is not null)
        {
            return _sheenBrush;
        }

        const double angle = 145 * Math.PI / 180;
        var dx = Math.Sin(angle);
        var dy = -Math.Cos(angle);
        var length = Math.Abs(width * dx) + Math.Abs(height * dy);
        var start = new Point(width / 2 - dx * length / 2, height / 2 - dy * length / 2);
        var end = new Point(width / 2 + dx * length / 2, height / 2 + dy * length / 2);

        _sheenWidth = width;
        _sheenHeight = height;
        _sheenBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(start.X, start.Y, RelativeUnit.Absolute),
            EndPoint = new RelativePoint(end.X, end.Y, RelativeUnit.Absolute),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(82, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(18, 255, 255, 255), 0.45),
                new GradientStop(Color.FromArgb(56, 255, 255, 255), 1),
            },
        };
        return _sheenBrush;
    }
}
