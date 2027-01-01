#if DEBUG
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Views;

internal sealed class DebugComponentOutlineLayer : Canvas
{
    private static readonly IBrush OutlineBrush = new SolidColorBrush(Color.Parse("#FFFFFFFF"));
    private static readonly IBrush LabelBackground = new SolidColorBrush(Color.Parse("#B3000000"));
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.Parse("#FFFFFFFF"));

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly Dictionary<ComponentHost, OutlineVisual> _visuals = new();
    private ClockSurface? _surface;
    private bool _localEnabled;

    public DebugComponentOutlineLayer()
    {
        IsHitTestVisible = false;
        ClipToBounds = false;
        ZIndex = 10000;
        _timer.Tick += (_, _) => Refresh();
    }

    public void Attach(ClockSurface surface)
    {
        _surface = surface;
        SyncVisibility();
    }

    public void Detach()
    {
        _timer.Stop();
        _surface = null;
        ClearVisuals();
    }

    public void SyncVisibility()
    {
        if (_surface is null) return;

        var settings = _surface.Settings;
        var enabled = !_surface.IsPreview &&
                      (settings?.DebugShowComponentOutlines ?? _localEnabled);
        IsVisible = enabled;

        if (!enabled)
        {
            _timer.Stop();
            ClearVisuals();
            return;
        }

        Refresh();
        if (!_timer.IsEnabled) _timer.Start();
    }

    public void Toggle()
    {
        if (_surface?.Settings is { } settings)
            settings.DebugShowComponentOutlines = !settings.DebugShowComponentOutlines;
        else
            _localEnabled = !_localEnabled;

        SyncVisibility();
    }

    private void Refresh()
    {
        if (_surface is null || !IsVisible) return;

        var present = new HashSet<ComponentHost>();
        foreach (var host in _surface.GetVisualDescendants().OfType<ComponentHost>())
        {
            if (UpdateHost(host)) present.Add(host);
        }

        foreach (var host in _visuals.Keys.Where(host => !present.Contains(host)).ToList())
        {
            Children.Remove(_visuals[host].Root);
            _visuals.Remove(host);
        }
    }

    private bool UpdateHost(ComponentHost host)
    {
        if (!host.IsEffectivelyVisible || host.Bounds.Width <= 0 || host.Bounds.Height <= 0)
            return false;

        var topLeft = host.TranslatePoint(default, this);
        var bottomRight = host.TranslatePoint(new Point(host.Bounds.Width, host.Bounds.Height), this);
        if (topLeft is not { } p1 || bottomRight is not { } p2) return false;

        var width = Math.Abs(p2.X - p1.X);
        var height = Math.Abs(p2.Y - p1.Y);
        if (width < 1 || height < 1) return false;

        if (!_visuals.TryGetValue(host, out var visual))
        {
            visual = CreateVisual();
            _visuals[host] = visual;
            Children.Add(visual.Root);
        }

        SetLeft(visual.Root, Math.Min(p1.X, p2.X));
        SetTop(visual.Root, Math.Min(p1.Y, p2.Y));
        visual.Root.Width = width;
        visual.Root.Height = height;
        visual.Label.Text = $"{ResolveName(host)}  {width:0}×{height:0}";
        return true;
    }

    private void ClearVisuals()
    {
        Children.Clear();
        _visuals.Clear();
    }

    private string ResolveName(ComponentHost host)
    {
        if (ComponentIds.TryGetImageInstanceId(host.ComponentId, out var instanceId) &&
            _surface?.Settings is { } settings)
        {
            for (var i = 0; i < settings.ImageInstances.Count; i++)
                if (string.Equals(settings.ImageInstances[i].Id, instanceId, StringComparison.Ordinal))
                {
                    var custom = settings.ImageInstances[i].Name;
                    return string.IsNullOrWhiteSpace(custom) ? $"贴纸 {i + 1}" : custom.Trim();
                }
        }

        if (ComponentIds.TryGetTextInstanceId(host.ComponentId, out var textInstanceId) &&
            _surface?.Settings is { } textSettings)
        {
            for (var i = 0; i < textSettings.TextInstances.Count; i++)
                if (string.Equals(textSettings.TextInstances[i].Id, textInstanceId, StringComparison.Ordinal))
                {
                    var custom = textSettings.TextInstances[i].Name;
                    return string.IsNullOrWhiteSpace(custom) ? $"自定义文本 {i + 1}" : custom.Trim();
                }
        }

        return ComponentCatalog.Find(host.ComponentId)?.Name ?? host.ComponentId;
    }

    private static OutlineVisual CreateVisual()
    {
        var box = new Border
        {
            BorderBrush = OutlineBrush,
            BorderThickness = new Thickness(1.5),
            IsHitTestVisible = false,
        };
        var label = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = LabelBrush,
            TextWrapping = TextWrapping.NoWrap,
            IsHitTestVisible = false,
        };
        var tag = new Border
        {
            Child = label,
            Background = LabelBackground,
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        var root = new Panel { IsHitTestVisible = false };
        root.Children.Add(box);
        root.Children.Add(tag);
        return new OutlineVisual(root, label);
    }

    private sealed record OutlineVisual(Panel Root, TextBlock Label);
}
#endif
