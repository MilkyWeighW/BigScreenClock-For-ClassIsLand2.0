using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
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
    private const int VeilFadeMs = 360;

    public new CornerRadius CornerRadius
    {
        get => ClipBorder.CornerRadius;
        set => ClipBorder.CornerRadius = value;
    }

    private readonly ScaleTransform _targetScale = new(1, 1);

    private readonly ScaleTransform _filterScale = new(1, 1);

    private Bitmap? _filterBitmap;
    private string? _filterFile;

    private double _filterBlurRadius = double.NaN;
    private Bitmap? _textureBitmap;
    private string? _textureFile;

    private double _filterOpacity = 1;

    private bool _attached;
    private bool _appliedOnce;
    private bool _disposed;

    private CancellationTokenSource? _introCts;

    private bool _introActive;

    private bool _pendingApply;

    private int _introGeneration;

    private Bitmap? _targetBitmap;
    private Bitmap? _fadingBitmap;

    private Bitmap? _introBitmap;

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
    private SolidColorBrush? _veilBrush;
    private Color _veilColor = Colors.Transparent;

    private bool _settingsHooked;

    public BackgroundLayer()
    {
        InitializeComponent();
        ClipToBounds = true;
        IsHitTestVisible = false;
        TargetImage.RenderTransform = _targetScale;
        TargetImage.RenderTransformOrigin = RelativePoint.Center;
        PriorImage.RenderTransformOrigin = RelativePoint.Center;
        FilterImage.RenderTransform = _filterScale;
        FilterImage.RenderTransformOrigin = RelativePoint.Center;
    }

    public void Apply(PluginSettings settings, bool isPreview)
    {
        if (_disposed) return;

        if (_introActive)
        {
            ApplyCore(settings, isPreview, introPass: true);
            return;
        }

        StopIntroTimeline();
        ApplyCore(settings, isPreview, introPass: false);
    }

    public async Task PrepareForFadeInAsync(PluginSettings settings)
    {
        if (_disposed) return;

        _introActive = false;
        _pendingApply = false;
        _introGeneration++;
        StopIntroTimeline();

        _wallpaperRequestId++;
        _pendingImageToken = null;
        _pendingImageLoad = null;
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;
        PriorImage.Transitions = null;
        FilterGroup.Transitions = null;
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
        FilterGroup.Transitions = null;
        FilterGroup.Opacity = FilterGroup.IsVisible ? _filterOpacity : 0;
        TargetImage.Opacity = (BackgroundKind)settings.BackgroundKind == BackgroundKind.SolidColor ||
                             _targetBitmap is null ? 0 : 1;
    }

    private void ApplyCore(PluginSettings settings, bool isPreview, bool introPass)
    {
        var kind = (BackgroundKind)settings.BackgroundKind;
        var animate = !introPass && _appliedOnce && !isPreview && _attached;
        var oldSource = TargetImage.Source as Bitmap;

        _appliedIsPreview = isPreview;

        switch (kind)
        {
            case BackgroundKind.Wallpaper:

                ApplyImageBackground(settings, isPreview, Math.Clamp(settings.WallpaperZoom, 1.0, 1.6) * BaseScaleFactor(settings), kind, introPass);
                break;
            case BackgroundKind.CustomImage:
                ApplyCustomImage(settings, introPass);
                break;
            case BackgroundKind.CurrentScreen:
                ApplyImageBackground(settings, isPreview, Math.Clamp(settings.CurrentScreenZoom, 1.0, 1.8) * BaseScaleFactor(settings), kind, introPass);
                break;
            default:
                ApplySolidColor(settings, introPass);
                break;
        }

        ApplyLayerDecorations(settings, introPass);

        ApplyVeil(0, animate: false);

        if (introPass)
        {
            _lastKind = (int)kind;
            _appliedOnce = true;
            return;
        }

        var sourceChanged = !ReferenceEquals(oldSource, TargetImage.Source)
            || kind != (BackgroundKind)_lastKind;
        if (animate && oldSource is not null && sourceChanged)
            CrossFadeFrom(oldSource);
        else
            FinishImmediately();

        _lastKind = (int)kind;
        _appliedOnce = true;
    }

    public void PrepareForIntro(Bitmap? priorScreenshot = null)
    {

        _introActive = false;
        _pendingApply = false;

        _introGeneration++;
        StopIntroTimeline();

        _wallpaperRequestId++;
        _pendingImageToken = null;

        ClearImageSource(TargetImage);
        ClearImageSource(PriorImage);
        ClearImageSource(IntroCover);
        _targetBitmap = null;
        _fadingBitmap = null;
        _introBitmap = null;

        TargetImage.Transitions = null;
        SolidFill.Transitions = null;

        SolidFill.Background = GetSolidBrush(Plugin.Settings?.BackgroundColor);
        TargetImage.Opacity = 0;
        SolidFill.Opacity = 1;
        FilterGroup.Opacity = 0;

        _targetScale.ScaleX = 1;
        _targetScale.ScaleY = 1;

        if (priorScreenshot is not null)
        {
            _introBitmap = priorScreenshot;
            IntroCover.Source = priorScreenshot;
            IntroCover.Opacity = 1;
        }
        else
        {
            IntroCover.Opacity = 0;
        }
    }

    private void HideLayersForIntro()
    {
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;
        TargetImage.Opacity = 0;

        FilterGroup.Opacity = 0;
    }

    public async Task PlayIntroAsync(PluginSettings settings, Action? onTargetReveal,
            Bitmap? priorScreenshot = null, Action<double>? onIntroFrame = null)
    {
        _ = priorScreenshot;
        if (_disposed) return;

        _introActive = true;
        _pendingApply = false;

        var generation = ++_introGeneration;

        try
        {
            await PlayIntroCoreAsync(settings, generation, onTargetReveal, onIntroFrame);
        }
        catch (Exception ex)
        {

            BackgroundDiagnostics.Write("intro-error", "play-intro", ex);
            if (generation == _introGeneration)
                RecoverFromFailedIntro();
        }
        finally
        {

            if (generation == _introGeneration && _introActive)
                StopIntroTimeline();
        }
    }

    private async Task PlayIntroCoreAsync(PluginSettings settings, int generation, Action? onTargetReveal,
            Action<double>? onIntroFrame)
    {

        HideLayersForIntro();

        for (var i = 0; i < 90 && !_attached && !_disposed; i++)
            await Task.Delay(16);

        if (generation != _introGeneration) return;
        if (_disposed) return;

        var kind = (BackgroundKind)settings.BackgroundKind;
        var speed = Math.Clamp(settings.AnimationSpeed, 0.5, 2.0);
        var fadeMs = Scaled(FadeMs, speed);

        var zoom = kind switch
        {
            BackgroundKind.Wallpaper => Math.Clamp(settings.WallpaperZoom, 1.0, 1.6) * BaseScaleFactor(settings),
            BackgroundKind.CurrentScreen => Math.Clamp(settings.CurrentScreenZoom, 1.0, 1.8) * BaseScaleFactor(settings),
            _ => BaseScaleFactor(settings),
        };

        Apply(settings, isPreview: false);

        StopIntroTimeline();
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;
        TargetImage.Opacity = 0;
        SolidFill.Opacity = 0;

        SolidFill.Opacity = 1;

        RunIntroTimeline(kind, fadeMs, zoom, onTargetReveal, onIntroFrame);
        await Task.Delay(fadeMs + 40);
    }

    private void RunIntroTimeline(BackgroundKind kind, int fadeMs, double zoom,
            Action? onTargetReveal, Action<double>? onIntroFrame)
    {
        StopIntroTimeline();
        _introActive = true;

        var cts = new CancellationTokenSource();
        _introCts = cts;

        var fadeEase = new CubicEaseOut();
        var bitmapBackground = kind is BackgroundKind.Wallpaper or BackgroundKind.CurrentScreen
            or BackgroundKind.CustomImage;

        var depth = Math.Clamp((Plugin.Settings?.BaseLayer?.DepthZoom ?? 100) / 100.0, 1.0, 1.8);
        var fromZoom = bitmapBackground ? Math.Max(1.0, zoom * depth) : 1.0;
        _targetScale.ScaleX = fromZoom;
        _targetScale.ScaleY = fromZoom;

        var revealed = false;
        var total = Math.Max(16, fadeMs);
        var sw = Stopwatch.StartNew();

        DispatcherTimer? timer = null;
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {

            try
            {
                if (cts.IsCancellationRequested)
                {
                    timer?.Stop();
                    return;
                }

                var progress = Math.Clamp(sw.Elapsed.TotalMilliseconds / total, 0, 1);
                var eased = fadeEase.Ease(progress);

                if (!revealed)
                {
                    revealed = true;
                    onTargetReveal?.Invoke();
                }

                if (bitmapBackground)
                {
                    var currentZoom = fromZoom + (zoom - fromZoom) * eased;
                    _targetScale.ScaleX = currentZoom;
                    _targetScale.ScaleY = currentZoom;
                    TargetImage.Opacity = eased;
                }
                else
                {
                    SolidFill.Opacity = eased;
                }

                if (FilterGroup.IsVisible)
                    FilterGroup.Opacity = _filterOpacity * eased;

                IntroCover.Opacity = 1 - eased;

                onIntroFrame?.Invoke(eased);

                if (progress < 1) return;

                timer?.Stop();
                if (ReferenceEquals(_introCts, cts)) _introCts = null;
                cts.Dispose();
                CompleteIntro(kind, zoom);
            }
            catch (Exception ex)
            {

                BackgroundDiagnostics.Write("intro-error", "timeline-tick", ex);
                timer?.Stop();
                if (ReferenceEquals(_introCts, cts)) _introCts = null;
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
                try
                {
                    CompleteIntro(kind, zoom);
                }
                catch (Exception completeEx)
                {
                    BackgroundDiagnostics.Write("intro-error", "complete-intro", completeEx);
                    RecoverFromFailedIntro();
                }
            }
        });

        timer.Start();
    }

    private void CompleteIntro(BackgroundKind kind, double zoom)
    {
        TargetImage.Transitions = null;
        SolidFill.Transitions = null;

        ClearImageSource(IntroCover);
        _introBitmap = null;

        TargetImage.Opacity = kind == BackgroundKind.SolidColor ? 0 : 1;
        SolidFill.Opacity = 1;

        var finalZoom = kind == BackgroundKind.SolidColor ? 1 : zoom;
        _targetScale.ScaleX = finalZoom;
        _targetScale.ScaleY = finalZoom;

        FilterGroup.Opacity = FilterGroup.IsVisible ? _filterOpacity : 0;

        _introActive = false;
        if (_pendingApply)
        {
            _pendingApply = false;
            if (Plugin.Settings is { } settings)
                Apply(settings, _appliedIsPreview);
        }
    }

    private void StopIntroTimeline()
    {

        _introActive = false;
        _pendingApply = false;

        var cts = _introCts;
        _introCts = null;
        if (cts is null) return;
        cts.Cancel();
        cts.Dispose();
    }

    private void RecoverFromFailedIntro()
    {

        StopIntroTimeline();

        try
        {
            TargetImage.Transitions = null;
            SolidFill.Transitions = null;
            ClearImageSource(IntroCover);
            _introBitmap = null;

            var kind = Plugin.Settings is { } settings
                            ? (BackgroundKind)settings.BackgroundKind
                            : BackgroundKind.SolidColor;
            TargetImage.Opacity = kind == BackgroundKind.SolidColor
                ? 0
                : (_targetBitmap is not null ? 1 : 0);
            SolidFill.Opacity = 1;
        }
        catch
        {

        }
    }

    private static int Scaled(int baseMs, double speed)
            => Math.Max(16, (int)Math.Round(baseMs / Math.Clamp(speed, 0.5, 2.0)));

    private void ApplyImageBackground(PluginSettings settings, bool isPreview, double zoom, BackgroundKind kind,
            bool introPass)
    {
        var token = WallpaperService.SnapshotToken;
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

        ApplyImagePresentation(settings, zoom, introPass);
    }

    private async Task LoadImageBackgroundAsync(PluginSettings settings, bool isPreview, string token,
            string modeKey, double radius, int kind)
    {
        var requestId = ++_wallpaperRequestId;
        _pendingImageToken = token;
        _pendingImageModeKey = modeKey;
        _pendingImageRadius = radius;
        _pendingImagePreview = isPreview;

        Bitmap? bitmap;
        try
        {
            bitmap = isPreview
                ? await WallpaperService.PreparePreviewAsync(settings)
                : await WallpaperService.PrepareForDisplayAsync(settings);
        }
        catch
        {
            bitmap = null;
        }

        if (requestId != _wallpaperRequestId || _disposed)
        {

            DisposeBitmapLater(bitmap);
            return;
        }

        _pendingImageToken = null;

        if (bitmap is null)
        {

            if (Plugin.Settings is { } fallback) ApplySolidColor(fallback, _introActive);
            return;
        }

        ReplaceTarget(bitmap);
        _appliedToken = token;
        _appliedImageModeKey = modeKey;
        _appliedBlurRadius = radius;
        _appliedImageFile = null;
        _lastKind = kind;

        if (!_introActive && _introCts is null)
        {
            TargetImage.Opacity = 1;

            PriorImage.Opacity = 0;
            DisposeFadingFrame();
        }
    }

    private void ApplyImagePresentation(PluginSettings settings, double zoom, bool introPass)
    {
        _targetScale.ScaleX = zoom;
        _targetScale.ScaleY = zoom;
        TargetImage.Stretch = Stretch.UniformToFill;
        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);

        if (introPass) return;

        SolidFill.Opacity = 1;

        if (_introCts is null)
            TargetImage.Opacity = _targetBitmap is not null ? 1 : 0;
    }

    private void ApplyCustomImage(PluginSettings settings, bool introPass)
    {
        _wallpaperRequestId++;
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
                ApplySolidColor(settings, introPass);
                return;
            }

            ReplaceTarget(bitmap);
            _appliedImageFile = settings.BackgroundImageFile;
        }

        _targetScale.ScaleX = BaseScaleFactor(settings);
        _targetScale.ScaleY = BaseScaleFactor(settings);
        TargetImage.Stretch = settings.BackgroundImageStretch switch
        {
            1 => Stretch.Uniform,
            2 => Stretch.Fill,
            _ => Stretch.UniformToFill,
        };

        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);
        if (introPass) return;

        SolidFill.Opacity = 1;
        TargetImage.Opacity = 1;
    }

    private void ApplySolidColor(PluginSettings settings, bool introPass)
    {
        _wallpaperRequestId++;
        _pendingImageToken = null;
        _pendingImageLoad = null;
        _appliedToken = null;
        _appliedImageModeKey = null;
        _appliedBlurRadius = double.NaN;

        ReplaceTarget(null);
        SolidFill.Background = GetSolidBrush(settings.BackgroundColor);
        if (!introPass)
        {

            TargetImage.Opacity = 0;
            SolidFill.Opacity = 1;
        }

        _targetScale.ScaleX = 1;
        _targetScale.ScaleY = 1;
        _appliedImageFile = null;
    }

    private static double BaseScaleFactor(PluginSettings settings)
            => Math.Clamp((settings.BaseLayer?.Scale ?? 100) / 100.0, 0.5, 2.0);

    private void ApplyLayerDecorations(PluginSettings settings, bool introPass)
    {
        var baseLayer = settings.BaseLayer;
        if (baseLayer is not null)
        {
            BaseGroup.Opacity = baseLayer.Opacity / 100.0;
            ApplyBrightnessOverlay(BaseBrightness, baseLayer.Brightness);
            ApplyTintOverlay(BaseTint, baseLayer.TintColor, baseLayer.TintStrength);
        }

        ApplyFilterLayer(settings, introPass);
    }

    private void ApplyFilterLayer(PluginSettings settings, bool introPass)
    {
        var layer = settings.FilterLayer;
        if (layer is null || !layer.Enabled)
        {
            FilterGroup.IsVisible = false;
            FilterGroup.Opacity = 0;
            return;
        }

        FilterGroup.IsVisible = true;
        _filterOpacity = Math.Clamp(layer.Opacity / 100.0, 0, 1);

        FilterGroup.Opacity = introPass ? 0 : _filterOpacity;

        var scale = Math.Clamp(layer.Scale / 100.0, 0.5, 2.0);
        _filterScale.ScaleX = scale;
        _filterScale.ScaleY = scale;

        ApplyBrightnessOverlay(FilterBrightness, layer.Brightness);
        ApplyTintOverlay(FilterTint, layer.TintColor, layer.TintStrength);

        if ((BackdropSourceKind)layer.SourceKind == BackdropSourceKind.SolidColor)
        {
            FilterColor.Background = GetSolidBrush(layer.Color);
            FilterColor.Opacity = 1;
            ClearImageSource(FilterImage);
            _filterBitmap = null;
            _filterFile = null;
        }
        else
        {
            FilterColor.Opacity = 0;
            EnsureFilterBitmap(layer);
        }

        EnsureTextureBitmap(layer.TextureFile, layer.TextureOpacity);
    }

    private void EnsureFilterBitmap(BackdropLayerSettings layer)
    {
        var file = layer.ImageFile;
        var radius = Math.Clamp(layer.BlurRadius, 0, 64);
        if (string.Equals(file, _filterFile, StringComparison.OrdinalIgnoreCase)
            && Math.Abs(radius - _filterBlurRadius) < 0.5
            && (string.IsNullOrWhiteSpace(file) || _filterBitmap is not null))
            return;

        _filterFile = file;
        _filterBlurRadius = radius;
        ClearImageSource(FilterImage);
        var decoded = DecodeBackdropFile(file);
        _filterBitmap = decoded;
        if (decoded is not null && radius >= 0.5)
        {

            var blurred = ImageBlur.Blur(decoded, radius);
            if (blurred is not null)
            {
                _filterBitmap = blurred;
                decoded.Dispose();
            }
        }
        FilterImage.Source = _filterBitmap;
        FilterImage.Opacity = _filterBitmap is null ? 0 : 1;
    }

    private void EnsureTextureBitmap(string? file, double opacity)
    {
        if (!string.Equals(file, _textureFile, StringComparison.OrdinalIgnoreCase))
        {
            _textureFile = file;
            ClearImageSource(FilterTexture);
            _textureBitmap = DecodeBackdropFile(file);
            FilterTexture.Source = _textureBitmap;
        }

        FilterTexture.Opacity = _textureBitmap is null
            ? 0
            : Math.Clamp(opacity / 100.0, 0, 1);
    }

    private Bitmap? DecodeBackdropFile(string? file)
    {
        var path = BackgroundImageStore.ResolvePath(file);
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            using var stream = File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, GetScreenPixelWidth(), BitmapInterpolationMode.HighQuality);
        }
        catch
        {
            return null;
        }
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

    private void ApplyVeil(double dim, bool animate)
    {
        var (color, opacity) = dim switch
        {
            < -0.5 => (Colors.Black, Math.Min(0.85, -dim / 100.0 * 0.85)),
            > 0.5 => (Colors.White, Math.Min(0.55, dim / 100.0 * 0.55)),
            _ => (Colors.Transparent, 0.0),
        };
        Veil.Background = GetVeilBrush(color);
        if (animate) SetFade(Veil, VeilFadeMs);
        Veil.Opacity = opacity;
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
            if (_introActive)
            {

                DisposeBitmapLater(previous);
            }
            else
            {

                DisposeFadingFrame();
                if (!ReferenceEquals(PriorImage.Source, previous)) ClearImageSource(PriorImage);
                _fadingBitmap = previous;
                PriorImage.Source = previous;
                PriorImage.Opacity = 1;
            }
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
        Veil.Transitions = null;

        var prior = PriorImage.Source;
        if (prior is not null) ClearImageSource(PriorImage);

        var fading = _fadingBitmap;
        _fadingBitmap = null;
        if (fading is not null && !ReferenceEquals(fading, prior)) DisposeBitmapLater(fading);

        PriorImage.Opacity = 0;
        FilterGroup.Opacity = FilterGroup.IsVisible ? _filterOpacity : 0;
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

    private SolidColorBrush GetVeilBrush(Color color)
    {
        if (_veilBrush is not null && _veilColor == color) return _veilBrush;
        _veilColor = color;
        _veilBrush = new SolidColorBrush(color);
        return _veilBrush;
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
        if (!_settingsHooked && Plugin.Settings is { } settings)
        {
            settings.PropertyChanged += OnSettingsChanged;
            _settingsHooked = true;
        }

        WallpaperService.SnapshotChanged -= OnWallpaperSnapshotChanged;
        WallpaperService.SnapshotChanged += OnWallpaperSnapshotChanged;
    }

    private void UnhookSignals()
    {
        if (_settingsHooked && Plugin.Settings is { } settings)
            settings.PropertyChanged -= OnSettingsChanged;
        _settingsHooked = false;

        WallpaperService.SnapshotChanged -= OnWallpaperSnapshotChanged;
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if ((e.PropertyName is nameof(PluginSettings.CurrentScreenZoom)
                or nameof(PluginSettings.CurrentScreenDim))
            && Plugin.Settings is { } settings)
        {
            Dispatcher.UIThread.Post(() => Apply(settings, _appliedIsPreview), DispatcherPriority.Background);
        }
    }

    private void OnWallpaperSnapshotChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_appliedOnce || Plugin.Settings is not { } settings) return;

        if (_introActive)
        {
            _pendingApply = true;

            Apply(settings, _appliedIsPreview);
            return;
        }

        Apply(settings, _appliedIsPreview);
    }

    public void ReleaseBitmaps()
    {

        _introActive = false;
        _pendingApply = false;
        _introGeneration++;
        StopIntroTimeline();
        _wallpaperRequestId++;
        _pendingImageToken = null;
        _pendingImageLoad = null;

        ClearImageSource(TargetImage);
        ClearImageSource(PriorImage);
        ClearImageSource(FilterImage);
        ClearImageSource(FilterTexture);
        _targetBitmap = null;
        _fadingBitmap = null;
        _filterBitmap = null;
        _textureBitmap = null;
        _filterFile = null;
        _textureFile = null;

        WallpaperCacheService.TrimMemoryCache();
    }
}
