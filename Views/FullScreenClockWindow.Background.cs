using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Views;

/// <summary>
/// 窗口的「背景模式」接线（1.4.0.0 起；1.4.10 加实时/静态分流）：
/// 背景与组件分两条渲染路径之后，背景的一部分能力不在 Avalonia 的可视树里——
/// 实时模糊优先走 Avalonia 丙烯材质（窗口 AcrylicBlur 透明级别），不可用才回退 DWM；
/// 静态模糊直接由 <see cref="BackgroundLayer"/> 铺一张固定模糊图；网页背景走独立的 WebView2 下层窗口。
///
/// 这里只做四件事：
/// 1. 让大屏窗口始终是透明窗口（底色由 <see cref="BackgroundLayer"/> 自己铺，留白处才是背景色）；
/// 2. 实时模糊时给窗口要 AcrylicBlur 透明级别；拿不到就回退 DWM 的 blur-behind；
/// 3. 背景类型是「网页」时让 <see cref="WebBackgroundService"/> 把下层网页窗口挂到大屏窗口下面；
/// 4. 把最终用的后端记到 <see cref="AcrylicBackdropService"/>，设置页据此显示当前用的是哪一种。
///
/// 任何一步失败都只回退到纯色背景，绝不让大屏起不来。
/// </summary>
public partial class FullScreenClockWindow
{
    private WebBackgroundService? _webBackground;
    private PluginSettings? _backgroundSettings;
    private bool _backgroundHooked;
    private bool _syncingBackgroundMode;

    /// <summary>上一次设过的透明级别提示（只在真的变了的时候改，避免窗口反复重建合成层）。</summary>
    private bool? _hintWantsAcrylic;

    private static readonly WindowTransparencyLevel[] TransparentHint =
    {
        WindowTransparencyLevel.Transparent,
    };

