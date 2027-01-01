using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Views;

public partial class BackgroundLayer : UserControl
{

    private const int FadeMs = 520;
    public new CornerRadius CornerRadius
    {
        get => ClipBorder.CornerRadius;
        set => ClipBorder.CornerRadius = value;
    }

    private readonly ScaleTransform _targetScale = new(1, 1);

    private static readonly Easing DepthZoomEasing = new CubicEaseOut();

    private DispatcherTimer? _depthZoomTimer;
    private bool _depthZoomRunning;
    private double _depthZoomFrom = 1;
    private double _depthZoomTo = 1;

    private bool _attached;
    private bool _appliedOnce;
    private bool _disposed;
    private BackgroundCoordinator? _coordinator;
    private BackgroundCoordinator? _hookedCoordinator;
    private CancellationTokenSource? _wallpaperRequestCts;

    private Bitmap? _targetBitmap;
    private Bitmap? _fadingBitmap;

    private int _lastKind = -1;
    private string? _appliedToken;
    private string? _appliedImageModeKey;
    private double _appliedBlurRadius = double.NaN;
    private string? _appliedImageFile;
    private bool _appliedIsPreview;

    private string? _pendingImageToken;
    private Task? _pendingImageLoad;
    private string? _pendingImageModeKey;
    private double _pendingImageRadius = double.NaN;
    private bool _pendingImagePreview;
    private int _wallpaperRequestId;

    private SolidColorBrush? _solidBrush;
    private string? _solidBrushHex;
    private PluginSettings? _activeSettings;
    private PluginSettings? _hookedSettings;
    private bool _settingsHooked;

    public BackgroundCoordinator? Coordinator
    {
        get => _coordinator;
        set
        {
            if (ReferenceEquals(_coordinator, value)) return;
            _coordinator = value;
            if (_attached)
            {
                UnhookSignals();
                HookSignals();
            }
        }
    }

    public BackgroundLayer()
    {
        InitializeComponent();
        ClipToBounds = true;
        IsHitTestVisible = false;
        TargetImage.RenderTransform = _targetScale;
        TargetImage.RenderTransformOrigin = RelativePoint.Center;
        PriorImage.RenderTransformOrigin = RelativePoint.Center;
    }

    public void Apply(PluginSettings settings, bool isPreview)
    {
        if (_disposed) return;
        ApplyCore(settings, isPreview);
    }

    public async Task PrepareForFadeInAsync(PluginSettings settings)
    {
        if (_disposed) return;

        _wallpaperRequestId++;
        _wallpaperRequestCts?.Cancel();
        _pendingImageToken = null;
        _pendingImageLoad = null;
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;
        PriorImage.Transitions = null;
        PriorImage.Opacity = 0;

        Apply(settings, isPreview: false);
        if (_pendingImageLoad is { } load)
        {
            try { await load; } catch { }
        }
        if (_disposed) return;

        FinishImmediately();
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;
        PriorImage.Transitions = null;
        TargetImage.Opacity = (BackgroundKind)settings.BackgroundKind == BackgroundKind.SolidColor ||
                             _targetBitmap is null ? 0 : 1;

        StopDepthZoom();
        var target = _targetScale.ScaleX;
        _depthZoomTo = target;
        var kind = (BackgroundKind)settings.BackgroundKind;
        if (_targetBitmap is not null &&
            kind is BackgroundKind.Wallpaper or BackgroundKind.CurrentScreen or BackgroundKind.CustomImage &&
            target > 1.0001)
        {
            _depthZoomFrom = 1.0;
            _targetScale.ScaleX = _targetScale.ScaleY = _depthZoomFrom;
        }
        else
        {
            _depthZoomFrom = target;
        }
    }

