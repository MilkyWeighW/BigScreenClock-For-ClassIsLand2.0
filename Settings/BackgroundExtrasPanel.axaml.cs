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
/// 背景页签的补充面板：壁纸获取（手动刷新）+ 背景模糊方式（实时/静态）+ 网页背景地址/运行时状态。
///
/// 为什么做成自包含控件而不是往 SettingsPage 里再塞一堆成员：
/// 设置页已经很大，而这些内容只在特定背景类型下出现；
/// 面板自己从 <see cref="Plugin.Settings"/> 取数据、自己订阅变更，设置页只需要
/// 在「背景」分组里放一个 &lt;settings:BackgroundExtrasPanel/&gt; 即可，零接线。
///
/// 1.4.10 按第 11/12 条补了两块：
/// - 「重新获取壁纸」按钮：只走 <see cref="WallpaperService.RequestRefresh"/> 这一条手动路径，
///   取完由服务统一换缓存并重建图像 2/3 与预览，面板这边只显示「正在取 / 上次结果」；
/// - 「模糊方式」下拉：写 <see cref="PluginSettings.BackgroundBlurMode"/>（0 实时 / 1 静态），
///   并显示实时档实际用的是丙烯还是 DWM。切方式不会触发重新取图（第 10 条），
///   静态档需要最新桌面画面时请点上面的刷新按钮。
///
/// 所有失败路径都只改提示文字：地址非法、WebView2 不可用都不会抛异常，
/// 更不会影响已经打开的大屏。
/// </summary>
public partial class BackgroundExtrasPanel : UserControl
{
    private PluginSettings? _settings;
    private bool _updatingUrl;
    private bool _updatingBlurMode;
    private bool _updatingBlurRadius;
    private bool _servicesHooked;

