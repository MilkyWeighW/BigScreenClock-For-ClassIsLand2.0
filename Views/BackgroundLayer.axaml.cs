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

    /// <summary>图片按 UniformToFill 在缩放 1.0 时刚好铺满背景（不会露黑边）。</summary>
    public const double CoverScale = 1.0;

    private readonly ScaleTransform _targetScale = new(1, 1);

    /// <summary>
    /// 入场/退场进度：0 = 图片按 CoverScale 刚好铺满背景，1 = 图片达到配置的缩放比例。
    /// 默认 1，保证设置页预览与运行中始终使用配置比例。
    /// </summary>
    private double _introProgress = 1.0;

    private double _configuredZoom = CoverScale;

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

    public double IntroProgress => _introProgress;

    public double ConfiguredZoom => _configuredZoom;

    /// <summary>当前展示的背景位图（供毛玻璃文字材质采样）。</summary>
    internal Bitmap? CurrentTargetBitmap => _targetBitmap;

    internal Stretch CurrentImageStretch => TargetImage.Stretch;

    /// <summary>背景画面、填充方式或叠加设置变化时触发，用于刷新毛玻璃纹理。</summary>
    internal event EventHandler? DisplayStateChanged;

    private void RaiseDisplayStateChanged() => DisplayStateChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 设置入场/退场进度：只改变图片的缩放比例，背景层本身始终不透明且铺满，
    /// 不通过把整层透明度归零来制造“黑屏 → 加载 → 放大”的过程。
    /// </summary>
    public void SetIntroProgress(double progress)
    {
        _introProgress = Math.Clamp(progress, 0, 1);
        ApplyTargetScale();
    }

    /// <summary>计算入场/退场当前缩放：从刚好铺满背景的 1.0 到配置比例，始终不小于铺满比例。</summary>
    public static double ResolveIntroScale(double configuredZoom, double progress)
    {
        var zoom = Math.Max(CoverScale, configuredZoom);
        return CoverScale + (zoom - CoverScale) * Math.Clamp(progress, 0, 1);
    }

    private void ApplyTargetScale()
    {
        var scale = ResolveIntroScale(_configuredZoom, _introProgress);
        _targetScale.ScaleX = scale;
        _targetScale.ScaleY = scale;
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
        Opacity = 1;
        SetIntroProgress(0);

        // 当前画面已由显示流程截取；这里等待它的模糊结果（背景图 a）完成，
        // 确保窗口显示前 a 已就位，第一帧直接铺满背景，不再现加载。
        Apply(settings, isPreview: false);
        if (_pendingImageLoad is { } load)
        {
            try { await load; } catch { /* 加载失败(如图片文件被占用)不阻塞首帧显示,后续按纯色背景回退 */ }
        }
        if (_disposed) return;

        FinishImmediately();
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;
        PriorImage.Transitions = null;
        TargetImage.Opacity = (BackgroundKind)settings.BackgroundKind == BackgroundKind.SolidColor ||
                             _targetBitmap is null ? 0 : 1;
        Opacity = 1;
        SetIntroProgress(0);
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
        RaiseDisplayStateChanged();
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
            // 请求已被新一轮背景更新或释放流程取消,直接放弃旧结果即可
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
        RaiseDisplayStateChanged();
    }

    private void ApplyImagePresentation(PluginSettings settings, double zoom)
    {
        _configuredZoom = Math.Max(CoverScale, zoom);
        TargetImage.Stretch = Stretch.UniformToFill;
        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);

        SolidFill.Opacity = 1;
        TargetImage.Opacity = _targetBitmap is not null ? 1 : 0;
        ApplyTargetScale();
    }

    private void ApplyCustomImage(PluginSettings settings)
    {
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

        _configuredZoom = Math.Max(CoverScale, Math.Clamp(settings.WallpaperZoom, 1.0, 1.8));
        TargetImage.Stretch = settings.BackgroundImageStretch switch
        {
            1 => Stretch.Uniform,
            2 => Stretch.Fill,
            _ => Stretch.UniformToFill,
        };

        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);
        SolidFill.Opacity = 1;
        TargetImage.Opacity = 1;
        ApplyTargetScale();
    }

    private void ApplySolidColor(PluginSettings settings)
    {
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

        _configuredZoom = CoverScale;
        ApplyTargetScale();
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

            // 延迟等待被打断(如窗口关闭)只影响本次等待,旧帧的释放仍会在下方继续执行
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
                try { disposable.Dispose(); } catch { /* 到执行时位图可能已被提前释放,释放失败仅延迟回收 */ }
            }, DispatcherPriority.Background);
        }
        catch
        {

            try { disposable.Dispose(); } catch { /* Dispatcher 已停止无法投递,改为同步释放;失败同样仅延迟回收 */ }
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
        var allProperties = string.IsNullOrEmpty(e.PropertyName);
        if ((allProperties
                || e.PropertyName is nameof(PluginSettings.CurrentScreenZoom)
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

        _wallpaperRequestId++;
        _wallpaperRequestCts?.Cancel();
        _wallpaperRequestCts = null;
        _pendingImageToken = null;
        _pendingImageLoad = null;

        ClearImageSource(TargetImage);
        ClearImageSource(PriorImage);
        _targetBitmap = null;
        _fadingBitmap = null;
        RaiseDisplayStateChanged();
    }
}
