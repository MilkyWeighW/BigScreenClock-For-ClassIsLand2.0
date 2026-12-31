using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Settings;

public partial class BackgroundExtrasPanel : UserControl
{
    private PluginSettings? _settings;

    public BackgroundExtrasPanel()
    {
        InitializeComponent();

        RefreshWallpaperButton.Click += RefreshWallpaper_Click;

        Loaded += (_, _) =>
        {
            HookSettings();
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            UnhookSettings();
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

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginSettings.BackgroundKind)
            or nameof(PluginSettings.BackgroundColor))
            Refresh();
    }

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

        if (isWallpaper || isCurrentScreen)
        {
            RefreshWallpaperButton.Content = isCurrentScreen ? "重新获取当前画面" : "重新获取壁纸";
            WallpaperHint.Text = isCurrentScreen
                ? "打开大屏时自动截取当前画面。"
                : "启动时自动获取，也可手动重新获取。";
            UpdateWallpaperStatus();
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

}
