using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using ClassIsland.Core;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.ViewModels;

namespace LargeScreenClockRevived.Views;

public sealed class VolumeSegmentBorder : Border
{
    public static readonly StyledProperty<double> WeightProperty =
        AvaloniaProperty.Register<VolumeSegmentBorder, double>(nameof(Weight), 1.0);

    private static readonly Easing WidthEasing = new SplineEasing(0.2, 0.9, 0.3, 1);

    public VolumeSegmentBorder()
    {
        Transitions = new Transitions
        {

            new BrushTransition
            {
                Property = BackgroundProperty,
                Duration = TimeSpan.FromMilliseconds(350),
            },
            new DoubleTransition
            {
                Property = WeightProperty,
                Duration = TimeSpan.FromMilliseconds(350),
                Easing = WidthEasing,
            },
        };
    }

    public double Weight
    {
        get => GetValue(WeightProperty);
        set => SetValue(WeightProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WeightProperty && Parent is Layoutable panel)
            panel.InvalidateMeasure();
    }
}

public sealed class VolumeSegmentPanel : Panel
{
    private const double SegmentGap = 4;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height;
        if (Children.Count == 0) return new Size(width, height);

        var total = TotalWeight();
        var usable = UsableWidth(width);
        foreach (var child in Children)
            child.Measure(new Size(Math.Max(0, usable * WeightOf(child) / total), height));

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var total = TotalWeight();
        var usable = UsableWidth(finalSize.Width);
        var used = 0.0;
        for (var i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            var childWidth = usable * WeightOf(child) / total;

            if (i == Children.Count - 1) childWidth = Math.Max(0, usable - used);
            var x = used + SegmentGap * i;
            child.Arrange(new Rect(x, 0, Math.Max(0, childWidth), finalSize.Height));
            used += childWidth;
        }
        return finalSize;
    }

    private double UsableWidth(double width)
        => Math.Max(0, width - SegmentGap * Math.Max(0, Children.Count - 1));

    private double TotalWeight()
    {
        var total = 0.0;
        foreach (var child in Children) total += WeightOf(child);
        return total > 0 ? total : Math.Max(1, Children.Count);
    }

    private static double WeightOf(Control child)
        => child is VolumeSegmentBorder segment ? Math.Max(0.01, segment.Weight) : 1.0;
}
