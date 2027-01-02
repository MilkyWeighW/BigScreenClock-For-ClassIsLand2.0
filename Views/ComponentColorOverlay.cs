using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace LargeScreenClockRevived.Views;

/// <summary>
/// 颜色附加覆盖层：按组件内容的透明度生成蒙版，再把指定颜色以指定不透明度叠在内容上。
/// </summary>
public sealed class ComponentColorOverlay : Control
{
    private readonly ImageBrush _maskBrush = new() { Stretch = Stretch.Fill };
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };

    private Visual? _source;
    private RenderTargetBitmap? _maskBitmap;
    private bool _active;
    private bool _tracking;
    private string _signature = "";
    private Color _color = Colors.White;
    private double _opacity;
    private SolidColorBrush? _fillBrush;
    private byte _fillAlpha;
    private Color _fillColor;

    public ComponentColorOverlay()
    {
        IsHitTestVisible = false;
        IsVisible = false;
        ClipToBounds = true;
        _pollTimer.Tick += (_, _) => RefreshMask(force: false);
    }

    public void Configure(Visual? source, bool active, Color color, double opacityPercent)
    {
        var sourceChanged = !ReferenceEquals(_source, source);
        if (sourceChanged)
        {
            StopTracking();
            _source = source;
            _signature = "";
            ReleaseMask();
        }

        var normalizedOpacity = active
            ? Math.Clamp(opacityPercent / 100.0, 0, 1)
            : 0;
        var changed = _color != color || Math.Abs(_opacity - normalizedOpacity) > 0.001;
        _color = color;
        _opacity = normalizedOpacity;

        var wantActive = active && source is not null && _opacity > 0.001;
        if (!wantActive)
        {
            SetActive(false);
            if (changed) InvalidateVisual();
            return;
        }

        SetActive(true);
        StartTracking();
        RefreshMask(force: sourceChanged);
        if (changed) InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_active && _source is not null)
        {
            StartTracking();
            RefreshMask(force: true);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopTracking();
        ReleaseMask();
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
        if (_source is Layoutable layoutable)
        {
            if (!_tracking)
            {
                layoutable.LayoutUpdated += OnSourceLayoutUpdated;
                _tracking = true;
            }
        }

        if (!_pollTimer.IsEnabled) _pollTimer.Start();
    }

    private void StopTracking()
    {
        if (_tracking && _source is Layoutable layoutable)
            layoutable.LayoutUpdated -= OnSourceLayoutUpdated;
        _tracking = false;
        if (_pollTimer.IsEnabled) _pollTimer.Stop();
    }

    private void OnSourceLayoutUpdated(object? sender, EventArgs e) => RefreshMask(force: false);

    private void RefreshMask(bool force)
    {
        if (!_active || _source is not Visual source) return;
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
            next.Render(source);
        }
        catch
        {
            next?.Dispose();
            _signature = "";
            return;
        }

        _signature = signature;
        var old = _maskBitmap;
        _maskBitmap = next;
        _maskBrush.Source = next;
        InvalidateVisual();
        DisposeLater(old);
    }

    private static string BuildSignature(Visual source, Size size)
    {
        var builder = new StringBuilder(128);
        var inv = CultureInfo.InvariantCulture;
        builder.Append(size.Width.ToString("0.##", inv)).Append('x')
            .Append(size.Height.ToString("0.##", inv)).Append('|');

        foreach (var visual in source.GetVisualDescendants())
        {
            var point = visual.TranslatePoint(default, source) ?? default;
            builder.Append(visual.GetType().Name).Append(',')
                .Append(visual.IsVisible ? '1' : '0').Append(',')
                .Append(visual.Opacity.ToString("0.##", inv)).Append(',')
                .Append(point.X.ToString("0.##", inv)).Append(',')
                .Append(point.Y.ToString("0.##", inv)).Append(',')
                .Append(visual.Bounds.Width.ToString("0.##", inv)).Append(',')
                .Append(visual.Bounds.Height.ToString("0.##", inv)).Append(',');
            if (visual is TextBlock text)
                builder.Append(text.Text ?? "");
            else if (visual is Image image)
                builder.Append(image.Source?.GetHashCode() ?? 0);
            builder.Append(';');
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
        if (!_active || _opacity <= 0.001 || _maskBrush.Source is null) return;

        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        var alpha = (byte)Math.Round(Math.Clamp(_opacity * (_color.A / 255.0), 0, 1) * 255);
        if (alpha == 0) return;

        if (_fillBrush is null || _fillAlpha != alpha || _fillColor != _color)
        {
            _fillAlpha = alpha;
            _fillColor = _color;
            _fillBrush = new SolidColorBrush(Color.FromArgb(alpha, _color.R, _color.G, _color.B));
        }

        using (context.PushClip(bounds))
        using (context.PushOpacityMask(_maskBrush, bounds))
        {
            context.DrawRectangle(_fillBrush, null, bounds);
        }
    }
}
