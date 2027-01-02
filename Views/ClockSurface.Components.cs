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

public partial class ClockSurface
{
    public void ReleaseHiddenResources()
    {
        if (IsPreview) return;
        BackLayer.ReleaseBitmaps();
        ReleaseAllStickerBitmaps();
    }

    private void ApplyComponentVisibility()
    {
        var settings = Settings;
        var vm = DataContext as FullScreenClockViewModel;

        void Set(ComponentHost host, Func<FullScreenClockViewModel, bool>? condition)
        {
            var enabled = settings is null || settings.GetComponentLayout(host.ComponentId).Enabled;
            var wanted = condition is null || (vm is not null && condition(vm));
            host.IsVisible = enabled && wanted;
        }

        Set(HourHost, null);
        Set(MinuteHost, null);
        Set(SecondHost, null);
        Set(MillisecondHost, null);
        UpdateClockSeparators();

        Set(DateHost, null);
        Set(CounterHost, v => v.NoisyDisplaySegments.Count > 0
                             || v.IsRecordingVisible
                             || (IsPreview && (Settings?.ShowNoisyCounter ?? false)));

        Set(WeatherHost, v => v.ShowWeatherRow);
        Set(RainHost, v => v.ShowRainReminder);
        Set(TextHost, v => v.ShowTextRow);
        Set(AlertDetailHost, v => v.HasExpandedAlert);
        Set(EarthquakeHost, v => v.ShowEarthquakeAlert);

        Set(VolumeHost, null);
        Set(WeekCoursesHost, v => !string.IsNullOrWhiteSpace(v.WeekCoursesText));

        SetStickerVisibility();
        SetCustomTextVisibility();
    }

    private readonly List<VolumeSegmentItem> _volumeSegmentItems = new();

    private readonly List<IDisposable> _volumeBindings = new();

    private void SyncVolumeSegments()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;

        var segments = vm.VolumeSegments;
        if (_volumeSegmentItems.Count == segments.Count)
        {
            var same = true;
            for (var i = 0; i < segments.Count; i++)
            {
                if (ReferenceEquals(_volumeSegmentItems[i], segments[i])) continue;
                same = false;
                break;
            }
            if (same) return;
        }

        DisposeVolumeSegmentBindings();
        VolumeSegmentBar.Children.Clear();

