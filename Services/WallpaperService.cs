using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Views;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.UI.WindowsAndMessaging;

namespace LargeScreenClockRevived.Services;

/// <summary>「获取/重新获取背景」的三种触发来源（1.4.10 第 10 条）。</summary>
public enum WallpaperRefreshReason
{
    /// <summary>插件随 ClassIsland 启动加载时的一次性获取（a）。</summary>
    Startup,

    /// <summary>监听到 ClassIsland 更换主题/强调色（b）。</summary>
    ThemeChanged,

    /// <summary>用户在设置页点「重新获取壁纸 / 重新获取当前画面」（c）。</summary>
    Manual,
}

/// <summary>
/// 「获取 → 处理 → 出图」的唯一入口（1.4.10 第 10/11/12 条）。
///
/// 两种图像来源：桌面壁纸文件（<see cref="BackgroundKind.Wallpaper"/>）与
/// 「当前画面」截屏（<see cref="BackgroundKind.CurrentScreen"/>，拍的是那一刻屏幕上的东西，
/// **不是**读壁纸文件）。两者共用同一套取图触发与同一条 a1 降采样规则。
///
/// 关键约定：
/// 1. **只由三种方式触发获取**：启动（<see cref="EnsureStartupRefresh"/>）、CI 主题/强调色变化
///    （<see cref="EnsureThemeWatch"/> 的订阅）、用户手动刷新（<see cref="RequestRefresh"/>）。
///    打开大屏、切背景档、改模糊半径/景深放大/压暗、每秒刷新循环、窗口 Show 都不会走这里重新取图。
/// 2. 每次获取完成后由 <see cref="WallpaperCacheService.ReplaceSnapshot"/> 整体换掉旧槽位、
///    清掉旧的处理结果与磁盘缓存，所以不会出现「换了壁纸还显示旧图」。
/// 3. 处理收敛在 <see cref="PrepareForDisplayAsync"/> / <see cref="PreparePreviewAsync"/> 两个入口：
///    a1（原图短边 ≥ 2K 且模糊半径 > 14px）降采样到 1.5K 当最终使用图，再出 20% 预览；
///    否则原图直接当最终使用图，预览仍是它的 20%。改模糊半径只对已获取的图重新烘，
///    不会重新截屏、也不会重新读系统壁纸。
///
/// 壁纸来源按可靠性排序（沿用 1.4.0.0 的实现）：
/// 1. <c>SystemParametersInfo(SPI_GETDESKWALLPAPER)</c>：系统记的静态壁纸路径；
/// 2. 注册表 <c>HKCU\Control Panel\Desktop</c> 的 <c>Wallpaper</c> 值。
/// 两个都拿不到就返回 null，由调用方退回纯色背景。
/// 所有路径 try/catch：读不到/解不出最多是「没有背景图」，绝不影响大屏与设置页。
/// </summary>
public static class WallpaperService
{
    /// <summary>「2K」按短边判定：短边 ≥ 1440 才算 2K。</summary>
    private const int TwoKShortSide = 1440;

    /// <summary>「1.5K」按短边判定：短边 1080。</summary>
    private const int OneAndHalfKShortSide = 1080;

    /// <summary>只有模糊半径 &gt; 14px 时降采样才有意义：半径小的时候降采样只会让画面变糊。</summary>
    private const double LargeBlurRadius = 14.0;

    private const int WallpaperPathCapacity = 1024;

    private const string DesktopKeyPath = @"Control Panel\Desktop";
    private const string WallpaperValueName = "Wallpaper";

    // ===== 获取状态 =====

    private static readonly object StateGate = new();

    /// <summary>获取任务的串行化：同一时刻只跑一个，期间再来的请求合并成「末尾再跑一次」。</summary>
    private static Task? _worker;

    private static bool _pendingRefresh;
    private static WallpaperRefreshReason _pendingReason;
    private static bool _startupRequested;
    private static bool _busy;
    private static string _lastSummary = "尚未获取壁纸";
    private static DateTime? _lastRefreshUtc;
    private static string _snapshotToken = "";

    // ===== 主题色订阅状态 =====

    private static readonly object WatchGate = new();
    private static bool _watching;
    private static bool _themeRefreshQueued;
    private static string? _lastAccent;
    private static ThemeVariant? _lastThemeVariant;
    private static DispatcherTimer? _themeDebounce;

    /// <summary>一次「获取」完成（槽位已整体换新）。大屏背景层与设置页预览收到后重新取图。</summary>
    public static event EventHandler? SnapshotChanged;

    /// <summary>获取开始/结束（设置页用来显示「正在重新获取…」并禁用按钮）。</summary>
    public static event EventHandler? RefreshStateChanged;

    /// <summary>当前这次获取的代数标记；背景层拿它判断手里那张图是不是已经过期。</summary>
    public static string SnapshotToken
    {
        get { lock (StateGate) return _snapshotToken; }
    }