    public void StartDepthZoomIn(int durationMs)
    {
        StopDepthZoom();
        if (_targetBitmap is null || _depthZoomTo <= _depthZoomFrom + 0.0001)
        {
            _targetScale.ScaleX = _depthZoomTo;
            _targetScale.ScaleY = _depthZoomTo;
            return;
        }

        if (durationMs <= 0)
        {
            _targetScale.ScaleX = _targetScale.ScaleY = _depthZoomTo;
            return;
        }

        _depthZoomRunning = true;
        var from = _depthZoomFrom;
        var start = DateTime.UtcNow;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _depthZoomTimer = timer;
        timer.Tick += (_, _) =>
        {
            if (!ReferenceEquals(_depthZoomTimer, timer)) return;
            var t = Math.Clamp((DateTime.UtcNow - start).TotalMilliseconds / durationMs, 0, 1);
            var eased = DepthZoomEasing.Ease(t);
            var value = from + (_depthZoomTo - from) * eased;
            _targetScale.ScaleX = value;
            _targetScale.ScaleY = value;
            if (t < 1) return;

            timer.Stop();
            _depthZoomTimer = null;
            _depthZoomRunning = false;
            _targetScale.ScaleX = _targetScale.ScaleY = _depthZoomTo;
        };
        timer.Start();
    }

    private void StopDepthZoom()
    {
        _depthZoomTimer?.Stop();
        _depthZoomTimer = null;
        _depthZoomRunning = false;
    }

    private void ApplyCore(PluginSettings settings, bool isPreview)
    {
        if (!ReferenceEquals(_activeSettings, settings))
        {
            if (_settingsHooked && _activeSettings is not null)
                _activeSettings.PropertyChanged -= OnSettingsChanged;
            _settingsHooked = false;
            _activeSettings = settings;
            if (_attached) HookSignals();
        }

        var kind = (BackgroundKind)settings.BackgroundKind;
        var animate = _appliedOnce && !isPreview && _attached;
        var oldSource = TargetImage.Source as Bitmap;

        _appliedIsPreview = isPreview;

        switch (kind)
        {
            case BackgroundKind.Wallpaper:

                ApplyImageBackground(settings, isPreview, Math.Clamp(settings.WallpaperZoom, 1.0, 1.8), kind);
                break;
            case BackgroundKind.CustomImage:
                ApplyCustomImage(settings);
                break;
            case BackgroundKind.CurrentScreen:
                ApplyImageBackground(settings, isPreview, Math.Clamp(settings.CurrentScreenZoom, 1.0, 1.8), kind);
                break;
            default:
                ApplySolidColor(settings);
                break;
        }

        ApplyLayerDecorations(settings);

        var sourceChanged = !ReferenceEquals(oldSource, TargetImage.Source)
            || kind != (BackgroundKind)_lastKind;
        if (animate && oldSource is not null && sourceChanged)
            CrossFadeFrom(oldSource);
        else
            FinishImmediately();

        _lastKind = (int)kind;
        _appliedOnce = true;
    }

    private void ApplyImageBackground(PluginSettings settings, bool isPreview, double zoom, BackgroundKind kind)
    {
        var token = _coordinator?.SnapshotToken ?? "";
        var radius = settings.WallpaperBlurRadius;
        var modeKey = ((int)kind).ToString();

        var reusable = _targetBitmap is not null
            && string.Equals(token, _appliedToken, StringComparison.Ordinal)
            && string.Equals(modeKey, _appliedImageModeKey, StringComparison.Ordinal)
            && Math.Abs(radius - _appliedBlurRadius) < 0.01
            && _appliedIsPreview == isPreview;

        var pending = string.Equals(token, _pendingImageToken, StringComparison.Ordinal)
            && string.Equals(modeKey, _pendingImageModeKey, StringComparison.Ordinal)
            && Math.Abs(radius - _pendingImageRadius) < 0.01
            && _pendingImagePreview == isPreview;

        if (!reusable && !pending)
            _pendingImageLoad = LoadImageBackgroundAsync(settings, isPreview, token, modeKey, radius, (int)kind);

        ApplyImagePresentation(settings, zoom);
    }