        foreach (var segment in segments)
        {

            var border = new VolumeSegmentBorder();
            _volumeBindings.Add(border.Bind(VolumeSegmentBorder.WeightProperty,
                new Binding(nameof(VolumeSegmentItem.Weight)) { Source = segment }));
            _volumeBindings.Add(border.Bind(Border.BackgroundProperty,
                new Binding(nameof(VolumeSegmentItem.Fill)) { Source = segment }));
            _volumeBindings.Add(border.Bind(Border.CornerRadiusProperty,
                new Binding(nameof(VolumeSegmentItem.CornerRadius)) { Source = segment }));

            _volumeSegmentItems.Add(segment);
            VolumeSegmentBar.Children.Add(border);
        }
    }

    private void DisposeVolumeSegmentBindings()
    {
        foreach (var binding in _volumeBindings) binding.Dispose();
        _volumeBindings.Clear();
        _volumeSegmentItems.Clear();
        VolumeSegmentBar.Children.Clear();
    }

    private sealed class CustomTextVisual
    {
        public required ComponentHost Host { get; init; }
        public required string ComponentId { get; init; }
    }

    private readonly Dictionary<string, CustomTextVisual> _customTextHosts = new(StringComparer.Ordinal);

    private readonly List<IDisposable> _customTextBindings = new();

    private void OnCustomTextItemsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        SyncCustomTextHosts();
        ApplyComponentVisibility();
    }

    private void SyncCustomTextHosts()
    {
        ClearCustomTextHosts();
        if (DataContext is not FullScreenClockViewModel vm) return;

        foreach (var item in vm.CustomTextItems)
        {
            var host = new ComponentHost
            {
                ComponentId = item.ComponentId,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            var text = new TextBlock
            {
                FontSize = 20,
                FontWeight = FontWeight.SemiBold,
            };
            _customTextBindings.Add(text.Bind(TextBlock.TextProperty,
                new Binding(nameof(CustomTextItem.Text)) { Source = item }));
            _customTextBindings.Add(text.Bind(TextBlock.ForegroundProperty,
                new Binding(nameof(CustomTextItem.Brush)) { Source = item }));
            _customTextBindings.Add(text.Bind(TextBlock.TextAlignmentProperty,
                new Binding(nameof(CustomTextItem.Alignment)) { Source = item }));
            _customTextBindings.Add(text.Bind(TextBlock.TextWrappingProperty,
                new Binding(nameof(CustomTextItem.Wrapping)) { Source = item }));
            _customTextBindings.Add(text.Bind(TextBlock.MaxWidthProperty,
                new Binding(nameof(CustomTextItem.MaxWidth)) { Source = item }));
            _customTextBindings.Add(text.Bind(TextBlock.MinWidthProperty,
                new Binding(nameof(CustomTextItem.MinWidth)) { Source = item }));
            host.Content = text;
            CustomTextLayer.Children.Add(host);
            _customTextHosts[item.ComponentId] = new CustomTextVisual
            {
                Host = host,
                ComponentId = item.ComponentId,
            };
        }

        SetCustomTextVisibility();
    }

    private void ClearCustomTextHosts()
    {
        foreach (var binding in _customTextBindings) binding.Dispose();
        _customTextBindings.Clear();
        _customTextHosts.Clear();
        CustomTextLayer?.Children.Clear();
    }

    private void SetCustomTextVisibility()
    {
        var settings = Settings;
        foreach (var visual in _customTextHosts.Values)
        {
            var enabled = settings is null || settings.GetComponentLayout(visual.ComponentId).Enabled;
            visual.Host.IsVisible = enabled;
        }
    }

    private sealed class StickerVisual
    {
        public required ComponentHost Host { get; init; }
        public required Image Image { get; init; }
        public required string ComponentId { get; init; }
        public string? Path { get; set; }
        public bool Available { get; set; }
    }

    private readonly Dictionary<string, StickerVisual> _stickers = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Bitmap> _stickerBitmaps = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<ImageInstance> _hookedStickers = new();

    private static Stretch ToStretch(int value) => value switch
    {
        1 => Stretch.UniformToFill,
        2 => Stretch.Fill,
        _ => Stretch.Uniform,
    };

    private List<(string ComponentId, string? Path, int Stretch)> ResolveStickerSources()
    {
        var sources = new List<(string, string?, int)>();
        if (Settings is not { } settings) return sources;

        foreach (var instance in settings.ImageInstances)
            sources.Add((instance.ComponentId, ComponentImageStore.ResolvePath(instance.File), instance.Stretch));

        return sources;
    }

    private void SyncStickerHosts()
    {

        HookStickerInstances();

        var sources = ResolveStickerSources();
        var wanted = new HashSet<string>(sources.Select(s => s.ComponentId), StringComparer.Ordinal);

        foreach (var id in _stickers.Keys.Where(id => !wanted.Contains(id)).ToList())
        {
            var removed = _stickers[id];
            StickerLayer.Children.Remove(removed.Host);
            removed.Image.Source = null;
            _stickers.Remove(id);
        }

        foreach (var source in sources)
        {
            if (!_stickers.TryGetValue(source.ComponentId, out var visual))
            {

                var host = new ComponentHost
                {
                    ComponentId = source.ComponentId,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,

                    Margin = new Thickness(0, 0, 40, 0),
                    IsHitTestVisible = false,
                };
                var image = new Image
                {
                    Stretch = ToStretch(source.Stretch),
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                };
                host.Content = image;
                StickerLayer.Children.Add(host);
                visual = new StickerVisual { Host = host, Image = image, ComponentId = source.ComponentId };
                _stickers[source.ComponentId] = visual;
            }

            visual.Image.Stretch = ToStretch(source.Stretch);
            visual.Path = source.Path;

            var bitmap = GetStickerBitmap(source.Path);
            visual.Available = bitmap is not null;
            if (!ReferenceEquals(visual.Image.Source, bitmap)) visual.Image.Source = bitmap;

            ApplyStickerSize(visual);
        }

        ReleaseUnusedStickerBitmaps();
        SetStickerVisibility();
    }

    private void HookStickerInstances()
    {
        if (Settings is not { } settings) return;

        var current = new HashSet<ImageInstance>(settings.ImageInstances);

        foreach (var instance in _hookedStickers.Where(i => !current.Contains(i)).ToList())
        {
            instance.PropertyChanged -= OnStickerInstancePropertyChanged;
            _hookedStickers.Remove(instance);
        }

        foreach (var instance in current.Where(i => !_hookedStickers.Contains(i)))
        {
            instance.PropertyChanged += OnStickerInstancePropertyChanged;
            _hookedStickers.Add(instance);
        }
    }

    private void UnhookStickerInstances()
    {
        foreach (var instance in _hookedStickers)
            instance.PropertyChanged -= OnStickerInstancePropertyChanged;
        _hookedStickers.Clear();
    }

    private void OnStickerInstancePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ImageInstance.File)
            or nameof(ImageInstance.Stretch)
            or null
            or "")
        {
            SyncStickerHosts();
        }
    }

    private Bitmap? GetStickerBitmap(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (_stickerBitmaps.TryGetValue(path, out var cached)) return cached;

        try
        {

            using var stream = File.OpenRead(path);
            var sourceSize = ImageHeader.ReadSize(stream);
            stream.Position = 0;

            var maxWidth = Math.Max(256, (int)Math.Round(Bounds.Width > 0 ? Bounds.Width : 1920));
            var bitmap = sourceSize is { } size && size.Width > maxWidth
                ? Bitmap.DecodeToWidth(stream, maxWidth, BitmapInterpolationMode.HighQuality)
                : new Bitmap(stream);

            _stickerBitmaps[path] = bitmap;
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private void ReleaseUnusedStickerBitmaps()
    {
        if (_stickerBitmaps.Count == 0) return;

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var visual in _stickers.Values)
        {
            if (!string.IsNullOrWhiteSpace(visual.Path)) used.Add(visual.Path);
        }

        var released = new List<Bitmap>();
        foreach (var path in _stickerBitmaps.Keys.Where(path => !used.Contains(path)).ToList())
        {
            if (_stickerBitmaps.Remove(path, out var bitmap) && bitmap is not null)
                released.Add(bitmap);
        }

        foreach (var bitmap in released)
            DisposeBitmapWhenDetached(bitmap);
    }

    private void ReleaseAllStickerBitmaps()
    {

        foreach (var visual in _stickers.Values)
            visual.Image.Source = null;

        if (_stickerBitmaps.Count == 0) return;

        var bitmaps = _stickerBitmaps.Values.ToList();
        _stickerBitmaps.Clear();

        foreach (var bitmap in bitmaps)
            DisposeBitmapWhenDetached(bitmap);
    }

    private void DisposeBitmapWhenDetached(Bitmap? bitmap)
    {
        if (bitmap is null) return;

        Dispatcher.UIThread.Post(() =>
        {
            foreach (var visual in _stickers.Values)
            {
                if (ReferenceEquals(visual.Image.Source, bitmap))
                    return;
            }

            try { bitmap.Dispose(); } catch { /* 位图可能已被重复释放，再次 Dispose 抛出的异常无需处理，内存最终由 GC 回收 */ }
        }, DispatcherPriority.Background);
    }

    private void ApplyStickerSize(StickerVisual visual)
    {
        if (visual.Image.Source is not Bitmap bitmap) return;
        if (bitmap.PixelSize is not { Width: > 0, Height: > 0 } pixel) return;
        if (Bounds.Width <= 0) return;

        var baseWidth = Math.Max(80, Bounds.Width * 0.30);
        var width = baseWidth;
        var height = baseWidth * pixel.Height / pixel.Width;
        var maxHeight = Bounds.Height * 0.60;
        if (height > maxHeight)
        {
            height = maxHeight;
            width = height * pixel.Width / pixel.Height;
        }

        if (Math.Abs(visual.Image.Width - width) > 0.5) visual.Image.Width = width;
        if (Math.Abs(visual.Image.Height - height) > 0.5) visual.Image.Height = height;
    }

    private void SetStickerVisibility()
    {
        var settings = Settings;
        foreach (var visual in _stickers.Values)
        {
            var enabled = settings is null || settings.GetComponentLayout(visual.ComponentId).Enabled;
            visual.Host.IsVisible = enabled && visual.Available;
        }
    }

    private void ApplyComponentOrder()
    {
        if (Settings is not { } settings) return;

        var ordered = new[] { WeatherHost, RainHost, TextHost }
            .OrderBy(h => EffectiveOrder(settings, h.ComponentId))
            .ToArray();

        var flow = TopMergeFlow.Children;
        for (var target = 0; target < ordered.Length; target++)
        {
            var current = flow.IndexOf(ordered[target]);
            if (current != target) flow.Move(current, target);
        }

        ApplyBodyPositions();
    }

    private static int EffectiveOrder(PluginSettings settings, string componentId)
    {
        if (settings.GetComponentLayout(componentId).Order is { } order) return order;

        var all = ComponentCatalog.All;
        for (var i = 0; i < all.Count; i++)
            if (string.Equals(all[i].Id, componentId, StringComparison.Ordinal))
                return i;
        return int.MaxValue;
    }

    private void UpdatePreviewPlaceholders()
    {
        var vm = DataContext as FullScreenClockViewModel;
        var preview = IsPreview && vm is not null;

        var counterOn = Settings?.ShowNoisyCounter ?? true;
        PreviewCounterPlaceholder.IsVisible = preview && counterOn && vm!.NoisyDisplaySegments.Count == 0;
        PreviewRecordingPlaceholder.IsVisible = preview && vm!.ShowDecibelMeter && !vm.IsRecordingVisible;
    }
}