    public BackgroundExtrasPanel()
    {
        InitializeComponent();

        ApplyButton.Click += ApplyUrl_Click;
        UrlBox.LostFocus += (_, _) => ApplyUrl();
        PickLocalFileButton.Click += PickLocalFile_Click;
        ClearLocalFileButton.Click += ClearLocalFile_Click;
        RefreshWallpaperButton.Click += RefreshWallpaper_Click;
        BlurModeBox.SelectionChanged += BlurModeBox_SelectionChanged;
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
    /// 订阅设置变更：切档/改地址/改颜色/改模糊方式时刷新显示。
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

    /// <summary>获取状态与后端提示都来自服务，页面收起时必须摘掉，否则旧面板会一直被事件牵着。</summary>
    private void HookServiceEvents()
    {
        if (_servicesHooked) return;
        _servicesHooked = true;
        WallpaperService.RefreshStateChanged += OnRefreshStateChanged;
        WallpaperService.SnapshotChanged += OnSnapshotChanged;
        AcrylicBackdropService.BackendChanged += OnBackendChanged;
    }

    private void UnhookServiceEvents()
    {
        if (!_servicesHooked) return;
        _servicesHooked = false;
        WallpaperService.RefreshStateChanged -= OnRefreshStateChanged;
        WallpaperService.SnapshotChanged -= OnSnapshotChanged;
        AcrylicBackdropService.BackendChanged -= OnBackendChanged;
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginSettings.BackgroundKind)
            or nameof(PluginSettings.BackgroundWebUrl)
            or nameof(PluginSettings.BackgroundWebFile)
            or nameof(PluginSettings.BackgroundColor)
            or nameof(PluginSettings.BackgroundBlurMode))
            Refresh();
    }

    private void OnRefreshStateChanged(object? sender, EventArgs e) => UpdateWallpaperStatus();

    private void OnSnapshotChanged(object? sender, EventArgs e) => UpdateWallpaperStatus();

    private void OnBackendChanged(object? sender, EventArgs e) => UpdateBackendHint();

    /// <summary>按当前档位决定面板露出哪几段；网址输入框只在网页档下可用。</summary>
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
        var isNativeBlur = kind == BackgroundKind.NativeBlur;
        var isWeb = kind == BackgroundKind.WebPage;

        // 面板自身只在需要补充说明的档位出现，其它背景类型保持原本的设置页布局
        IsVisible = isWallpaper || isNativeBlur || isWeb;
        WallpaperSection.IsVisible = isWallpaper || isNativeBlur;
        NativeBlurSection.IsVisible = isNativeBlur;
        WebSection.IsVisible = isWeb;

        if (isWallpaper || isNativeBlur)
        {
            var isStatic = isNativeBlur && settings.BackgroundBlurMode == 1;
            WallpaperHint.Text = isStatic
                ? "静态模糊用的是「获取」那一刻截下的桌面画面（之后固定不变），桌面/壁纸变了要点「重新获取壁纸」。"
                : "插件启动、ClassIsland 更换主题色时会自动重新获取一次；桌面壁纸换了要点「重新获取壁纸」。";
            UpdateWallpaperStatus();
        }

        if (isNativeBlur)
        {
            NativeBlurHint.Text = "实时档优先用 Avalonia 的丙烯材质（GPU 合成），拿不到 AcrylicBlur 透明级别时" +
                                  "自动回退 Windows DWM 实时模糊；两者都不可用会退回纯色底。静态档兼容性最好，代价是不实时。";

            // 用户正在拖/点的时候不要把下拉改回去
            if (!BlurModeBox.IsDropDownOpen)
            {
                _updatingBlurMode = true;
                try { BlurModeBox.SelectedIndex = Math.Clamp(settings.BackgroundBlurMode, 0, 1); }
                finally { _updatingBlurMode = false; }
            }

            BlurRadiusRow.IsVisible = settings.BackgroundBlurMode == 1;
            if (BlurRadiusRow.IsVisible)
            {
                _updatingBlurRadius = true;
                try
                {
                    BlurRadiusSlider.Value = Math.Clamp(settings.WallpaperBlurRadius, 0, 64);
                    BlurRadiusText.Text = settings.WallpaperBlurRadius.ToString("0");
                }
                finally { _updatingBlurRadius = false; }
            }

            UpdateBackendHint();
        }

        if (!isWeb) return;

        // 地址框不要在用户正在输入时被设置变更打断
        if (!UrlBox.IsFocused)
        {
            _updatingUrl = true;
            try { UrlBox.Text = settings.BackgroundWebUrl; }
            finally { _updatingUrl = false; }
        }

        var available = WebView2Availability.IsAvailable;
        UrlBox.IsEnabled = available;
        ApplyButton.IsEnabled = available;

        // 本地网页行：显示文件名（路径通常很长，摘要只放文件名，完整路径在提示里）
        var localFile = (settings.BackgroundWebFile ?? "").Trim();
        PickLocalFileButton.IsEnabled = available;
        ClearLocalFileButton.IsEnabled = available && localFile.Length > 0;
        LocalFileSummary.Text = DescribeLocalFile(localFile);
        LocalFileHint.Text = "本地网页会以 file:// 打开；页面里的 css / js / 图片要和这个 html 放在同一目录（或子目录）并用相对路径，否则只会显示一张空白页。";

        if (available)
        {
            var version = WebView2Availability.Version;
            AvailabilityText.Text = string.IsNullOrWhiteSpace(version)
                ? "WebView2 运行时可用。"
                : "WebView2 运行时可用（版本 " + version + "）。";
            if (string.IsNullOrEmpty(UrlHint.Text))
                UrlHint.Text = "建议填写带 https:// 的完整地址；网页会显示在大屏组件下面，加载失败时保持纯色背景。";
        }
        else
        {
            AvailabilityText.Text = "网页背景不可用：" + WebView2Availability.UnavailableReason;
            UrlHint.Text = "当前系统无法显示网页背景，可改用其它背景类型。";
        }
    }

    /// <summary>「重新获取壁纸」：只走手动这一条允许的触发路径，取完服务会清旧缓存并重建图像 2/3。</summary>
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

    private void BlurModeBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingBlurMode || _settings is null) return;

        var mode = Math.Clamp(BlurModeBox.SelectedIndex, 0, 1);
        if (_settings.BackgroundBlurMode == mode) return;

        try
        {
            _settings.BackgroundBlurMode = mode;
            UpdateBackendHint();
            // 切方式不重新取壁纸（第 10 条）：静态档要最新画面时由用户点刷新按钮
            if (mode == 1)
                WallpaperStatusText.Text = "已切到静态模糊；要截取当前桌面请点「重新获取壁纸」。";
        }
        catch (Exception ex)
        {
            BlurBackendHint.Text = "切换模糊方式失败：" + ex.Message;
        }
    }

    /// <summary>
    /// 静态档的模糊半径：只写 <see cref="PluginSettings.WallpaperBlurRadius"/>，由背景层按新半径
    /// 对「已经获取到的」静态图重新模糊——不会重新截屏、也不会重新取壁纸（第 11 条）。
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
            BlurBackendHint.Text = "调整模糊半径失败：" + ex.Message;
        }
    }

    /// <summary>刷新按钮可用性与上次获取结果（小字）。</summary>
    private void UpdateWallpaperStatus()
    {
        var busy = WallpaperService.IsRefreshing;
        RefreshWallpaperButton.IsEnabled = !busy;

        if (busy)
        {
            WallpaperStatusText.Text = "正在重新获取壁纸…";
            return;
        }

        var last = WallpaperService.LastRefreshUtc;
        var summary = WallpaperService.LastRefreshSummary;
        WallpaperStatusText.Text = last is { } time
            ? summary + "（" + time.ToString("HH:mm:ss") + "）"
            : summary;
    }

    private void UpdateBackendHint()
        => BlurBackendHint.Text = AcrylicBackdropService.Describe(_settings);

    private void ApplyUrl_Click(object? sender, RoutedEventArgs e) => ApplyUrl();

    /// <summary>本地网页摘要：没有选、选中且存在、选中但文件已经不在了三种说法。</summary>
    private static string DescribeLocalFile(string path)
    {
        if (path.Length == 0) return "本地网页：未选择";

        try
        {
            var name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(name)) name = path;
            return File.Exists(path)
                ? "本地网页：" + name + "（优先于上面的地址）"
                : "本地网页：" + name + "（文件不存在，已回退到上面的地址 / 纯色）";
        }
        catch
        {
            return "本地网页：" + path;
        }
    }

    /// <summary>
    /// 选择本地 .html。只存绝对路径、不复制文件：网页通常要带同目录的资源，
    /// 只搬走 html 会让页面变成空白；复制整个目录又会失控，所以维持引用。
    /// </summary>
    private async void PickLocalFile_Click(object? sender, RoutedEventArgs e)
    {
        if (_settings is null) return;

        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择本地网页",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("网页文件")
                    {
                        Patterns = ["*.html", "*.htm"],
                    },
                    // 允许全部文件：有些网页没有扩展名，或用户手写了一个别的后缀
                    FilePickerFileTypes.All,
                ],
            });

            if (files.Count == 0) return;

            var path = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
            {
                LocalFileHint.Text = "这个位置拿不到本地路径（可能在压缩包里），请先把 html 解压到磁盘再选。";
                return;
            }

            if (!File.Exists(path))
            {
                LocalFileHint.Text = "选中的文件已不存在：" + path;
                return;
            }

            _settings.BackgroundWebFile = path;
            NotifyBackgroundChanged("已选择本地网页：" + Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            LocalFileHint.Text = "选择本地网页失败：" + ex.Message;
        }
    }

    /// <summary>清除本地网页：退回用上面的网页地址；地址也为空时大屏保持纯色兜底。</summary>
    private void ClearLocalFile_Click(object? sender, RoutedEventArgs e)
    {
        if (_settings is null) return;

        try
        {
            if (string.IsNullOrEmpty(_settings.BackgroundWebFile)) return;
            _settings.BackgroundWebFile = "";
            NotifyBackgroundChanged("已清除本地网页，改用上面的网页地址（地址为空时保持纯色）。");
        }
        catch (Exception ex)
        {
            LocalFileHint.Text = "清除失败：" + ex.Message;
        }
    }

    /// <summary>
    /// 本地网页变更后的统一收尾：立即存盘一次、让挂着的网页窗口重新解析导航目标，再刷新摘要。
    /// 走 <see cref="WebBackgroundService.Active"/> 是因为面板不知道大屏窗口是否开着；
    /// 没开时它只是 null，不影响保存。
    /// </summary>
    private void NotifyBackgroundChanged(string hint)
    {
        try
        {
            Plugin.SaveSettings();
        }
        catch
        {
            // 存盘失败不影响本次生效（设置对象已经改了，防抖存盘还会再试）
        }

        try
        {
            if (_settings is not null) WebBackgroundService.Active?.Sync(_settings);
        }
        catch
        {
            // 同步失败最多是网页窗口等下一次设置变更再生效
        }

        Refresh();
        LocalFileHint.Text = hint;
    }

    /// <summary>
    /// 保存地址：清洗失败就只提示、不改设置；成功写入设置（存盘由插件统一的防抖存盘负责）。
    /// 设置一变更，大屏/预览会通过既有 PropertyChanged 链路自动刷新。
    /// </summary>
    private void ApplyUrl()
    {
        if (_updatingUrl || _settings is null) return;

        var raw = UrlBox.Text ?? "";
        var normalized = WebViewHost.NormalizeUrl(raw);
        if (normalized.Length == 0)
        {
            UrlHint.Text = "地址无效：只支持 http / https / file 地址，例如 https://example.com";
            return;
        }

        try
        {
            _settings.BackgroundWebUrl = normalized;
            UrlHint.Text = "已保存：" + normalized;

            // 地址立即生效：网页窗口若正开着就重新解析导航目标（本地网页仍优先）
            try { WebBackgroundService.Active?.Sync(_settings); } catch { }
        }
        catch (Exception ex)
        {
            UrlHint.Text = "保存失败：" + ex.Message;
        }
    }
}