    /// <summary>
    /// 丙烯优先：先要 AcrylicBlur；平台不支持时列表里的 Transparent 兜住，窗口仍可透明，
    /// 随后 <see cref="SyncBackgroundMode"/> 看到 ActualTransparencyLevel 不是 AcrylicBlur 就挂 DWM。
    /// </summary>
    private static readonly WindowTransparencyLevel[] AcrylicHint =
    {
        WindowTransparencyLevel.AcrylicBlur,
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
        // 底色不靠窗口画——BackgroundLayer 永远铺一层 BackgroundColor 作为底，
        // 所以这里透明不会变成「看桌面」。
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;

        _backgroundSettings = Plugin.Settings;

        // 构造时按当前设置先要一次合适的透明级别；之后 SyncBackgroundMode 只在变化时改
        ApplyTransparencyHint(WantsLiveBlur());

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
                // AcrylicBlur 是平台异步给的：级别落定/变化后重新判一次丙烯还是 DWM
                SyncBackgroundMode();
            }
        };

        if (_backgroundSettings is not null)
            _backgroundSettings.PropertyChanged += OnBackgroundSettingChanged;
    }

    private void OnBackgroundSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginSettings.BackgroundKind)
            or nameof(PluginSettings.BackgroundBlurMode)
            or nameof(PluginSettings.BackgroundWebUrl)
            or nameof(PluginSettings.BackgroundColor))
        {
            SyncBackgroundMode();
        }
    }

    private bool WantsLiveBlur()
    {
        var settings = _backgroundSettings ?? Plugin.Settings;
        return settings is not null
               && (BackgroundKind)settings.BackgroundKind == BackgroundKind.NativeBlur
               && settings.BackgroundBlurMode == 0;
    }

    /// <summary>按当前是否需要实时模糊去要透明级别；返回 true 表示这次真的改了（调用方可以补一拍重判）。</summary>
    private bool ApplyTransparencyHint(bool wantsAcrylic)
    {
        if (_hintWantsAcrylic == wantsAcrylic) return false;
        _hintWantsAcrylic = wantsAcrylic;

        try
        {
            TransparencyLevelHint = wantsAcrylic ? AcrylicHint : TransparentHint;
            return true;
        }
        catch
        {
            // 平台不接受这个提示：保持原来的透明级别，后面按实际级别回退 DWM/纯色
            return false;
        }
    }

    /// <summary>透明级别切换是异步的：稍后再判一次，避免平台晚给 AcrylicBlur 时一直按 DWM 跑。</summary>
    private async Task RecheckBackgroundModeAsync()
    {
        try { await Task.Delay(400); } catch { }
        try { Dispatcher.UIThread.Post(SyncBackgroundMode, DispatcherPriority.Background); } catch { }
    }

    /// <summary>按当前背景类型把窗口切成「纯 Avalonia / 丙烯 / DWM / 网页下层窗口」几种模式之一。</summary>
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
        var blurMode = settings?.BackgroundBlurMode ?? 0;
        var liveBlur = kind == BackgroundKind.NativeBlur && blurMode == 0;
        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;

        // 0) 透明窗口不一定每个平台/主题都能真的生效（远程桌面、禁用 DWM、某些显卡驱动会回退）。
        //    这些档的「背景」不在 Avalonia 里画：拿不到任何透明级别就只剩一片黑，必须自己兜底成背景色。
        var wantsPassthrough = kind == BackgroundKind.WebPage || liveBlur;
        var hintChanged = ApplyTransparencyHint(liveBlur);
        if (hintChanged)
        {
            // 级别切换是异步的（AcrylicBlur 尤其）：下一拍 + 约 400ms 后各再判一次，
            // 免得平台晚给级别时一直停在 DWM 判断上（第二次 hint 不变，不会再排队）。
            Dispatcher.UIThread.Post(SyncBackgroundMode, DispatcherPriority.Background);
            _ = RecheckBackgroundModeAsync();
        }

        var transparent = ActualTransparencyLevel != WindowTransparencyLevel.None;
        if (wantsPassthrough && !transparent)
        {
            Background = new SolidColorBrush(ParseBackgroundColor());
            try { _webBackground?.Detach(); } catch { }
            _webBackground = null;
            if (handle != IntPtr.Zero)
            {
                try { NativeBlur.TryEnable(handle, false); } catch { }
            }

            AcrylicBackdropService.Report(BackgroundBlurBackend.None);
            return;
        }

        // 1) 实时模糊：丙烯（Avalonia 合成器）优先，拿不到 AcrylicBlur 透明级别才开 DWM。
        var acrylicActive = liveBlur && ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur;
        var wantDwm = liveBlur && !acrylicActive;
        var dwmEnabled = false;

        if (handle != IntPtr.Zero)
        {
            try
            {
                // 关的时候也调用一次，清理上一档可能开着的 DWM 模糊
                dwmEnabled = NativeBlur.TryEnable(handle, wantDwm, 0x99000000);
            }
            catch
            {
                // 原生模糊失败就退纯色，不影响大屏
            }
        }

        // 两条实时模糊路线都不可用：窗口自己铺背景色兜底（BackgroundLayer 这档不画位图，
        // 不兜底就会直接透出未模糊的桌面）。
        Background = liveBlur && !acrylicActive && !dwmEnabled
            ? new SolidColorBrush(ParseBackgroundColor())
            : Brushes.Transparent;

        if (liveBlur)
        {
            AcrylicBackdropService.Report(acrylicActive
                ? BackgroundBlurBackend.Acrylic
                : dwmEnabled
                    ? BackgroundBlurBackend.Dwm
                    : BackgroundBlurBackend.None);

            // 级别晚到时背景层已经按旧级别画过一次：让它只重判丙烯图层（不重演开屏时间线）
            try
            {
                if (settings is not null) Surface?.Background?.RefreshLiveBlurBackend(settings);
            }
            catch
            {
                // 背景层还没接上：等它自己的 Apply 再判
            }
        }
        else if (kind == BackgroundKind.NativeBlur)
            AcrylicBackdropService.Report(BackgroundBlurBackend.Static);
        else
            AcrylicBackdropService.Report(BackgroundBlurBackend.None);

        // 2) 网页背景：下面挂一个独立的 WebView2 窗口；其它档一律收掉。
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
    /// 大屏隐藏（不是关闭）时把背景占着的整屏位图交掉：壁纸缓存降到弱引用层、截图/模糊中间图释放。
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

    /// <summary>窗口关闭/退出时把原生模糊和网页窗口都收掉（背景资源不跟着窗口一起漏）。</summary>
    private void ReleaseBackgroundMode()
    {
        try
        {
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle != IntPtr.Zero) NativeBlur.TryEnable(handle, false);
        }
        catch
        {
        }

        try
        {
            _webBackground?.Detach();
        }
        catch
        {
        }

        _webBackground = null;
        AcrylicBackdropService.Report(BackgroundBlurBackend.None);

        if (_backgroundSettings is not null)
        {
            _backgroundSettings.PropertyChanged -= OnBackgroundSettingChanged;
            _backgroundSettings = null;
        }
    }
}
