using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Views;

/// <summary>
/// 窗口的「背景模式」接线（1.4.0.0 起；1.4.10 修订后只做两件事）：
/// 背景与组件分两条渲染路径之后，背景的一部分能力不在 Avalonia 的可视树里——
///
/// 1. 让大屏窗口始终是透明窗口：底色由 <see cref="BackgroundLayer"/> 自己铺
///    （纯色 / 自定义图片 / 壁纸 / 当前画面都是本地绘制），窗口只负责别挡着它。
/// 2. 背景类型是「网页」时让 <see cref="WebBackgroundService"/> 把下层网页窗口挂到大屏窗口下面。
///
/// 1.4.10 修订：第 3 档从「实时模糊」改成静态的「当前画面」（截屏 + 模糊位图），
/// 原先的丙烯材质（AcrylicBlur 透明级别）与 Windows DWM blur-behind 两套动态实现整套删除；
/// 窗口侧不再申请透明级别、开关 DWM，也不再记录「当前用的是哪种后端」。
///
/// 任何一步失败都只回退到纯色背景，绝不让大屏起不来。
/// </summary>
public partial class FullScreenClockWindow
{
    private WebBackgroundService? _webBackground;
    private PluginSettings? _backgroundSettings;
    private bool _backgroundHooked;
    private bool _syncingBackgroundMode;

    /// <summary>
    /// 大屏窗口只需要「透明」这一种级别：网页档要把下层 WebView2 窗口透出来，
    /// 其余档的底色都由背景层自己画。不再需要 AcrylicBlur。
    /// </summary>
    private static readonly WindowTransparencyLevel[] TransparentHint =
    {
        WindowTransparencyLevel.Transparent,
    };

    /// <summary>
    /// 挂上背景模式的全部钩子。构造末尾调用一次（窗口是复用实例，不需要每次显示都重挂）。
    /// </summary>
    private void HookBackgroundModes()
    {
        if (_backgroundHooked) return;
        _backgroundHooked = true;

        // 透明窗口必须在第一次显示前就定下来：平台侧可能要按这个重建窗口。
        // 底色不靠窗口画——BackgroundLayer 永远铺一层底（背景色或位图），
        // 所以这里透明不会变成「看桌面」。
        TransparencyLevelHint = TransparentHint;
        Background = Brushes.Transparent;

        _backgroundSettings = Plugin.Settings;

        Opened += (_, _) => SyncBackgroundMode();
        Closed += (_, _) => ReleaseBackgroundMode();

        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
            {
                if (IsVisible) SyncBackgroundMode();
                else ReleaseBackgroundBitmaps();
            }
            else if (e.Property == WindowStateProperty)
            {
                SyncBackgroundMode();
            }
            else if (e.Property == TopLevel.ActualTransparencyLevelProperty)
            {
                // 透明级别是平台异步给的（Opened 之后才落定）：网页档据此判断要透明还是退背景色。
                SyncBackgroundMode();
            }
        };

        if (_backgroundSettings is not null)
            _backgroundSettings.PropertyChanged += OnBackgroundSettingChanged;
    }

    private void OnBackgroundSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 「当前画面」的放大/压暗只影响背景层画什么，窗口这边不用动；
        // 这里只关心会改变窗口模式的项（网页档的地址与兜底底色）。
        if (e.PropertyName is nameof(PluginSettings.BackgroundKind)
            or nameof(PluginSettings.BackgroundWebUrl)
            or nameof(PluginSettings.BackgroundWebFile)
            or nameof(PluginSettings.BackgroundColor))
        {
            SyncBackgroundMode();
        }
    }

    /// <summary>按当前背景类型把窗口切成「透明 + 本地绘制」或「透明 + 下层网页窗口」两种模式之一。</summary>
    private void SyncBackgroundMode()
    {
        // 设置透明级别会同步触发 ActualTransparencyLevel 变化，再回调进来：这里挡一层重入
        if (_syncingBackgroundMode) return;
        _syncingBackgroundMode = true;
        try
        {
            SyncBackgroundModeCore();
        }
        catch
        {
            // 背景模式失败只影响「有多好看」，绝不影响大屏本身
        }
        finally
        {
            _syncingBackgroundMode = false;
        }
    }

    private void SyncBackgroundModeCore()
    {
        if (!IsVisible) return;

        var settings = _backgroundSettings ?? Plugin.Settings;
        var kind = (BackgroundKind)(settings?.BackgroundKind ?? (int)BackgroundKind.Wallpaper);
        var wantsPassthrough = kind == BackgroundKind.WebPage;

        // 0) 透明窗口不一定每个平台/主题都能真的生效（远程桌面、禁用 DWM、某些显卡驱动会回退）。
        //    网页档的「背景」不在 Avalonia 里画：拿不到任何透明级别就只剩一片黑/直接看桌面，
        //    必须退回背景色兜底，并收掉可能半建好的下层网页窗口。
        if (wantsPassthrough && ActualTransparencyLevel == WindowTransparencyLevel.None)
        {
            Background = new SolidColorBrush(ParseBackgroundColor());
            try { _webBackground?.Detach(); } catch { }
            _webBackground = null;
            return;
        }

        // 其余档（含「当前画面」）：底色全部由 BackgroundLayer 铺（当前画面是本地模糊位图），
        // 窗口保持透明，留白处才能看到背景色而不是桌面。
        Background = Brushes.Transparent;

        // 1) 网页背景：下面挂一个独立的 WebView2 窗口；其它档一律收掉。
        try
        {
            if (kind == BackgroundKind.WebPage && Plugin.Settings is { } webSettings)
            {
                if (_webBackground is null) _webBackground = new WebBackgroundService();
                _webBackground.Attach(this);
                _webBackground.Sync(webSettings);
            }
            else
            {
                _webBackground?.Detach();
                _webBackground = null;
            }
        }
        catch
        {
            // 同步网页失败：把可能半建好的下层窗口收掉，别留一个孤儿 Edge 窗口
            try { _webBackground?.Detach(); } catch { }
            _webBackground = null;
        }
    }

    /// <summary>
    /// 大屏隐藏（不是关闭）时把背景占着的整屏位图交掉：壁纸缓存降到弱引用层、当前画面的截图/模糊中间图释放。
    /// 这是「长时运行不涨内存」的关键一步——隐藏后可能一整夜不再显示，没必要把几十 MB 位图攥着。
    /// 下次显示时 Apply 会重新取图（获取结果的主副本还在，通常不用重新读盘/重新截屏）。
    /// </summary>
    private void ReleaseBackgroundBitmaps()
    {
        try
        {
            Surface?.Background?.ReleaseBitmaps();
        }
        catch
        {
            // 释放失败不影响下次重建
        }
    }

    /// <summary>兜底底色：解析设置里的 BackgroundColor，失败就用黑色（与改造前默认一致）。</summary>
    private Color ParseBackgroundColor()
    {
        try
        {
            return Avalonia.Media.Color.Parse(Plugin.Settings?.BackgroundColor ?? "#000000");
        }
        catch
        {
            return Avalonia.Media.Colors.Black;
        }
    }

    /// <summary>窗口关闭/退出时把网页下层窗口收掉（背景资源不跟着窗口一起漏）。</summary>
    private void ReleaseBackgroundMode()
    {
        try
        {
            _webBackground?.Detach();
        }
        catch
        {
        }

        _webBackground = null;

        if (_backgroundSettings is not null)
        {
            _backgroundSettings.PropertyChanged -= OnBackgroundSettingChanged;
            _backgroundSettings = null;
        }
    }
}
