using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.Views;

namespace LargeScreenClockRevived.Settings;

/// <summary>
/// 背景页签的补充面板：背景获取（手动刷新）+「当前画面」的显示参数。
///
/// 为什么做成自包含控件而不是往 SettingsPage 里再塞一堆成员：
/// 设置页已经很大，而这些内容只在特定背景类型下出现；
/// 面板自己从 <see cref="Plugin.Settings"/> 取数据、自己订阅变更，设置页只需要
/// 在「背景」分组里放一个 &lt;settings:BackgroundExtrasPanel/&gt; 即可，零接线。
///
/// 1.4.10 修订（第 3 档改为「当前画面」）：
/// - 「重新获取背景」按钮：只走 <see cref="WallpaperService.RequestRefresh"/> 这一条手动路径。
///   这一档拍的是「当前屏幕」；大屏正显示时截屏会拍到自己，服务会保留上一张并提示关掉大屏再刷新。
/// - 原先的「模糊方式（实时/静态）」下拉与「当前用的是丙烯还是 DWM」小字整套删除；
///   换成这一档专属的「景深放大」「压暗」两个滑块（写 CurrentScreenZoom / CurrentScreenDim，
///   只重绘不重新截屏）+ 一个共用的模糊半径滑块。
///
/// 所有失败路径都只改提示文字，不会影响已经打开的大屏。
/// </summary>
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

    /// <summary>
    /// 订阅设置变更：切档/改地址/改颜色/改这一档的显示参数时刷新显示。
    /// 进入视觉树才挂、离开就摘，避免页面被 CI 复用后旧实例一直活着。
    /// </summary>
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

    /// <summary>获取状态来自服务，页面收起时必须摘掉，否则旧面板会一直被事件牵着。</summary>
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

    /// <summary>按当前档位决定面板露出哪几段。</summary>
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

        // 面板自身只在需要补充说明的档位出现，其它背景类型保持原本的设置页布局
        IsVisible = isWallpaper || isCurrentScreen;
        WallpaperSection.IsVisible = isWallpaper || isCurrentScreen;
        CurrentScreenSection.IsVisible = isCurrentScreen;

        if (isWallpaper || isCurrentScreen)
        {
            RefreshWallpaperButton.Content = isCurrentScreen ? "重新获取当前画面" : "重新获取壁纸";
            WallpaperHint.Text = isCurrentScreen
                ? "「当前画面」拍的是获取那一刻整个屏幕的样子（不是桌面壁纸文件）：插件启动、ClassIsland 更换主题色、" +
                  "点按钮时各取一次，之后固定不变；之后的缩放/压暗只改显示，不会重新截屏。"
                : "插件启动、ClassIsland 更换主题色时会自动重新获取一次；桌面壁纸换了要点「重新获取壁纸」。";
            UpdateWallpaperStatus();
        }

        if (isCurrentScreen)
        {
            CurrentScreenHint.Text = WallpaperService.HasCurrentScreenImage
                ? "已有当前画面截图；改下面的参数只重绘，不会重新截屏。"
                : "还没有截到当前画面：请先关掉大屏（如果正开着）再点上面的「重新获取当前画面」。";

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

    /// <summary>「重新获取背景」：只走手动这一条允许的触发路径；这一档会重新截屏。</summary>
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

    /// <summary>景深放大：只写设置，由背景层立即重绘（SizeTransform 缩放），不会重新截屏。</summary>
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

    /// <summary>压暗：只写设置，由背景层的明暗遮罩立即重绘，不会重新截屏。</summary>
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

    /// <summary>
    /// 模糊半径：与壁纸共用 <see cref="PluginSettings.WallpaperBlurRadius"/>。
    /// 背景层按新半径对「已经取到的」当前画面重新模糊——不会重新截屏（第 11 条）。
    /// </summary>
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

    /// <summary>刷新按钮可用性与上次获取结果（小字）。</summary>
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

    /// <summary>压暗的显示文案：与设置页「背景明暗」同一种说法（负值压暗、正值提亮、0 不调）。</summary>
    private static string DescribeDim(double value) => value switch
    {
        > 0.5 => "提亮 " + value.ToString("0") + "%",
        < -0.5 => "压暗 " + (-value).ToString("0") + "%",
        _ => "不调",
    };

}