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
    private double _animationProgress = 1;

    public double AnimationProgress => _animationProgress;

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
