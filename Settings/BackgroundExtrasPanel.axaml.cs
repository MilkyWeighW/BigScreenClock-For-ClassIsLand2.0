using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.Views;

namespace LargeScreenClockRevived.Settings;

public partial class BackgroundExtrasPanel : UserControl
{
    private PluginSettings? _settings;
    private bool _updatingZoom;
    private bool _updatingDim;
    private bool _updatingBlurRadius;
    private bool _servicesHooked;

    public BackgroundExtrasPanel()
    {
        InitializeComponent();

        RefreshWallpaperButton.Click += RefreshWallpaper_Click;

        ZoomSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty) OnZoomChanged();
        };
        DimSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty) OnDimChanged();
        };
        BlurRadiusSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty) OnBlurRadiusChanged();
        };

        Loaded += (_, _) =>
        {
            HookSettings();
            HookServiceEvents();
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            UnhookSettings();
            UnhookServiceEvents();
        };
    }

    private void HookSettings()
    {
        var settings = Plugin.Settings;
        if (settings is null) return;
        if (ReferenceEquals(settings, _settings)) return;

        UnhookSettings();
        _settings = settings;
        _settings.PropertyChanged += OnSettingsChanged;
    }

    private void UnhookSettings()
    {
        if (_settings is not null)
            _settings.PropertyChanged -= OnSettingsChanged;
        _settings = null;
    }

    private void HookServiceEvents()
    {
        if (_servicesHooked) return;
        _servicesHooked = true;
        WallpaperService.RefreshStateChanged += OnRefreshStateChanged;
        WallpaperService.SnapshotChanged += OnSnapshotChanged;
    }

    private void UnhookServiceEvents()
    {
        if (!_servicesHooked) return;
        _servicesHooked = false;
        WallpaperService.RefreshStateChanged -= OnRefreshStateChanged;
        WallpaperService.SnapshotChanged -= OnSnapshotChanged;
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginSettings.BackgroundKind)
            or nameof(PluginSettings.BackgroundColor)
            or nameof(PluginSettings.CurrentScreenZoom)
            or nameof(PluginSettings.CurrentScreenDim)
            or nameof(PluginSettings.WallpaperBlurRadius))
            Refresh();
    }

    private void OnRefreshStateChanged(object? sender, EventArgs e) => UpdateWallpaperStatus();

    private void OnSnapshotChanged(object? sender, EventArgs e) => UpdateWallpaperStatus();

    private void Refresh()
    {
        var settings = _settings;
        if (settings is null)
        {
            IsVisible = false;
            return;
        }

        var kind = (BackgroundKind)settings.BackgroundKind;
        var isWallpaper = kind == BackgroundKind.Wallpaper;
        var isCurrentScreen = kind == BackgroundKind.CurrentScreen;

        IsVisible = isWallpaper || isCurrentScreen;
        WallpaperSection.IsVisible = isWallpaper || isCurrentScreen;
        CurrentScreenSection.IsVisible = isCurrentScreen;

        if (isWallpaper || isCurrentScreen)
        {
            RefreshWallpaperButton.Content = isCurrentScreen ? "重新获取当前画面" : "重新获取壁纸";
            WallpaperHint.Text = isCurrentScreen
                ? "打开大屏时自动截取当前画面。"
                : "启动或主题色变化时自动刷新。";
            UpdateWallpaperStatus();
        }

        if (isCurrentScreen)
        {
            CurrentScreenHint.Text = WallpaperService.HasCurrentScreenImage
                ? "已有画面。"
                : "关闭大屏后获取。";

            _updatingZoom = true;
            try
            {
                ZoomSlider.Value = Math.Clamp(settings.CurrentScreenZoom, 1.0, 1.8);
                ZoomText.Text = settings.CurrentScreenZoom.ToString("0.00") + "×";
            }
            finally { _updatingZoom = false; }

            _updatingDim = true;
            try
            {
                DimSlider.Value = Math.Clamp(settings.CurrentScreenDim, -100, 100);
                DimText.Text = DescribeDim(settings.CurrentScreenDim);
            }
            finally { _updatingDim = false; }

            _updatingBlurRadius = true;
            try
            {
                BlurRadiusSlider.Value = Math.Clamp(settings.WallpaperBlurRadius, 0, 64);
                BlurRadiusText.Text = settings.WallpaperBlurRadius.ToString("0");
            }
            finally { _updatingBlurRadius = false; }
        }

    }

    private void RefreshWallpaper_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            WallpaperService.RequestRefresh(WallpaperRefreshReason.Manual);
        }
        catch (Exception ex)
        {
            WallpaperStatusText.Text = "重新获取失败：" + ex.Message;
            return;
        }

        UpdateWallpaperStatus();
    }

    private void OnZoomChanged()
    {
        if (_updatingZoom || _settings is null) return;

        var value = Math.Round(ZoomSlider.Value, 2);
        if (Math.Abs(_settings.CurrentScreenZoom - value) < 0.001) return;

        try
        {
            _settings.CurrentScreenZoom = value;
            ZoomText.Text = value.ToString("0.00") + "×";
        }
        catch (Exception ex)
        {
            CurrentScreenHint.Text = "调整景深放大失败：" + ex.Message;
        }
    }

    private void OnDimChanged()
    {
        if (_updatingDim || _settings is null) return;

        var value = Math.Round(DimSlider.Value);
        if (Math.Abs(_settings.CurrentScreenDim - value) < 0.01) return;

        try
        {
            _settings.CurrentScreenDim = value;
            DimText.Text = DescribeDim(value);
        }
        catch (Exception ex)
        {
            CurrentScreenHint.Text = "调整压暗失败：" + ex.Message;
        }
    }

    private void OnBlurRadiusChanged()
    {
        if (_updatingBlurRadius || _settings is null) return;

        var value = Math.Round(BlurRadiusSlider.Value);
        if (Math.Abs(_settings.WallpaperBlurRadius - value) < 0.01) return;

        try
        {
            _settings.WallpaperBlurRadius = value;
            BlurRadiusText.Text = value.ToString("0");
        }
        catch (Exception ex)
        {
            CurrentScreenHint.Text = "调整模糊半径失败：" + ex.Message;
        }
    }

    private void UpdateWallpaperStatus()
    {
        var busy = WallpaperService.IsRefreshing;
        RefreshWallpaperButton.IsEnabled = !busy;

        if (busy)
        {
            var currentScreen = _settings is not null
                                && (BackgroundKind)_settings.BackgroundKind == BackgroundKind.CurrentScreen;
            WallpaperStatusText.Text = currentScreen ? "正在重新获取当前画面…" : "正在重新获取壁纸…";
            return;
        }

        var last = WallpaperService.LastRefreshUtc;
        var summary = WallpaperService.LastRefreshSummary;
        WallpaperStatusText.Text = last is { } time
            ? summary + "（" + time.ToString("HH:mm:ss") + "）"
            : summary;
    }

    private static string DescribeDim(double value) => value switch
    {
        > 0.5 => "提亮 " + value.ToString("0") + "%",
        < -0.5 => "压暗 " + (-value).ToString("0") + "%",
        _ => "不调",
    };

}
