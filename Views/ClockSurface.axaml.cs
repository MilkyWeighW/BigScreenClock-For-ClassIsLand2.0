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

public partial class ClockSurface : UserControl
{

    private static readonly FontFamily DefaultFontFamily = FontFamily.Parse("Microsoft YaHei,SimHei,sans-serif");

    public static readonly StyledProperty<bool> IsPreviewProperty =
            AvaloniaProperty.Register<ClockSurface, bool>(nameof(IsPreview));

    public bool IsPreview
    {
        get => GetValue(IsPreviewProperty);
        set => SetValue(IsPreviewProperty, value);
    }

    public static readonly StyledProperty<double> SurfaceDesignWidthProperty =
            AvaloniaProperty.Register<ClockSurface, double>(nameof(SurfaceDesignWidth), 1920d);

    public double SurfaceDesignWidth
    {
        get => GetValue(SurfaceDesignWidthProperty);
        set => SetValue(SurfaceDesignWidthProperty, value);
    }

    public static readonly StyledProperty<double> SurfaceDesignHeightProperty =
            AvaloniaProperty.Register<ClockSurface, double>(nameof(SurfaceDesignHeight), 1080d);

    public double SurfaceDesignHeight
    {
        get => GetValue(SurfaceDesignHeightProperty);
        set => SetValue(SurfaceDesignHeightProperty, value);
    }

    private double _animationProgress = 1;

    public Control ContentLayerRoot => ContentLayer;

    public double AnimationProgress => _animationProgress;

    public new BackgroundLayer Background => BackLayer;

    internal GlassBackdropProvider GlassBackdrop { get; }

    internal PluginSettings? Settings => (DataContext as FullScreenClockViewModel)?.Settings;

    public CornerRadius BackdropCornerRadius
    {
        get => BackLayer.CornerRadius;
        set => BackLayer.CornerRadius = value;
    }

    public ClockSurface()
    {
        InitializeComponent();

        GlassBackdrop = new GlassBackdropProvider(BackLayer);
        BackLayer.DisplayStateChanged += (_, _) => UpdateGlassBackdrop();

        SizeChanged += (_, _) =>
        {
            UpdateSizeDependentLayout();
            UpdateGlassBackdrop();
        };
        DataContextChanged += (_, _) =>
        {
            UnhookSignals();
            BackLayer.Coordinator = (DataContext as FullScreenClockViewModel)?.BackgroundCoordinator;
            UpdateSizeDependentLayout();
            SetupBackdrop();
            UpdatePreviewPlaceholders();
            SyncVolumeSegments();
            SyncStickerHosts();
            SyncCustomTextHosts();
            ApplyComponentVisibility();
            ApplyComponentOrder();
            HookSignals();
            UpdateGlassBackdrop();
        };

        EarthquakeAlertBlock.RenderTransformOrigin = RelativePoint.Center;
        EarthquakeAlertLayer.PropertyChanged += OnEarthquakeAlertPropertyChanged;

        BodyArea.SizeChanged += (_, _) => ApplyBodyPositions();

        ClockStrip.SizeChanged += (_, _) => ApplyBodyPositions();
        VolumePanel.SizeChanged += (_, _) => ApplyBodyPositions();
        VolumeHost.SizeChanged += (_, _) => ApplyBodyPositions();
        Loaded += (_, _) => ApplyBodyPositions();
        Loaded += (_, _) => UpdatePreviewPlaceholders();
        Loaded += (_, _) =>
        {

            SyncStickerHosts();
            SyncCustomTextHosts();
            SyncVolumeSegments();
            ApplyComponentVisibility();
            ApplyComponentOrder();
        };

#if DEBUG
        AttachDebugOutlines();
#endif
    }

#if DEBUG
    private DebugComponentOutlineLayer? _debugOutlines;