    /// <summary>
    /// 是否已经取到「当前画面」的截图。设置页用它区分「已有底图，改参数只重绘」与
    /// 「还没截过，要先点重新获取」，避免用户在空白预览上猜。
    /// </summary>
    public static bool HasCurrentScreenImage
        => WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.CurrentScreen2);

    /// <summary>是否正在获取。</summary>
    public static bool IsRefreshing
    {
        get { lock (StateGate) return _busy; }
    }

    /// <summary>上一次获取的结果描述（设置页小字提示用）。</summary>
    public static string LastRefreshSummary
    {
        get { lock (StateGate) return _lastSummary; }
    }

    /// <summary>上一次获取完成的时间；还没获取过是 null。</summary>
    public static DateTime? LastRefreshUtc
    {
        get { lock (StateGate) return _lastRefreshUtc; }
    }

    /// <summary>
    /// 插件启动时调一次（<c>Plugin.Initialize</c> 里显式调用）。幂等：重复调用不会再取一次壁纸。
    /// </summary>
    public static void EnsureStartupRefresh()
    {
        EnsureThemeWatch();

        lock (StateGate)
        {
            if (_startupRequested) return;
            _startupRequested = true;
        }

        QueueRefresh(WallpaperRefreshReason.Startup);

        // 插件 Initialize 可能早于 Avalonia Application 就绪：主题订阅挂不上就低频重试，
        // 不然后面 CI 换主题色时不会重新获取背景图（第 10 条 b）。
        _ = RetryThemeWatchAsync();
    }

    /// <summary>
    /// 点开大屏时截一张屏，作为「当前画面」这一档的固定底图。
    ///
    /// 用户明确要求：这一档**不受**「只有三种取图时机」的约束——「点开时钟时直接截屏处理即可」。
    /// 因此它既不在启动时取、也不跟着 CI 换主题色取，每次 Show 都重新拍一张。
    ///
    /// 必须在窗口 <c>Show()</c> **之前**调用，否则拍到的就是大屏自己。
    /// 截屏在调用线程上同步完成（和开屏过渡那张垫底截图同一时机），降采样与烘焙丢线程池。
    /// </summary>
    public static void CaptureCurrentScreenForShow()
    {
        var settings = Plugin.Settings;
        if (settings is null) return;
        if ((BackgroundKind)settings.BackgroundKind != BackgroundKind.CurrentScreen) return;

        var screen = ScreenCaptureService.GetPrimaryScreenPixelSize();
        // 与获取流程里同一套 a1 规则：短边 ≥ 1440 且模糊半径 > 14 才降到 1.5K。
        var shouldDownscale = Math.Min(screen.Width, screen.Height) >= TwoKShortSide
                              && settings.WallpaperBlurRadius > LargeBlurRadius;
        var captureWidth = shouldDownscale
            ? ComputeShortSideWidth(screen.Width, screen.Height, OneAndHalfKShortSide)
            : screen.Width;

        var capture = ScreenCaptureService.CapturePrimaryScreen(0.0, captureWidth);
        if (capture is null) return;

        _ = Task.Run(() =>
        {
            Bitmap? preview = null;
            try { preview = DownscaleToPreview(capture); } catch { /* 预览图失败不影响大屏 */ }

            try
            {
                WallpaperCacheService.ReplaceCurrentScreenSnapshot(capture, preview);
                // 让「快照已换新」对背景层可见。背景层只按 SnapshotToken 判断手里那张图能不能复用；
                // 这里不更新的话，新截图写进缓存后仍会被判成「没变化」而跳过加载，
                // 大屏就会一直显示上一次开屏的截图（这次截屏白做）。
                lock (StateGate)
                {
                    _snapshotToken = WallpaperCacheService.Generation + "|current-screen";
                }

                RaiseSnapshotChanged();
            }
            catch
            {
                try { capture.Dispose(); } catch { }
            }
        });
    }

    private static async Task RetryThemeWatchAsync()
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            lock (WatchGate)
            {
                if (_watching) return;
            }

            await Task.Delay(1000).ConfigureAwait(false);

            try { Dispatcher.UIThread.Post(EnsureThemeWatch); } catch { }
        }
    }

    /// <summary>
    /// 挂上 CI 主题/强调色的变化订阅（1.4.10 第 10 条 b）。
    ///
    /// 走的是和 <see cref="CiThemeReader"/> 同一条链路：Avalonia 的
    /// <see cref="Application.ResourcesChanged"/> 兜住「只换强调色、没走主题切换」的情况，
    /// <see cref="Application.ActualThemeVariantChanged"/> 兜住明暗主题切换。
    /// 只有「强调色或主题真的变了」才获取，CI 任何资源变动都取一次图太浪费。
    /// 同一个 900ms 防抖窗口内的多次信号合并成一次。
    /// </summary>
    public static void EnsureThemeWatch()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            try { Dispatcher.UIThread.Post(EnsureThemeWatch); } catch { }
            return;
        }

        lock (WatchGate)
        {
            if (_watching) return;
            if (Application.Current is not { } app) return;   // 宿主还没就绪：调用方下次再来

            try
            {
                app.ResourcesChanged += OnApplicationResourcesChanged;
                app.ActualThemeVariantChanged += OnApplicationThemeVariantChanged;
                _watching = true;
                _lastAccent = CiThemeReader.TryReadAccentColor();
                _lastThemeVariant = app.ActualThemeVariant;
            }
            catch
            {
                // 订阅失败：退化为只能在打开大屏/设置页时看缓存图，不影响主流程
            }
        }
    }

    /// <summary>手动刷新（设置页「重新获取壁纸 / 重新获取当前画面」按钮都走这里）。</summary>
    public static void RequestRefresh(WallpaperRefreshReason reason = WallpaperRefreshReason.Manual)
    {
        EnsureThemeWatch();
        QueueRefresh(reason);
    }

    /// <summary>
    /// 大屏背景的「最终使用图」（已按当前模糊半径烘好），调用方负责释放；返回 null 表示还没有图。
    /// a1/a2 的分支在获取时已经定好：这里只按槽位取图 + 模糊，不重新解码、不重新截屏。
    /// </summary>
    public static async Task<Bitmap?> PrepareForDisplayAsync(PluginSettings? settings)
    {
        EnsureThemeWatch();
        if (settings is null) return null;

        var slot = ResolveDisplaySlot(settings);
        if (slot is null) return null;

        var baseWidth = WallpaperCacheService.SnapshotPixelWidth(slot.Value);
        if (baseWidth <= 0) return null;

        var screenWidth = Math.Max(1, ScreenCaptureService.GetPrimaryScreenPixelSize().Width);
        var radiusInPixels = settings.WallpaperBlurRadius * baseWidth / screenWidth;
        return await BlurSlotAsync(slot.Value, baseWidth, radiusInPixels, "display").ConfigureAwait(false);
    }

    /// <summary>
    /// 设置页预览图（图像 3 / 静态预览图，已经是 20% 分辨率），调用方负责释放；返回 null 表示还没有图。
    /// 模糊半径按「预览图宽 / 屏幕宽」同比例缩小，预览里看到的模糊程度与真实大屏一致。
    /// </summary>
    public static async Task<Bitmap?> PreparePreviewAsync(PluginSettings? settings)
    {
        EnsureThemeWatch();
        if (settings is null) return null;

        var slot = ResolvePreviewSlot(settings);
        if (slot is null) return null;

        var baseWidth = WallpaperCacheService.SnapshotPixelWidth(slot.Value);
        if (baseWidth <= 0) return null;

        var screenWidth = Math.Max(1, ScreenCaptureService.GetPrimaryScreenPixelSize().Width);
        var radiusInPixels = settings.WallpaperBlurRadius * baseWidth / screenWidth;
        return await BlurSlotAsync(slot.Value, baseWidth, radiusInPixels, "preview").ConfigureAwait(false);
    }

    // ===== 取图/出图 =====

    private static WallpaperPixelSlot? ResolveDisplaySlot(PluginSettings settings)
    {
        var kind = (BackgroundKind)settings.BackgroundKind;

        if (kind == BackgroundKind.Wallpaper)
            return WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.Image2)
                ? WallpaperPixelSlot.Image2
                : WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.Image1)
                    ? WallpaperPixelSlot.Image1
                    : null;

        if (kind == BackgroundKind.CurrentScreen)
        {
            // 这一档只认「获取时截屏」的固定图，绝不拿壁纸顶替：用户要的就是屏幕当前画面。
            // 还没截过（例如启动时不是这一档、后来才切过来）就返回 null，背景层退回背景色，
            // 设置页会提示「关掉大屏后再点重新获取」。
            return WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.CurrentScreen2)
                ? WallpaperPixelSlot.CurrentScreen2
                : null;
        }

        return null;
    }

    private static WallpaperPixelSlot? ResolvePreviewSlot(PluginSettings settings)
    {
        var kind = (BackgroundKind)settings.BackgroundKind;

        // 当前画面的预览只能来自它自己的截图：拿壁纸预览顶替会让预览与真实大屏不一致。
        if (kind == BackgroundKind.CurrentScreen)
            return WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.CurrentScreen3)
                ? WallpaperPixelSlot.CurrentScreen3
                : null;

        if (WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.Image3))
            return WallpaperPixelSlot.Image3;

        return null;
    }

    /// <summary>
    /// 取槽位克隆 → 按半径模糊 → 成品进内存缓存。模糊半径 &lt; 1 时只克隆不模糊。
    /// 半径与尺寸都进缓存键，所以拖半径滑块只会重新烘这一张，不会重新取图。
    /// </summary>
    private static async Task<Bitmap?> BlurSlotAsync(WallpaperPixelSlot slot, int baseWidth, double radiusInPixels, string purpose)
    {
        var generation = WallpaperCacheService.Generation;
        var radius = Math.Clamp((int)Math.Round(radiusInPixels), 0, StackBlur.MaxRadius);
        var key = purpose + "|" + generation + "|" + slot + "|" + baseWidth + "|" + radius;

        // 整段（缓存查询 → 克隆 → 模糊 → 存缓存）都放线程池：
        // 以前缓存查询与 CloneSnapshot 在第一个 await 之前，等于在 UI 线程上复制一整张 4K 位图
        // （约 33MB），缓存命中也照复制；拖半径/开屏时会直接卡一帧。
        return await Task.Run(() =>
        {
            if (WallpaperCacheService.TryGetProcessed(key) is { } cached) return cached;

            var source = WallpaperCacheService.CloneSnapshot(slot);
            if (source is null) return null;

            if (radius <= 0)
                return WallpaperCacheService.StoreProcessed(key, source);

            try
            {
                var blurred = ImageBlur.Blur(source, radius);
                source.Dispose();
                if (blurred is null) return null;
                return WallpaperCacheService.StoreProcessed(key, blurred);
            }
            catch
            {
                try { source.Dispose(); } catch { }
                return null;
            }
        }).ConfigureAwait(false);
    }

    // ===== 获取流程 =====

    private static void QueueRefresh(WallpaperRefreshReason reason)
    {
        lock (StateGate)
        {
            _pendingRefresh = true;
            _pendingReason = reason;
            if (_worker is not null) return;
            _worker = Task.Run(RunWorkerAsync);
        }
    }

    private static async Task RunWorkerAsync()
    {
        while (true)
        {
            WallpaperRefreshReason reason;
            lock (StateGate)
            {
                if (!_pendingRefresh)
                {
                    _worker = null;
                    return;
                }
                _pendingRefresh = false;
                reason = _pendingReason;
                _busy = true;
            }

            RaiseRefreshStateChanged();

            var ok = false;
            var summary = "获取壁纸失败";
            try
            {
                (ok, summary) = await RefreshCoreAsync(reason).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                summary = "获取壁纸失败：" + ex.Message;
            }

            lock (StateGate)
            {
                _busy = false;
                _lastSummary = summary;
                _lastRefreshUtc = DateTime.Now;
            }

            RaiseRefreshStateChanged();
            if (ok) RaiseSnapshotChanged();
        }
    }

    /// <summary>
    /// 一次完整的获取：壁纸 → 图像 1/2/3；「当前画面」档另外截一张屏 → 固定图 + 预览图。
    /// 全部在新手（局部字典）里烘好，最后才进 <see cref="WallpaperCacheService.ReplaceSnapshot"/> 整体替换。
    /// </summary>
    private static async Task<(bool Ok, string Summary)> RefreshCoreAsync(WallpaperRefreshReason reason)
    {
        var settings = Plugin.Settings;
        var kind = settings is null ? BackgroundKind.Wallpaper : (BackgroundKind)settings.BackgroundKind;
        var blurRadius = settings?.WallpaperBlurRadius ?? 24;
        var screen = ScreenCaptureService.GetPrimaryScreenPixelSize();
        var screenWidth = Math.Max(1, screen.Width);
        var wantsCurrentScreen = kind == BackgroundKind.CurrentScreen;

        // 「当前画面」不受「只有三种取图时机」约束：它是在点开大屏时截的（见 CaptureCurrentScreenForShow）。
        // 启动 / CI 换主题色这两条触发先直接收工，免得把登录界面之类的东西拍下来当背景。
        if (wantsCurrentScreen && reason != WallpaperRefreshReason.Manual)
            return (false, "当前画面会在下次打开大屏时自动截取");

        // 「当前画面」每次获取都要截一张干净的桌面：大屏正显示时截屏会拍到自己，直接保留上一次的图，
        // 别为了刷新把唯一一张能用的当前画面换成分屏自拍。用户关掉大屏后再点一次即可。
        if (wantsCurrentScreen && !CanCaptureScreen())
            return (false, WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.CurrentScreen2)
                ? "大屏正在显示或系统不支持截屏，已保留上一次的当前画面（关掉大屏后再刷新）"
                : "大屏正在显示或系统不支持截屏，暂时还没取到当前画面（关掉大屏后再刷新）");

        var images = new Dictionary<WallpaperPixelSlot, Bitmap>();
        var parts = new List<string>();
        string? currentScreenDetail = null;

        try
        {
            // 1) 壁纸：启动时无论当前用哪种背景都取一次，之后切到「提取当前壁纸」不需要再取图。
            var wallpaperPath = GetWallpaperPath();
            if (!string.IsNullOrWhiteSpace(wallpaperPath))
            {
                var wallpaper = await Task.Run(() => BuildWallpaperImage(wallpaperPath, blurRadius, screenWidth))
                    .ConfigureAwait(false);
                if (wallpaper.Bitmap is not null)
                {
                    images[wallpaper.Slot] = wallpaper.Bitmap;
                    if (wallpaper.Preview is not null) images[WallpaperPixelSlot.Image3] = wallpaper.Preview;
                    parts.Add(wallpaper.Detail);
                }
            }

            // 2) 当前画面：只在「当前画面」这一档才截屏；其它档取一张截屏纯属白占内存。
            //    截屏本身不压暗：压暗是这一档的显示参数（CurrentScreenDim），由背景层叠遮罩完成，
            //    所以改压暗不需要重新截屏。
            if (wantsCurrentScreen && CanCaptureScreen())
            {
                // 与壁纸 a1 同一套规则：短边 ≥ 1440 且模糊半径 > 14 才降采样到 1.5K（短边 1080），
                // 否则按原分辨率截。
                var shouldDownscale = Math.Min(screen.Width, screen.Height) >= TwoKShortSide
                                      && blurRadius > LargeBlurRadius;
                var captureWidth = shouldDownscale
                    ? ComputeShortSideWidth(screen.Width, screen.Height, OneAndHalfKShortSide)
                    : screen.Width;

                var capture = await Task.Run(() => ScreenCaptureService.CapturePrimaryScreen(0.0, captureWidth))
                    .ConfigureAwait(false);
                if (capture is not null)
                {
                    images[WallpaperPixelSlot.CurrentScreen2] = capture;
                    var preview = await Task.Run(() => DownscaleToPreview(capture)).ConfigureAwait(false);
                    if (preview is not null) images[WallpaperPixelSlot.CurrentScreen3] = preview;
                    currentScreenDetail = shouldDownscale
                        ? $"当前画面 {screen.Width}×{screen.Height} → 1.5K {capture.PixelSize.Width}×{capture.PixelSize.Height}"
                        : $"当前画面 {capture.PixelSize.Width}×{capture.PixelSize.Height}";
                    parts.Add(currentScreenDetail);
                }
                else if (WallpaperCacheService.HasSnapshot(WallpaperPixelSlot.CurrentScreen2))
                {
                    // 截屏失败但手里还有上一张当前画面：保留它，别退回壁纸图（那会看起来像换了背景）
                    foreach (var bitmap in images.Values)
                    {
                        try { bitmap.Dispose(); } catch { }
                    }

                    return (false, "截屏失败，已保留上一次的当前画面");
                }
            }
        }
        catch
        {
            // 构建过程中失败：把已经建好的图放掉，别留半套槽位
            foreach (var bitmap in images.Values)
            {
                try { bitmap.Dispose(); } catch { }
            }

            return (false, "获取背景图失败，已保持纯色底");
        }

        if (images.Count == 0)
        {
            // 这一次什么都没取到（纯色桌面 / 文件被删 / 截屏失败）：保留上一次的图，
            // 不要为了「清缓存」把唯一一张能用的背景图也清掉。
            return (false, "没取到可用的背景图，继续使用上一次的背景图（如有）");
        }

        try
        {
            WallpaperCacheService.ReplaceSnapshot(images);
        }
        catch
        {
            foreach (var bitmap in images.Values)
            {
                try { bitmap.Dispose(); } catch { }
            }

            return (false, "壁纸缓存更新失败");
        }

        lock (StateGate)
        {
            _snapshotToken = WallpaperCacheService.Generation + "|" + reason;
        }

        // 摘要按当前档位说人话：这一档拍的是屏幕画面，不是壁纸文件。
        if (wantsCurrentScreen)
        {
            return (true, currentScreenDetail is { } detail
                ? "已重新获取当前画面：" + detail
                : "已重新获取素材，但当前画面截屏失败（大屏会沿用上一张或显示背景色）");
        }

        var summary = parts.Count > 0 ? "已重新获取壁纸：" + string.Join("；", parts) : "已重新获取壁纸";
        return (true, summary);
    }

    /// <summary>壁纸图像 1/2（+ 图像 3 预览）的构建结果。</summary>
    private readonly struct WallpaperBuildResult
    {
        public WallpaperBuildResult(WallpaperPixelSlot slot, Bitmap? bitmap, Bitmap? preview, string detail)
        {
            Slot = slot;
            Bitmap = bitmap;
            Preview = preview;
            Detail = detail;
        }

        public WallpaperPixelSlot Slot { get; }

        public Bitmap? Bitmap { get; }

        public Bitmap? Preview { get; }

        public string Detail { get; }
    }

    /// <summary>
    /// 按需求 a1/a2 决定最终使用图：
    /// - 原图短边 ≥ 1440（2K）且模糊半径 &gt; 14px → 解码时直接按 1.5K 短边（1080）出图，存为图像 2；
    /// - 否则按屏幕像素预算解码出图像 1，直接作最终使用图。
    /// 两种情况都再基于最终使用图缩一张 20% 的预览图（图像 3）。
    ///
    /// 为什么 a1 直接按 1.5K 解码而不是先解原图再缩：解码器支持按目标宽度出图，少摆一张 4K 原图
    /// （几十 MB）在托管堆里；最终画面与「先解原图再缩」等价，也让第 13 条的内存更稳。
    /// </summary>
    private static WallpaperBuildResult BuildWallpaperImage(string path, double blurRadius, int screenPixelWidth)
    {
        var knownSize = TryGetPixelSize(path, out var sourceWidth, out var sourceHeight)
                        && sourceWidth > 0 && sourceHeight > 0;

        if (!knownSize)
        {
            // 头部认不出来（少见格式）：退回「按屏幕宽解码」，能出图就出，出不了就交给调用方兜底
            var fallback = LoadWallpaper(path, screenPixelWidth);
            if (fallback is null) return new WallpaperBuildResult(WallpaperPixelSlot.Image1, null, null, "");

            var fallbackPreview = DownscaleToPreview(fallback);
            return new WallpaperBuildResult(WallpaperPixelSlot.Image1, fallback, fallbackPreview,
                $"壁纸 {fallback.PixelSize.Width}×{fallback.PixelSize.Height}");
        }

        var shortSide = Math.Min(sourceWidth, sourceHeight);
        var shouldDownscale = shortSide >= TwoKShortSide && blurRadius > LargeBlurRadius;
        var slot = shouldDownscale ? WallpaperPixelSlot.Image2 : WallpaperPixelSlot.Image1;
        var decodeWidth = shouldDownscale
            ? ComputeShortSideWidth(sourceWidth, sourceHeight, OneAndHalfKShortSide)
            : Math.Min(sourceWidth, screenPixelWidth);

        var bitmap = LoadWallpaper(path, decodeWidth);
        if (bitmap is null)
        {
            // 降采样那次解码失败：退回按屏幕宽解，至少还有图可显示
            bitmap = LoadWallpaper(path, Math.Min(sourceWidth, screenPixelWidth));
            if (bitmap is null) return new WallpaperBuildResult(slot, null, null, "");
            slot = WallpaperPixelSlot.Image1;
        }

        var preview = DownscaleToPreview(bitmap);
        var detail = shouldDownscale
            ? $"壁纸 {sourceWidth}×{sourceHeight} → 1.5K {bitmap.PixelSize.Width}×{bitmap.PixelSize.Height}"
            : $"壁纸 {bitmap.PixelSize.Width}×{bitmap.PixelSize.Height}";
        return new WallpaperBuildResult(slot, bitmap, preview, detail);
    }

    /// <summary>按「短边 = targetShortSide」等比算宽度（解码/截屏 API 都只收宽度，高度按比例）。</summary>
    private static int ComputeShortSideWidth(int width, int height, int targetShortSide)
    {
        if (width <= 0 || height <= 0) return targetShortSide;

        // 竖图：短边就是宽，直接给目标短边；横图：宽 = 短边 × 长宽比
        if (width <= height) return Math.Min(width, targetShortSide);

        var targetWidth = (int)Math.Round(targetShortSide * (double)width / height);
        return Math.Max(1, Math.Min(width, targetWidth));
    }

    /// <summary>把最终使用图缩到 20%（图像 3）；失败返回 null，调用方按「没有预览图」处理。</summary>
    private static Bitmap? DownscaleToPreview(Bitmap baseImage)
    {
        try
        {
            var size = baseImage.PixelSize;
            var width = Math.Max(8, (int)Math.Round(size.Width * PluginSettings.PreviewRenderScale));
            var height = Math.Max(8, (int)Math.Round(size.Height * PluginSettings.PreviewRenderScale));
            return Downscale(baseImage, width, height);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 内存里做面积平均缩小（Box Filter）。只用于生成 20% 预览图：1920×1080 → 384×216，
    /// 几十万次累加，放线程池里跑完就完；不用 Avalonia 的渲染线程，避免开屏前占 UI。
    /// 源图按 32bpp BGRA 读（壁纸解码图与截图都是这个格式），逐像素平均 BGRA 四通道。
    /// 失败返回 null（调用方当作没有预览图）。
    /// </summary>
    private static unsafe Bitmap? Downscale(Bitmap source, int targetWidth, int targetHeight)
    {
        if (targetWidth < 1 || targetHeight < 1) return null;

        var sourceSize = source.PixelSize;
        var sourceWidth = sourceSize.Width;
        var sourceHeight = sourceSize.Height;
        if (sourceWidth < 1 || sourceHeight < 1) return null;
        if (targetWidth >= sourceWidth || targetHeight >= sourceHeight) return WallpaperCacheService.CloneBitmap(source);

        var sourceStride = sourceWidth * 4;
        var sourceBytes = new byte[(long)sourceStride * sourceHeight];

        try
        {
            fixed (byte* sourcePointer = sourceBytes)
            {
                // 先把整张源图读进连续内存：位图 framebuffer 可能带行对齐 padding，
                // 用 CopyPixels 的 stride 参数直接按紧凑行拷，后面按 x*4 取像素才安全。
                source.CopyPixels(new PixelRect(0, 0, sourceWidth, sourceHeight),
                    (IntPtr)sourcePointer, sourceBytes.Length, sourceStride);

                var result = new WriteableBitmap(new PixelSize(targetWidth, targetHeight), new Vector(96, 96),
                    PixelFormat.Bgra8888, AlphaFormat.Premul);

                try
                {
                    using var frame = result.Lock();
                    var destination = (byte*)frame.Address;
                    var destinationStride = frame.RowBytes;

                    for (var y = 0; y < targetHeight; y++)
                    {
                        var sourceY0 = (int)((long)y * sourceHeight / targetHeight);
                        var sourceY1 = Math.Max(sourceY0 + 1, (int)((long)(y + 1) * sourceHeight / targetHeight));
                        var destinationRow = destination + (long)y * destinationStride;

                        for (var x = 0; x < targetWidth; x++)
                        {
                            var sourceX0 = (int)((long)x * sourceWidth / targetWidth);
                            var sourceX1 = Math.Max(sourceX0 + 1, (int)((long)(x + 1) * sourceWidth / targetWidth));

                            long blue = 0, green = 0, red = 0, alpha = 0;
                            var count = 0;

                            var sourceRow = sourcePointer + (long)sourceY0 * sourceStride;
                            for (var sourceY = sourceY0; sourceY < sourceY1; sourceY++)
                            {
                                var pixel = sourceRow + (long)sourceX0 * 4;
                                for (var sourceX = sourceX0; sourceX < sourceX1; sourceX++)
                                {
                                    blue += pixel[0];
                                    green += pixel[1];
                                    red += pixel[2];
                                    alpha += pixel[3];
                                    pixel += 4;
                                    count++;
                                }

                                sourceRow += sourceStride;
                            }

                            if (count <= 0) count = 1;
                            var destinationPixel = destinationRow + (long)x * 4;
                            destinationPixel[0] = (byte)(blue / count);
                            destinationPixel[1] = (byte)(green / count);
                            destinationPixel[2] = (byte)(red / count);
                            destinationPixel[3] = (byte)(alpha / count);
                        }
                    }

                    return result;
                }
                catch
                {
                    result.Dispose();
                    return null;
                }
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 大屏正显示时截屏会把自己拍进去：这一轮跳过截屏，保留上一张当前画面（或退回背景色），
    /// 由设置页提示用户「关掉大屏后再刷新」。
    /// </summary>
    private static bool CanCaptureScreen()
    {
        try
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                foreach (var window in desktop.Windows)
                {
                    if (window is FullScreenClockWindow { IsVisible: true }) return false;
                }
            }

            return ScreenCaptureService.GetPrimaryScreenPixelSize().Width > 0;
        }
        catch
        {
            return false;
        }
    }

    private static void RaiseSnapshotChanged()
    {
        try
        {
            if (Dispatcher.UIThread.CheckAccess())
                SnapshotChanged?.Invoke(null, EventArgs.Empty);
            else
                Dispatcher.UIThread.Post(() => SnapshotChanged?.Invoke(null, EventArgs.Empty),
                    DispatcherPriority.Background);
        }
        catch
        {
            // 事件通知失败不影响已经换好的图
        }
    }

    private static void RaiseRefreshStateChanged()
    {
        try
        {
            if (Dispatcher.UIThread.CheckAccess())
                RefreshStateChanged?.Invoke(null, EventArgs.Empty);
            else
                Dispatcher.UIThread.Post(() => RefreshStateChanged?.Invoke(null, EventArgs.Empty),
                    DispatcherPriority.Background);
        }
        catch
        {
        }
    }

    // ===== CI 主题/强调色订阅 =====

    private static void OnApplicationResourcesChanged(object? sender, ResourcesChangedEventArgs e)
        => ScheduleThemeRefresh();

    private static void OnApplicationThemeVariantChanged(object? sender, EventArgs e)
        => ScheduleThemeRefresh();

    /// <summary>
    /// 主题/重音资源变化后延迟 900ms 再判断：CI 换主题会连着重建一大批资源，
    /// 逐个处理等于连续取好几次壁纸。这里合并成一次，并且只有强调色/明暗真的变了才取。
    /// </summary>
    private static void ScheduleThemeRefresh()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            try { Dispatcher.UIThread.Post(ScheduleThemeRefresh); } catch { }
            return;
        }

        try
        {
            // CiThemeReader 自己有缓存：资源变了先让它作废，才能读到新强调色
            CiThemeReader.Invalidate();
            var accent = CiThemeReader.TryReadAccentColor();
            var variant = Application.Current?.ActualThemeVariant;

            lock (WatchGate)
            {
                if (accent == _lastAccent && Equals(variant, _lastThemeVariant)) return;
                _lastAccent = accent;
                _lastThemeVariant = variant;

                if (_themeDebounce is null)
                {
                    _themeDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                    _themeDebounce.Tick += (_, _) =>
                    {
                        _themeDebounce?.Stop();
                        lock (WatchGate)
                        {
                            if (!_themeRefreshQueued) return;
                            _themeRefreshQueued = false;
                        }
                        QueueRefresh(WallpaperRefreshReason.ThemeChanged);
                    };
                }

                _themeRefreshQueued = true;
                _themeDebounce.Stop();
                _themeDebounce.Start();
            }
        }
        catch
        {
            // 主题读取失败不影响后续：下一次资源变化再试
        }
    }

    // ===== 读系统壁纸（沿用 1.4.0.0 实现） =====

    /// <summary>当前静态壁纸的完整路径；取不到返回 null。返回值不保证文件仍存在。</summary>
    public static string? GetWallpaperPath()
    {
        try
        {
            var fromSpi = ReadFromSystemParameters();
            if (!string.IsNullOrWhiteSpace(fromSpi)) return fromSpi;
        }
        catch
        {
            // 读系统参数失败不致命，继续走注册表兜底
        }

        try
        {
            return ReadFromRegistry();
        }
        catch
        {
            return null;
        }
    }

    private static unsafe string? ReadFromSystemParameters()
    {
        var buffer = new char[WallpaperPathCapacity];
        fixed (char* p = buffer)
        {
            // 最后一个参数是「要不要广播设置变更」，读操作传默认值即可。
            if (!PInvoke.SystemParametersInfo(
                    SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETDESKWALLPAPER,
                    (uint)buffer.Length,
                    p,
                    default(SYSTEM_PARAMETERS_INFO_UPDATE_FLAGS)))
                return null;
        }

        // 缓冲区尾部是一串 '\0'，new string 会把它们都带上，必须从第一个 '\0' 截断。
        var end = Array.IndexOf(buffer, '\0');
        var text = end < 0 ? new string(buffer) : new string(buffer, 0, end);
        return NormalizePath(text);
    }

    private static string? ReadFromRegistry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(DesktopKeyPath);
        if (key?.GetValue(WallpaperValueName) is not string raw) return null;
        return NormalizePath(raw);
    }

    private static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        var text = path.Trim().Trim('"');
        if (text.Length == 0) return null;

        try
        {
            text = Environment.ExpandEnvironmentVariables(text);
        }
        catch
        {
            // 展开失败就按原样用
        }

        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>
    /// 解码壁纸并等比缩放到 <paramref name="targetWidth"/> 宽（高按原比例）。
    /// 解码器直接按目标宽度出图：不在托管堆里先摆一张原图，省内存也省一次缩放。
    /// **绝不放大**：源图比 targetWidth 窄时按源宽解码。失败返回 null。
    /// </summary>
    public static Bitmap? LoadWallpaper(string path, int targetWidth)
    {
        if (string.IsNullOrWhiteSpace(path) || targetWidth < 1) return null;

        try
        {
            using var stream = File.OpenRead(path);

            var decodeWidth = targetWidth;
            if (TryGetPixelSize(path, out var sourceWidth, out _) && sourceWidth > 0 && sourceWidth < decodeWidth)
                decodeWidth = sourceWidth;

            return Bitmap.DecodeToWidth(stream, decodeWidth, BitmapInterpolationMode.HighQuality);
        }
        catch
        {
            // 文件被删 / 磁盘权限 / 格式不认识：当作没有壁纸
            return null;
        }
    }

    /// <summary>
    /// 只读图片头部，取像素尺寸（不解码整张图）。支持 PNG / JPEG / BMP / GIF / WebP。
    /// 解析失败返回 false，调用方回退到「按屏幕宽解码」即可。
    /// </summary>
    public static bool TryGetPixelSize(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            using var stream = File.OpenRead(path);
            return TryReadPixelSize(stream, out width, out height);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>头部最多读这么多字节：JPEG 的 SOF 一般在前几百字节。</summary>
    private const int HeaderProbeBytes = 256 * 1024;

    private static bool TryReadPixelSize(Stream stream, out int width, out int height)
    {
        width = 0;
        height = 0;

        try
        {
            var buffer = new byte[HeaderProbeBytes];
            var read = 0;
            while (read < buffer.Length)
            {
                var chunk = stream.Read(buffer, read, buffer.Length - read);
                if (chunk <= 0) break;
                read += chunk;
            }

            if (read < 16) return false;

            // PNG：固定签名 + IHDR 里的宽高（大端）
            if (buffer[0] == 0x89 && buffer[1] == 0x50 && buffer[2] == 0x4E && buffer[3] == 0x47)
            {
                if (read < 24) return false;
                width = ReadBigEndian32(buffer, 16);
                height = ReadBigEndian32(buffer, 20);
                return width > 0 && height > 0;
            }

            // GIF：宽高是小端 16 位
            if (buffer[0] == (byte)'G' && buffer[1] == (byte)'I' && buffer[2] == (byte)'F')
            {
                width = buffer[6] | (buffer[7] << 8);
                height = buffer[8] | (buffer[9] << 8);
                return width > 0 && height > 0;
            }

            // BMP：BITMAPINFOHEADER 的宽高；高度可能为负（top-down）
            if (buffer[0] == (byte)'B' && buffer[1] == (byte)'M')
            {
                if (read < 26) return false;
                width = Math.Abs(BitConverter.ToInt32(buffer, 18));
                height = Math.Abs(BitConverter.ToInt32(buffer, 22));
                return width > 0 && height > 0;
            }

            // WebP：RIFF....WEBP
            if (buffer[0] == (byte)'R' && buffer[1] == (byte)'I' && buffer[2] == (byte)'F' && buffer[3] == (byte)'F'
                && buffer[8] == (byte)'W' && buffer[9] == (byte)'E' && buffer[10] == (byte)'B' && buffer[11] == (byte)'P')
                return TryReadWebpSize(buffer, read, out width, out height);

            // JPEG：扫描 SOFn 段
            if (buffer[0] == 0xFF && buffer[1] == 0xD8)
                return TryReadJpegSize(buffer, read, out width, out height);

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static int ReadBigEndian32(byte[] buffer, int offset)
        => (buffer[offset] << 24) | (buffer[offset + 1] << 16) | (buffer[offset + 2] << 8) | buffer[offset + 3];

    private static bool TryReadJpegSize(byte[] buffer, int length, out int width, out int height)
    {
        width = 0;
        height = 0;

        var index = 2;
        while (index + 8 < length)
        {
            if (buffer[index] != 0xFF)
            {
                index++;
                continue;
            }

            var marker = buffer[index + 1];
            if (marker == 0xFF)
            {
                index++;
                continue;
            }

            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                index += 2;
                continue;
            }

            if (marker == 0xD9 || marker == 0xDA) return false;

            var segmentLength = (buffer[index + 2] << 8) | buffer[index + 3];
            if (segmentLength < 2) return false;

            var isStartOfFrame = marker >= 0xC0 && marker <= 0xCF
                                 && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (isStartOfFrame)
            {
                height = (buffer[index + 5] << 8) | buffer[index + 6];
                width = (buffer[index + 7] << 8) | buffer[index + 8];
                return width > 0 && height > 0;
            }

            index += 2 + segmentLength;
        }

        return false;
    }

    private static bool TryReadWebpSize(byte[] buffer, int length, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (length < 30) return false;

        if (buffer[12] == (byte)'V' && buffer[13] == (byte)'P' && buffer[14] == (byte)'8' && buffer[15] == (byte)'X')
        {
            width = 1 + (buffer[24] | (buffer[25] << 8) | (buffer[26] << 16));
            height = 1 + (buffer[27] | (buffer[28] << 8) | (buffer[29] << 16));
            return width > 0 && height > 0;
        }

        if (buffer[12] == (byte)'V' && buffer[13] == (byte)'P' && buffer[14] == (byte)'8' && buffer[15] == (byte)' ')
        {
            if (length < 30 || buffer[23] != 0x9D || buffer[24] != 0x01 || buffer[25] != 0x2A) return false;
            width = (buffer[26] | (buffer[27] << 8)) & 0x3FFF;
            height = (buffer[28] | (buffer[29] << 8)) & 0x3FFF;
            return width > 0 && height > 0;
        }

        if (buffer[12] == (byte)'V' && buffer[13] == (byte)'P' && buffer[14] == (byte)'8' && buffer[15] == (byte)'L')
        {
            if (buffer[20] != 0x2F) return false;
            var bits = (uint)(buffer[21] | (buffer[22] << 8) | (buffer[23] << 16) | (buffer[24] << 24));
            width = (int)(bits & 0x3FFF) + 1;
            height = (int)((bits >> 14) & 0x3FFF) + 1;
            return width > 0 && height > 0;
        }

        return false;
    }
}
