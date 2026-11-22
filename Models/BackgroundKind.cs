namespace LargeScreenClockRevived.Models;

/// <summary>
/// 大屏背景类型。取值与 <see cref="PluginSettings.BackgroundKind"/> 的整数值一致。
///
/// 五种类型背后是同一层 <c>Views.BackgroundLayer</c>，只是它往上铺的东西不同：
/// 壁纸 = 当前桌面壁纸（景深放大 + 模糊），纯色 = 一条底色，自定义图片 = 用户导入的那张图，
/// 当前画面 = 获取时截屏做成的固定模糊底图，网页 = 下层 WebView2 窗口。
/// </summary>
public enum BackgroundKind
{
    /// <summary>提取当前桌面壁纸（默认）。动态壁纸也按它的静态图处理。</summary>
    Wallpaper = 0,

    /// <summary>纯色背景，颜色取 <see cref="PluginSettings.BackgroundColor"/>。</summary>
    SolidColor = 1,

    /// <summary>自定义图片，文件是 <see cref="PluginSettings.BackgroundImageFile"/>。</summary>
    CustomImage = 2,

    /// <summary>
    /// 当前画面：在「获取」的那一刻把整个屏幕截下来，做成一张固定的大幅模糊底图铺在大屏后面
    /// （不是取桌面壁纸，拍的是当时屏幕上真实显示的东西——桌面图标、打开的窗口、别的程序都算）。
    ///
    /// 1.4.10 修订：不再有「实时」动模糊。原先的丙烯 / DWM blur-behind 两套动态实现整套删掉，
    /// 这一档就是一张静态图，配景深放大（<see cref="PluginSettings.CurrentScreenZoom"/>）
    /// 与压暗（<see cref="PluginSettings.CurrentScreenDim"/>）；要更新就点「重新获取」。
    /// </summary>
    CurrentScreen = 3,

    /// <summary>
    /// 网页背景：用 Edge WebView2 在独立的下层窗口里显示 <see cref="PluginSettings.BackgroundWebUrl"/>，
    /// 大屏窗口保持透明，组件叠在网页之上。WebView2 运行时不在了就自动退回纯色。
    /// </summary>
    WebPage = 4,
}