    private void AttachDebugOutlines()
    {
        if (Content is not Grid root) return;
        _debugOutlines = new DebugComponentOutlineLayer();
        Grid.SetRowSpan(_debugOutlines, 2);
        root.Children.Add(_debugOutlines);
        _debugOutlines.Attach(this);
    }

    public void ToggleDebugOutlines() => _debugOutlines?.Toggle();
#endif

    private PluginSettings? _hookedSettings;
    private FullScreenClockViewModel? _hookedVm;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        HookSignals();
        UpdateGlassBackdrop();
#if DEBUG
        _debugOutlines?.Attach(this);
#endif
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        UnhookSignals();
        GlassBackdrop.Clear();
#if DEBUG
        _debugOutlines?.Detach();
#endif
    }

    private void ApplyGlobalFont() => FontFamily = ResolveGlobalFont();

    private FontFamily ResolveGlobalFont()
    {
        var fallback = ResolveCiFont();
        var custom = Settings?.GlobalFontFamily;
        return string.IsNullOrWhiteSpace(custom)
            ? fallback
            : FontNameMatcher.Resolve(custom, fallback);
    }

    private static FontFamily ResolveCiFont()
    {
        try
        {
            if (AppBase.Current?.MainWindow is { } main && main.FontFamily is { } ciFont)
                return ciFont;
        }
        catch
        {
            /* ClassIsland 主窗口可能尚未创建或暂不可访问，取不到 CI 字体时走下方主题资源与默认字体回退 */
        }

        foreach (var key in new object[] { "ContentControlThemeFontFamily", "ThemeFontFamily", "AppFontFamily", "DefaultFontFamily" })
        {
            try
            {
                if (Application.Current is { } app && app.TryGetResource(key, null, out var value)
                    && value is FontFamily family)
                    return family;
            }
            catch { /* 该资源键不存在或类型不匹配，继续尝试下一个候选键，最终回退默认字体 */ }
        }

        return DefaultFontFamily;
    }

    private void HookSignals()
    {
        ApplyGlobalFont();

        if (!ReferenceEquals(_hookedSettings, Settings) && Settings is { } settings)
        {
            if (_hookedSettings is not null)
                _hookedSettings.PropertyChanged -= OnPluginSettingsChanged;
            settings.PropertyChanged += OnPluginSettingsChanged;
            _hookedSettings = settings;
        }

        if (_hookedVm is null && DataContext is FullScreenClockViewModel vm)
        {
            vm.PropertyChanged += OnClockViewModelPropertyChanged;
            vm.NoisyDisplaySegments.CollectionChanged += OnNoisySegmentsChanged;
            vm.CustomTextItems.CollectionChanged += OnCustomTextItemsChanged;
            _hookedVm = vm;
        }
    }

    private void UnhookSignals()
    {
        if (_hookedSettings is not null)
            _hookedSettings.PropertyChanged -= OnPluginSettingsChanged;
        _hookedSettings = null;

        if (_hookedVm is { } vm)
        {
            vm.PropertyChanged -= OnClockViewModelPropertyChanged;
            vm.NoisyDisplaySegments.CollectionChanged -= OnNoisySegmentsChanged;
            vm.CustomTextItems.CollectionChanged -= OnCustomTextItemsChanged;
        }
        _hookedVm = null;

        UnhookStickerInstances();
        ReleaseAllStickerBitmaps();

        ClearCustomTextHosts();
        DisposeVolumeSegmentBindings();
    }

    private void OnNoisySegmentsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        ApplyComponentVisibility();
        UpdatePreviewPlaceholders();
    }

    private void OnPluginSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            ApplyGlobalFont();
            SyncStickerHosts();
            ApplyComponentVisibility();
            ApplyComponentOrder();
            UpdatePreviewPlaceholders();
            ApplyButtonHalo();
            ApplyBackdrop();
            return;
        }

#if DEBUG
        if (e.PropertyName is nameof(PluginSettings.DebugShowComponentOutlines))
        {
            _debugOutlines?.SyncVisibility();
            return;
        }
