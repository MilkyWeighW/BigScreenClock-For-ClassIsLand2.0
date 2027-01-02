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

    public Control ContentLayerRoot => ContentLayer;

    internal PluginSettings? Settings => (DataContext as FullScreenClockViewModel)?.Settings;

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
}