    private async Task LoadImageBackgroundAsync(PluginSettings settings, bool isPreview, string token,
            string modeKey, double radius, int kind)
    {
        var requestId = ++_wallpaperRequestId;
        _pendingImageToken = token;
        _pendingImageModeKey = modeKey;
        _pendingImageRadius = radius;
        _pendingImagePreview = isPreview;

        _wallpaperRequestCts?.Cancel();
        var requestCts = new CancellationTokenSource();
        _wallpaperRequestCts = requestCts;

        BackgroundFrame? frame = null;
        try
        {
            frame = _coordinator is null
                ? null
                : await _coordinator.PrepareFrameAsync(settings, isPreview, requestCts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            frame = null;
        }

        if (requestId != _wallpaperRequestId || _disposed)
        {
            frame = null;
        }

        if (ReferenceEquals(_wallpaperRequestCts, requestCts))
        {
            _wallpaperRequestCts = null;
            requestCts.Dispose();
        }

        _pendingImageToken = null;

        if (frame is null)
        {
            if (requestId == _wallpaperRequestId && !_disposed)
            {
                _appliedToken = null;
                _pendingImageLoad = null;
                if (_attached) ApplySolidColor(settings);
            }

            return;
        }

        var bitmap = BackgroundBitmapFactory.CreateBitmap(frame);
        if (bitmap is null)
        {
            ApplySolidColor(settings);
            return;
        }

        ReplaceTarget(bitmap);
        _appliedToken = token;
        _appliedImageModeKey = modeKey;
        _appliedBlurRadius = radius;
        _appliedImageFile = null;
        _lastKind = kind;

        TargetImage.Opacity = 1;
        PriorImage.Opacity = 0;
        DisposeFadingFrame();
    }

    private void ApplyImagePresentation(PluginSettings settings, double zoom)
    {
        _depthZoomTo = zoom;
        if (!_depthZoomRunning)
        {
            _targetScale.ScaleX = zoom;
            _targetScale.ScaleY = zoom;
        }
        TargetImage.Stretch = Stretch.UniformToFill;
        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);

        SolidFill.Opacity = 1;
        TargetImage.Opacity = _targetBitmap is not null ? 1 : 0;
    }

    private void ApplyCustomImage(PluginSettings settings)
    {
        StopDepthZoom();
        _wallpaperRequestId++;
        _wallpaperRequestCts?.Cancel();
        _pendingImageToken = null;
        _pendingImageLoad = null;
        _appliedToken = null;
        _appliedImageModeKey = null;
        _appliedBlurRadius = double.NaN;

        var fileChanged = !string.Equals(settings.BackgroundImageFile, _appliedImageFile,
            StringComparison.OrdinalIgnoreCase);
        var reusable = _targetBitmap is not null
            && _lastKind == (int)BackgroundKind.CustomImage
            && !fileChanged;

        if (!reusable)
        {
            var path = BackgroundImageStore.ResolvePath(settings.BackgroundImageFile);
            Bitmap? bitmap = null;
            if (!string.IsNullOrWhiteSpace(path))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    bitmap = Bitmap.DecodeToWidth(stream, GetScreenPixelWidth(),
                        BitmapInterpolationMode.HighQuality);
                }
                catch
                {
                    bitmap = null;
                }
            }

            if (bitmap is null)
            {
                ApplySolidColor(settings);
                return;
            }