#endif

        if (e.PropertyName is nameof(PluginSettings.GlobalFontFamily))
        {
            ApplyGlobalFont();
            return;
        }

        if (e.PropertyName is nameof(PluginSettings.ImageInstances)
            or nameof(PluginSettings.TextInstances))
        {
            if (e.PropertyName is nameof(PluginSettings.ImageInstances)) SyncStickerHosts();
            if (e.PropertyName is nameof(PluginSettings.TextInstances)) SyncCustomTextHosts();
            ApplyComponentVisibility();
            return;
        }

        if (e.PropertyName is nameof(PluginSettings.ComponentLayouts))
        {
            ApplyComponentVisibility();

            ApplyComponentOrder();
            UpdateGlassBackdrop();
            return;
        }

        if (e.PropertyName is nameof(PluginSettings.ClockPositionPercent)
                    or nameof(PluginSettings.VolumePositionPercent)
                    or nameof(PluginSettings.ShowDecibelMeter))
        {
            ApplyBodyPositions();
            UpdatePreviewPlaceholders();
            return;
        }

        if (e.PropertyName is nameof(PluginSettings.ShowNoisyCounter))
        {
            UpdatePreviewPlaceholders();
            return;
        }

        OnBackdropSettingsChanged(sender, e);
    }

    private bool _backdropBound;

    private void SetupBackdrop()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;

        if (!_backdropBound)
        {
            _backdropBound = true;

            HookSignals();
        }

        ApplyButtonHalo();
        ApplyBackdrop();
    }

    public void ReleaseHiddenResources()
    {
        if (IsPreview) return;
        BackLayer.ReleaseBitmaps();
        ReleaseAllStickerBitmaps();
    }

    public async Task PrepareForFadeInAsync()
    {
        if (IsPreview) return;

        // 第一帧：背景图 a 已经按刚好铺满背景的比例就位且可见，
        // 时钟层只靠透明度 0% 隐藏，不出现黑屏或黑边。
        Opacity = 1;
        SyncStickerHosts();
        SetAnimationProgress(0);

        if (Settings is { } settings)
            await BackLayer.PrepareForFadeInAsync(settings);

        UpdateGlassBackdrop();
        if (HasActiveGlass())
            await GlassBackdrop.WaitForReadyAsync(TimeSpan.FromMilliseconds(150));

        if (IsPreview) return;
        SetAnimationProgress(0);
    }

    /// <summary>
    /// 入场/退场统一进度：0 = 时钟层完全透明、背景缩放到刚好铺满；1 = 时钟层完全显示、背景达到配置比例。
    /// </summary>
    public void SetAnimationProgress(double progress)
    {
        var clamped = Math.Clamp(progress, 0, 1);
        _animationProgress = clamped;
        ContentLayer.Opacity = clamped;
        EarthquakeAlertLayer.Opacity = clamped;
        BackLayer.SetIntroProgress(clamped);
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

    private void OnClockViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {

        if (e.PropertyName is nameof(FullScreenClockViewModel.ShowWeatherRow)
                    or nameof(FullScreenClockViewModel.ShowRainReminder)
                    or nameof(FullScreenClockViewModel.ShowTextRow)
                    or nameof(FullScreenClockViewModel.HasExpandedAlert)
                    or nameof(FullScreenClockViewModel.IsRecordingVisible)
                    or nameof(FullScreenClockViewModel.ShowDecibelMeter)
                    or nameof(FullScreenClockViewModel.ShowEarthquakeAlert)
                    or nameof(FullScreenClockViewModel.WeekCoursesText))
        {
            ApplyComponentVisibility();
            ApplyBodyPositions();
        }

        if (e.PropertyName is nameof(FullScreenClockViewModel.Chrome)
                    or nameof(FullScreenClockViewModel.BackgroundColor))
        {
            ApplyButtonHalo();
            ApplyBackdrop();
        }

        if (e.PropertyName is nameof(FullScreenClockViewModel.IsRecordingVisible)
                    or nameof(FullScreenClockViewModel.ShowDecibelMeter))
        {
            UpdatePreviewPlaceholders();
        }
    }

    private void UpdatePreviewPlaceholders()
    {
        var vm = DataContext as FullScreenClockViewModel;
        var preview = IsPreview && vm is not null;

        var counterOn = Settings?.ShowNoisyCounter ?? true;
        PreviewCounterPlaceholder.IsVisible = preview && counterOn && vm!.NoisyDisplaySegments.Count == 0;
        PreviewRecordingPlaceholder.IsVisible = preview && vm!.ShowDecibelMeter && !vm.IsRecordingVisible;
    }

    private DropShadowEffect? _minimizeHalo;
    private DropShadowEffect? _exitHalo;

    private void ApplyButtonHalo()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;

        var color = vm.Chrome.IsLight ? Colors.White : Colors.Black;
        ApplyHalo(MinimizeButton, ref _minimizeHalo, color);
        ApplyHalo(ExitButton, ref _exitHalo, color);
    }

    private static void ApplyHalo(Button button, ref DropShadowEffect? halo, Color color)
    {
        if (button.Content is not Control content) return;

        if (halo is null)
        {
            halo = new DropShadowEffect
            {
                Color = color,
                OffsetX = 0,
                OffsetY = 0,
                BlurRadius = 4,
                Opacity = 0.9,
            };
            content.Effect = halo;
            return;
        }

        halo.Color = color;
        if (!ReferenceEquals(content.Effect, halo)) content.Effect = halo;
    }

    private void OnBackdropSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginSettings.BackgroundKind)
            or nameof(PluginSettings.BackgroundImageFile)
            or nameof(PluginSettings.BackgroundImageStretch)
            or nameof(PluginSettings.BackgroundDim)
            or nameof(PluginSettings.BackgroundColor)
            or nameof(PluginSettings.WallpaperZoom)
            or nameof(PluginSettings.CurrentScreenZoom)
            or nameof(PluginSettings.WallpaperBlurRadius)
            or nameof(PluginSettings.BaseLayer)
            or nameof(PluginSettings.AdjustingLayout))
            ApplyBackdrop();
    }

    private void ApplyBackdrop()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;
        if (Settings is not { } settings) return;

        BackLayer.Apply(settings, IsPreview);
        ApplyQuakeFrost(vm);
        UpdateGlassBackdrop();
    }

    private void UpdateGlassBackdrop()
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            GlassBackdrop.Clear();
            return;
        }

        if (Settings is not { } settings || !HasActiveGlass())
        {
            GlassBackdrop.Clear();
            return;
        }

        GlassBackdrop.Update(settings, Bounds.Size);
    }

    private bool HasActiveGlass()
    {
        if (Settings is not { } settings) return false;
        foreach (var id in PluginSettings.ClockComponentIds)
        {
            if (settings.GetComponentLayout(id).TextMaterial == ComponentLayout.TextMaterialGlass)
                return true;
        }

        return false;
    }

    private void ApplyQuakeFrost(FullScreenClockViewModel vm)
    {
        var light = vm.Chrome.IsLight;

        QuakeSheet.Background = new SolidColorBrush(light
            ? Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x59, 0x00, 0x00, 0x00));

        EqFrost.Background = new SolidColorBrush(light
            ? Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xC8, 0x12, 0x14, 0x1A));

        QuakeVeil.Background = new SolidColorBrush(light
            ? Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xE8, 0x08, 0x08, 0x0C));
    }

    private void UpdateSizeDependentLayout()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;
        if (Bounds.Width <= 0) return;
        vm.EarthquakeAlertMaxWidth = Math.Max(240, Bounds.Width - 80 - 72);

        foreach (var sticker in _stickers.Values)
            ApplyStickerSize(sticker);

        ApplyBodyPositions();
    }

    private static readonly Animation QuakeRevealAnimation = new()
    {
        Duration = TimeSpan.FromMilliseconds(380),
        Easing = new CubicEaseOut(),
        FillMode = FillMode.Forward,
        Children =
        {
            new KeyFrame { Cue = new Cue(0d), Setters = { new Setter(Visual.RenderTransformProperty, QuakeScale(0.04)) } },
            new KeyFrame { Cue = new Cue(1d), Setters = { new Setter(Visual.RenderTransformProperty, QuakeScale(1)) } },
        },
    };

    private static TransformOperations QuakeScale(double scaleX)
    {
        var builder = new TransformOperations.Builder(1);
        builder.AppendScale(scaleX, 1);
        return builder.Build();
    }

    private void OnEarthquakeAlertPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty) return;

        if (!EarthquakeAlertLayer.IsVisible) return;

        EarthquakeAlertBlock.RenderTransform = QuakeScale(0.04);
        try
        {
            _ = QuakeRevealAnimation.RunAsync(EarthquakeAlertBlock);
        }
        catch
        {
            EarthquakeAlertBlock.RenderTransform = QuakeScale(1);
        }
    }

    private const double ClockVolumeGap = 24;

    private bool _applyingLayout;

    private void ApplyBodyPositions()
    {
        if (Settings is not { } settings) return;
        if (_applyingLayout) return;
        var areaHeight = BodyArea.Bounds.Height;
        if (areaHeight <= 0) return;

        _applyingLayout = true;
        try
        {

            const double topLimit = 0.0;

            var areaWidth = BodyArea.Bounds.Width;
            if (areaWidth > 0)
            {
                var volumeWidth = settings.GetComponentLayout("volume").VolumeBarWidthPercent;
                var barWidth = Math.Round(areaWidth * Math.Clamp(volumeWidth, 10, 100) / 100.0);
                if (Math.Abs(VolumePanel.Width - barWidth) > 0.5)
                    VolumePanel.Width = barWidth;
            }

            var clockHeight = ClockStrip.Bounds.Height;
            var volumeVisible = VolumeHost.IsVisible;
            var volumeHeight = VolumeHost.Bounds.Height;

            var clockFirst = ClockOrder(settings) <= EffectiveOrder(settings, "volume");

            double clockTop, clockLower, clockUpper;
            double volumeTop, volumeLower, volumeUpper;

            if (clockFirst)
            {
                clockLower = topLimit;
                clockUpper = Math.Max(clockLower, areaHeight - clockHeight);
                clockTop = Math.Clamp(TopFor(settings.ClockPositionPercent, areaHeight, clockHeight), clockLower, clockUpper);

                volumeLower = clockTop + clockHeight + ClockVolumeGap;
                volumeUpper = Math.Max(0, areaHeight - volumeHeight);
                if (!volumeVisible)
                {
                    volumeTop = 0;
                }
                else if (volumeLower <= volumeUpper)
                {
                    volumeTop = Math.Clamp(TopFor(settings.VolumePositionPercent, areaHeight, volumeHeight), volumeLower, volumeUpper);
                }
                else
                {
                    var above = clockTop - ClockVolumeGap - volumeHeight;
                    volumeTop = above >= 0
                        ? Math.Clamp(TopFor(settings.VolumePositionPercent, areaHeight, volumeHeight), 0, above)
                        : Math.Clamp(TopFor(settings.VolumePositionPercent, areaHeight, volumeHeight), 0, volumeUpper);
                }
            }
            else
            {
                volumeLower = topLimit;
                volumeUpper = Math.Max(0, areaHeight - volumeHeight);
                volumeTop = volumeVisible
                    ? Math.Clamp(TopFor(settings.VolumePositionPercent, areaHeight, volumeHeight), volumeLower, volumeUpper)
                    : 0.0;

                clockLower = volumeVisible ? volumeTop + volumeHeight + ClockVolumeGap : topLimit;
                clockUpper = Math.Max(clockLower, areaHeight - clockHeight);
                if (clockLower <= areaHeight - clockHeight)
                {
                    clockTop = Math.Clamp(TopFor(settings.ClockPositionPercent, areaHeight, clockHeight), clockLower, clockUpper);
                }
                else
                {
                    var above = volumeTop - ClockVolumeGap - clockHeight;
                    clockTop = above >= 0
                        ? Math.Clamp(TopFor(settings.ClockPositionPercent, areaHeight, clockHeight), 0, above)
                        : clockLower;
                }
            }

            if (volumeVisible) SetTop(VolumeHost, volumeTop);
            SetTop(ClockStrip, clockTop);

        }
        finally
        {
            _applyingLayout = false;
        }
    }

    private static int ClockOrder(PluginSettings settings)
    {
        var order = int.MaxValue;
        foreach (var id in PluginSettings.ClockComponentIds)
            order = Math.Min(order, EffectiveOrder(settings, id));
        return order;
    }

    private void UpdateClockSeparators()
    {

        var showColon = Settings?.ShowClockColon ?? true;
        HourMinuteSeparator.IsVisible = showColon && HourHost.IsVisible && MinuteHost.IsVisible;
        MinuteSecondSeparator.IsVisible = showColon && MinuteHost.IsVisible && SecondHost.IsVisible;
        SecondMillisecondSeparator.IsVisible = SecondHost.IsVisible && MillisecondHost.IsVisible;
    }

    private static double TopFor(double percent, double areaHeight, double height)
            => percent / 100.0 * areaHeight - height / 2.0;

    private static void SetTop(Control block, double top)
    {
        if (Math.Abs(block.Margin.Top - top) > 0.5)
            block.Margin = new Thickness(0, top, 0, 0);
    }

    private bool _marqueeOnce;

    private Action? _marqueeStop;

    private bool _touchPressActive;

    private void AlertPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is not Control c || c.DataContext is not AlertDisplayItem item) return;
        if (DataContext is not FullScreenClockViewModel vm) return;

        if (e.Pointer.Type == PointerType.Mouse) _touchPressActive = false;

        vm.ExpandedAlertDetail = item.Detail;

        StopMarquee(AlertDetailScroll);
        StartMarquee(AlertDetailScroll, once: false);
    }

    private void AlertPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control c || c.DataContext is not AlertDisplayItem item) return;
        if (_marqueeOnce) return;
        if (DataContext is not FullScreenClockViewModel vm) return;

        if (e.Pointer.Type != PointerType.Mouse)
        {
            _touchPressActive = true;
            return;
        }

        vm.ExpandedAlertDetail = item.Detail;

        if (_marqueeStop is { } stopAfterThisPass)
        {
            _marqueeOnce = true;
            stopAfterThisPass();
            return;
        }

        StopMarquee(AlertDetailScroll);
        StartMarquee(AlertDetailScroll, once: true);
    }

    private void AlertPointerExited(object? sender, PointerEventArgs e)
    {
        if (_marqueeOnce) return;

        if (_touchPressActive)
        {
            _touchPressActive = false;
            if (_marqueeStop is { } stopAfterThisPass)
            {
                _marqueeOnce = true;
                stopAfterThisPass();
                return;
            }

            StopMarquee(AlertDetailScroll);
            StartMarquee(AlertDetailScroll, once: true);
            return;
        }

        if (DataContext is not FullScreenClockViewModel vm) return;
        vm.ExpandedAlertDetail = null;
        StopMarquee(AlertDetailScroll);
    }

    private void StopMarquee(ScrollViewer sv)
    {
        if (sv.Tag is DispatcherTimer timer) timer.Stop();
        if (sv.Content is Control content) content.RenderTransform = null;
        sv.Tag = null;
        _marqueeStop = null;
        _marqueeOnce = false;
    }

    private void DetailScroll_SizeChanged(object? sender, SizeChangedEventArgs e)
    {

        if (sender is ScrollViewer sv && sv.IsEffectivelyVisible)
            StartMarquee(sv, once: false);
    }

    private void StartMarquee(ScrollViewer sv, bool once)
    {

        if (IsPreview) return;

        if (!sv.IsEffectivelyVisible) return;
        if (sv.Tag is not null) return;

        _marqueeOnce = once;

        var translate = new TranslateTransform { X = 1e6 };
        if (sv.Content is Control c0) c0.RenderTransform = translate;
        sv.Tag = translate;
        StartMarqueeWhenReady(sv, translate, 0, once);
    }

    private void StartMarqueeWhenReady(ScrollViewer sv, TranslateTransform translate, int attempt, bool once)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(sv.Tag, translate)) return;

            var extent = sv.Extent.Width;
            var viewport = sv.Viewport.Width;
            var tb = sv.Content as TextBlock;
            var hasText = tb != null && !string.IsNullOrEmpty(tb.Text);
            var desired = tb?.DesiredSize.Width ?? 0;
            var textWidth = desired > 0
                ? Math.Min(desired, extent)
                : extent;

            if (hasText && (extent <= 0 || desired <= 0) && attempt < 5)
            {
                StartMarqueeWhenReady(sv, translate, attempt + 1, once);
                return;
            }

            const double speed = 100.0;
            var total = (textWidth + viewport) / speed;

            translate.X = viewport;
            var start = DateTime.UtcNow;

            var stopAfter = once ? total : double.PositiveInfinity;
            _marqueeStop = () =>
            {
                var e = (DateTime.UtcNow - start).TotalSeconds;
                var phase = e % total;

                stopAfter = e - phase + (total - phase < 2.0 ? 2 : 1) * total;
            };

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += (_, _) =>
            {
                var elapsed = (DateTime.UtcNow - start).TotalSeconds;

                if (elapsed >= stopAfter)
                {
                    timer.Stop();
                    if (sv.Content is Control cc) cc.RenderTransform = null;
                    sv.Tag = null;
                    _marqueeStop = null;
                    _marqueeOnce = false;
                    if (DataContext is FullScreenClockViewModel vm) vm.ExpandedAlertDetail = null;
                    return;
                }

                translate.X = viewport - (elapsed % total) * speed;
            };
            timer.Start();
            sv.Tag = timer;
        });
    }

    private int _dateClickCount;
    private DateTime _lastDateClick = DateTime.MinValue;

    private void DateText_PointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        var now = DateTime.Now;
        if ((now - _lastDateClick).TotalSeconds > 3) _dateClickCount = 0;
        _lastDateClick = now;
        _dateClickCount++;

        if (_dateClickCount >= 7)
        {
            _dateClickCount = 0;
            ShowAboutPopup();
        }
    }

    private AboutPopupWindow? _aboutWindow;

    private void ShowAboutPopup()
    {
        if (_aboutWindow != null && _aboutWindow.IsVisible) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;

        var vm = DataContext as FullScreenClockViewModel;
        var settings = Settings;

        var light = vm?.Chrome.IsLight ?? false;
        if (settings is not null
            && (BackgroundKind)settings.BackgroundKind == BackgroundKind.CustomImage
            && ClockThemeApplier.BackgroundIsDark(settings) is { } imageDark)
            light = !imageDark;

        _aboutWindow = new AboutPopupWindow(light);
        _aboutWindow.Closed += (_, _) => _aboutWindow = null;
        _aboutWindow.Show(owner);
    }

    private void ExitButton_Click(object? sender, RoutedEventArgs e)
    {
        (DataContext as FullScreenClockViewModel)?.ExitFullScreen();
    }

    private void MinimizeButton_Click(object? sender, RoutedEventArgs e)
    {
        (DataContext as FullScreenClockViewModel)?.Minimize();
    }

}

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
