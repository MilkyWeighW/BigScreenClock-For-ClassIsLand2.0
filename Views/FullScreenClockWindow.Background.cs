using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Views;

/// <summary>
/// 窗口的「背景模式」接线（1.5.1 起只做一件事：保持窗口透明，底色全部由 BackgroundLayer 画）。
///
/// 1.4.10 起背景与组件分两条渲染路径：底色（纯色 / 自定义图片 / 壁纸 / 当前画面）都由
/// <see cref="BackgroundLayer"/> 本地绘制，窗口只负责别挡着它。
/// 1.5.1：网页背景（WebView2）整套删除，窗口不再有「下层网页窗口」这条分支。
/// </summary>
public partial class FullScreenClockWindow
{
    private PluginSettings? _backgroundSettings;
    private bool _backgroundHooked;
    private bool _syncingBackgroundMode;

    /// <summary>
    /// 大屏窗口只需要「透明」这一种级别：底色由背景层自己画，窗口不能盖住它。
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
                SyncBackgroundMode();
            }
        };

        if (_backgroundSettings is not null)
            _backgroundSettings.PropertyChanged += OnBackgroundSettingChanged;
    }

    private void OnBackgroundSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 只有会改变窗口模式的项才需要重新同步（背景类型 / 兜底底色）。
        if (e.PropertyName is nameof(PluginSettings.BackgroundKind)
            or nameof(PluginSettings.BackgroundColor))
        {
            SyncBackgroundMode();
        }
    }

    /// <summary>窗口始终保持透明：底色由背景层铺满，留白处看到的是背景层的底色而不是桌面。</summary>
    private void SyncBackgroundMode()
    {
        // 设置透明级别会同步触发 ActualTransparencyLevel 变化，再回调进来：这里挡一层重入。
        if (_syncingBackgroundMode) return;
        _syncingBackgroundMode = true;
        try
        {
            if (!IsVisible) return;
            Background = Brushes.Transparent;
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

    /// <summary>窗口关闭/退出时摘掉设置订阅（背景资源不跟着窗口一起漏）。</summary>
    private void ReleaseBackgroundMode()
    {
        if (_backgroundSettings is not null)
        {
            _backgroundSettings.PropertyChanged -= OnBackgroundSettingChanged;
            _backgroundSettings = null;
        }
    }
}