            ReplaceTarget(bitmap);
            _appliedImageFile = settings.BackgroundImageFile;
        }

        _targetScale.ScaleX = Math.Clamp(settings.WallpaperZoom, 1.0, 1.8);
        _targetScale.ScaleY = Math.Clamp(settings.WallpaperZoom, 1.0, 1.8);
        TargetImage.Stretch = settings.BackgroundImageStretch switch
        {
            1 => Stretch.Uniform,
            2 => Stretch.Fill,
            _ => Stretch.UniformToFill,
        };

        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);
        SolidFill.Opacity = 1;
        TargetImage.Opacity = 1;
    }

    private void ApplySolidColor(PluginSettings settings)
    {
        StopDepthZoom();
        _depthZoomTo = 1;
        _wallpaperRequestId++;
        _wallpaperRequestCts?.Cancel();
        _pendingImageToken = null;
        _pendingImageLoad = null;
        _appliedToken = null;
        _appliedImageModeKey = null;
        _appliedBlurRadius = double.NaN;

        ReplaceTarget(null);
        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);
        TargetImage.Opacity = 0;
        SolidFill.Opacity = 1;

        _targetScale.ScaleX = 1;
        _targetScale.ScaleY = 1;
        _appliedImageFile = null;
    }

    private void ApplyLayerDecorations(PluginSettings settings)
    {
        var baseLayer = settings.BaseLayer;
        BaseGroup.Opacity = 1;
        ApplyBrightnessOverlay(BaseBrightness, settings.BackgroundDim);
        ApplyTintOverlay(BaseTint, baseLayer?.TintColor, baseLayer?.TintStrength ?? 0);
    }

    private static void ApplyBrightnessOverlay(Border overlay, double brightness)
    {
        if (Math.Abs(brightness) < 0.5)
        {
            overlay.Opacity = 0;
            overlay.Background = null;
            return;
        }

        var dark = brightness < 0;
        var strength = dark
            ? Math.Min(0.85, -brightness / 100.0 * 0.85)
            : Math.Min(0.55, brightness / 100.0 * 0.55);

        overlay.Background = new SolidColorBrush(dark ? Colors.Black : Colors.White);
        overlay.Opacity = strength;
    }

    private static void ApplyTintOverlay(Border overlay, string? hex, double strength)
    {
        var color = ParseColorOrDefault(hex, Colors.Transparent);
        if (color.A == 0 || strength < 0.5)
        {
            overlay.Opacity = 0;
            overlay.Background = null;
            return;
        }

        overlay.Background = new SolidColorBrush(color);
        overlay.Opacity = Math.Clamp(strength / 100.0, 0, 1);
    }

    private void ReplaceTarget(Bitmap? next)
    {
        var previous = _targetBitmap;
        if (ReferenceEquals(previous, next))
        {
            TargetImage.Source = next;
            return;
        }

        if (previous is not null)
        {
            DisposeFadingFrame();
            if (!ReferenceEquals(PriorImage.Source, previous)) ClearImageSource(PriorImage);
            _fadingBitmap = previous;
            PriorImage.Source = previous;
            PriorImage.Opacity = 1;
        }

        TargetImage.Source = next;
        _targetBitmap = next;
    }

    private void CrossFadeFrom(IImage oldSource)
    {
        if (ReferenceEquals(oldSource, TargetImage.Source))
        {

            FinishImmediately();
            return;
        }

        if (oldSource is Bitmap bitmap)
        {
            if (_fadingBitmap is not null && !ReferenceEquals(_fadingBitmap, bitmap)) DisposeFadingFrame();
            _fadingBitmap = bitmap;
        }

        if (!ReferenceEquals(PriorImage.Source, oldSource)) ClearImageSource(PriorImage);

        PriorImage.Source = oldSource;
        PriorImage.Opacity = 1;
        SetFade(PriorImage, FadeMs);
        SetFade(TargetImage, FadeMs);
        SetFade(SolidFill, FadeMs);
        PriorImage.Opacity = 0;
        _ = DisposeAfterFadeAsync(FadeMs + 60, _fadingBitmap);
    }

    private async Task DisposeAfterFadeAsync(int ms, Bitmap? frame)
    {
        try
        {
            await Task.Delay(ms);
        }
        catch
        {

        }

        if (_disposed) return;
        DisposeFadingFrame(frame);
    }

    private void DisposeFadingFrame(Bitmap? expected = null)
    {
        var fading = _fadingBitmap;
        if (fading is null || (expected is not null && !ReferenceEquals(fading, expected))) return;

        _fadingBitmap = null;
        if (ReferenceEquals(PriorImage.Source, fading)) PriorImage.Source = null;
        DisposeBitmapLater(fading);
    }

    private void FinishImmediately()
    {
        PriorImage.Transitions = null;
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;

        var prior = PriorImage.Source;
        if (prior is not null) ClearImageSource(PriorImage);

        var fading = _fadingBitmap;
        _fadingBitmap = null;
        if (fading is not null && !ReferenceEquals(fading, prior)) DisposeBitmapLater(fading);

        PriorImage.Opacity = 0;
    }

    private static void ClearImageSource(Image image)
    {
        var source = image.Source;
        image.Source = null;
        DisposeBitmapLater(source);
    }

    private static void DisposeBitmapLater(IImage? image)
    {
        if (image is not IDisposable disposable) return;

        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                try { disposable.Dispose(); } catch { }
            }, DispatcherPriority.Background);
        }
        catch
        {

            try { disposable.Dispose(); } catch { }
        }
    }

    private static void SetFade(Control control, int ms)
        => control.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(ms),
                Easing = new CubicEaseOut(),
            },
        };

    private int GetScreenPixelWidth()
    {
        var top = TopLevel.GetTopLevel(this);
        var screen = top?.Screens?.Primary;
        if (screen is not null && screen.Bounds.Width > 0)
        {

            var width = (int)Math.Round(screen.Bounds.Width * screen.Scaling);
            return Math.Clamp(width, 640, 2560);
        }
        return 1920;
    }

    private SolidColorBrush GetSolidBrush(string? hex)
    {
        if (_solidBrush is not null && string.Equals(hex, _solidBrushHex, StringComparison.Ordinal))
            return _solidBrush;

        _solidBrushHex = hex;
        _solidBrush = new SolidColorBrush(ParseColorOrDefault(hex, Colors.Black));
        return _solidBrush;
    }

    private static Color ParseColorOrDefault(string? hex, Color fallback)
    {
        try { return string.IsNullOrWhiteSpace(hex) ? fallback : Color.Parse(hex); }
        catch { return fallback; }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;

        _disposed = false;
        HookSignals();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        UnhookSignals();
        ReleaseBitmaps();

        _disposed = true;
    }

    private void HookSignals()
    {
        if (!_settingsHooked && _activeSettings is { } settings)
        {
            if (!ReferenceEquals(settings, _hookedSettings))
            {
                if (_hookedSettings is not null)
                    _hookedSettings.PropertyChanged -= OnSettingsChanged;
                settings.PropertyChanged += OnSettingsChanged;
                _hookedSettings = settings;
            }
            _settingsHooked = true;
        }

        if (!ReferenceEquals(_hookedCoordinator, _coordinator))
        {
            if (_hookedCoordinator is not null)
                _hookedCoordinator.SnapshotChanged -= OnWallpaperSnapshotChanged;
            _hookedCoordinator = _coordinator;
            if (_hookedCoordinator is not null)
                _hookedCoordinator.SnapshotChanged += OnWallpaperSnapshotChanged;
        }
    }

    private void UnhookSignals()
    {
        if (_hookedSettings is not null)
            _hookedSettings.PropertyChanged -= OnSettingsChanged;
        _hookedSettings = null;
        _settingsHooked = false;

        if (_hookedCoordinator is not null)
            _hookedCoordinator.SnapshotChanged -= OnWallpaperSnapshotChanged;
        _hookedCoordinator = null;
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if ((e.PropertyName is nameof(PluginSettings.CurrentScreenZoom)
                or nameof(PluginSettings.WallpaperZoom)
                or nameof(PluginSettings.WallpaperBlurRadius)
                or nameof(PluginSettings.BackgroundDim)
                or nameof(PluginSettings.BackgroundKind)
                or nameof(PluginSettings.BackgroundImageFile)
                or nameof(PluginSettings.BackgroundImageStretch)
                or nameof(PluginSettings.BackgroundColor)
                or nameof(PluginSettings.BaseLayer))
            && _activeSettings is { } settings)
        {
            Dispatcher.UIThread.Post(() => Apply(settings, _appliedIsPreview), DispatcherPriority.Background);
        }
    }

    private void OnWallpaperSnapshotChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_appliedOnce || _activeSettings is not { } settings) return;

        Apply(settings, _appliedIsPreview);
    }

    public void ReleaseBitmaps()
    {

        StopDepthZoom();
        _depthZoomFrom = _depthZoomTo = 1;
        _wallpaperRequestId++;
        _wallpaperRequestCts?.Cancel();
        _wallpaperRequestCts = null;
        _pendingImageToken = null;
        _pendingImageLoad = null;

        ClearImageSource(TargetImage);
        ClearImageSource(PriorImage);
        _targetBitmap = null;
        _fadingBitmap = null;
    }
}
