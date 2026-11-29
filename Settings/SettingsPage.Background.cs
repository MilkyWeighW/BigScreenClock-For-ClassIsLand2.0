// ===== SettingsPage 拆分之一：背景（壁纸 / 纯色 / 自定义图片 / 当前画面） =====
// 职责：背景类型档位（提取当前壁纸 / 纯色 / 自定义图片 / 当前画面 / 网页）与各档的行可见性、
//       壁纸的景深放大与模糊半径、自定义图片的选择/清除/提示文案与填充方式、背景明暗遮罩。
//       「当前画面」的景深放大/压暗/模糊半径控件在 BackgroundExtrasPanel 里，本文件只负责提出显隐标记。
//       成员与逻辑从原 SettingsPage.axaml.cs 原样搬移。
// 注意：纯色背景的 ColorPicker 颜色成员（BackgroundColorValue / BackgroundColorBrush / BackgroundColorHex）
//       在 SettingsPage.Appearance.cs 里，与其它颜色行共用同一套 hex 存取。

using Avalonia.Controls;
using Avalonia.Platform.Storage;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.Views;

namespace LargeScreenClockRevived.Settings;

public partial class SettingsPage
{

    // ===== 背景类型 =====

    /// <summary>背景类型：0 提取当前壁纸 / 1 纯色背景 / 2 自定义图片 / 3 当前画面 / 4 网页背景。</summary>

    // ===== 1.4.3.0：四层背景里的三层（设置页直接绑这三份模型，它们自己会发 PropertyChanged）=====

    /// <summary>I base 层：最下面那层（来源仍由背景组决定，这里只调亮度/大小/颜色附加）。</summary>
    public BackdropLayerSettings BaseLayer => _settings.BaseLayer;

    /// <summary>II filter 层：滤镜处理层 + 纹理叠加。</summary>
    public BackdropLayerSettings FilterLayer => _settings.FilterLayer;

    /// <summary>
    /// III anime 层：完全由程序控制（开屏截图 / 运行中换背景的旧画面）。
    /// 方案要求只有 I / II / IV 能被用户修改，所以设置页不再暴露这一层。
    /// </summary>
    public BackdropLayerSettings AnimeLayer => _settings.AnimeLayer;


    // ===== 1.4.3.0：三层背景的统一编辑 =====
    // 设置页只有一个「图层」下拉 + 一组普通设置项，选哪层就改哪层；
    // 不再把 I / II / III 摊成三个折叠组（那正是上一版看起来乱的原因）。

    private int _selectedLayerIndex;

    /// <summary>当前编辑的图层：0 = 基础层（I），1 = 滤镜层（II）。III 由程序控制，不给用户编辑。</summary>
    public int SelectedLayerIndex
    {
        get => _selectedLayerIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, 1);
            if (_selectedLayerIndex == clamped) return;
            _selectedLayerIndex = clamped;
            // 换一层等于整组控件换数据源：通知 SelectedLayer，所有 SelectedLayer.* 绑定重新求值
            OnPropertyChanged(nameof(SelectedLayerIndex));
            OnPropertyChanged(nameof(SelectedLayer));
            OnPropertyChanged(nameof(IsBaseLayerSelected));
            OnPropertyChanged(nameof(IsFilterLayerSelected));
        }
    }

    /// <summary>当前选中的那一层（通用控件都绑它）。</summary>
    public BackdropLayerSettings SelectedLayer => _selectedLayerIndex switch
    {
        1 => _settings.FilterLayer,
        _ => _settings.BaseLayer,
    };

    /// <summary>景深比例只对基础层有意义（它喂给开屏放大，不做常规缩放）。</summary>
    public bool IsBaseLayerSelected => _selectedLayerIndex == 0;

    /// <summary>滤镜层专属项（启用 / 来源 / 图片 / 纹理）只在选中它时出现。</summary>
    public bool IsFilterLayerSelected => _selectedLayerIndex == 1;

    /// <summary>滤镜图片的显示名（没选就写「未选择」）。</summary>
    public string FilterImageSummary => string.IsNullOrWhiteSpace(_settings.FilterLayer.ImageFile)
        ? "未选择"
        : _settings.FilterLayer.ImageFile;

    /// <summary>纹理的显示名。</summary>
    public string FilterTextureSummary => string.IsNullOrWhiteSpace(_settings.FilterLayer.TextureFile)
        ? "未选择"
        : _settings.FilterLayer.TextureFile;

    private async void PickFilterImage_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => await PickFilterFileAsync(texture: false);

    private async void PickFilterTexture_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => await PickFilterFileAsync(texture: true);

    private async System.Threading.Tasks.Task PickFilterFileAsync(bool texture)
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = texture ? "选择叠加纹理" : "选择滤镜图片",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("图片")
                    {
                        Patterns = ["*.jpg", "*.jpeg", "*.png", "*.bmp", "*.webp", "*.gif"],
                    },
                ],
            });

            if (files.Count == 0) return;
            var source = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) return;

            // 复制/校验是慢 IO：后台做，回来后在本线程（UI）写设置。
            var prefix = texture ? "texture" : "filter";
            var name = await Task.Run(() => BackgroundImageStore.Import(source, prefix));

            if (texture) _settings.FilterLayer.TextureFile = name;
            else _settings.FilterLayer.ImageFile = name;

            OnPropertyChanged(nameof(FilterImageSummary));
            OnPropertyChanged(nameof(FilterTextureSummary));
        }
        catch (Exception ex)
        {
            // 导入失败只改一下摘要文字，不弹窗打断设置流程
            OnPropertyChanged(nameof(FilterImageSummary));
            OnPropertyChanged(nameof(FilterTextureSummary));
            System.Diagnostics.Debug.WriteLine("滤镜图片导入失败: " + ex.Message);
        }
    }

    private void ClearFilterImage_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _settings.FilterLayer.ImageFile = "";
        OnPropertyChanged(nameof(FilterImageSummary));
    }

    private void ClearFilterTexture_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _settings.FilterLayer.TextureFile = "";
        OnPropertyChanged(nameof(FilterTextureSummary));
    }

    public int BackgroundKindIndex
    {
        get => _settings.BackgroundKind;
        set
        {
            var clamped = Math.Clamp(value, 0, (int)BackgroundKind.WebPage);
            if (_settings.BackgroundKind == clamped) return;

            // 网页背景依赖系统里的 WebView2 运行时：没装时直接拦下这一档，
            // 否则用户选完看到的是「透明 + 纯色兜底」，会以为插件坏了。
            // 只拦这一档，其它档位照常切换。
            if ((BackgroundKind)clamped == BackgroundKind.WebPage && !WebView2Availability.IsAvailable)
            {
                BackgroundKindHint = WebView2Availability.UnavailableReason;
                OnPropertyChanged(nameof(BackgroundKindHint));
                OnPropertyChanged(nameof(HasBackgroundKindHint));

                // 设置没变，但 ComboBox 已经把自己挪到新档了：必须让绑定重新读一次旧值。
                // 不能在 setter 里同步通知——此刻 TwoWay 绑定正处在「写回源」的流程里，
                // 同步再通知会被当成同一次更新而忽略，ComboBox 就停在那一档、设置却没变
                // （用户看到的就是「选了网页背景，但下面还是壁纸的行、也没有网页设置」）。
                Avalonia.Threading.Dispatcher.UIThread.Post(
                    () => OnPropertyChanged(nameof(BackgroundKindIndex)),
                    Avalonia.Threading.DispatcherPriority.Background);
                return;
            }

            _settings.BackgroundKind = clamped;
            OnPropertyChanged(nameof(BackgroundKindIndex));
            // 1.4 起有五档，各露各的行：统一在一处通知，避免以后再加档位漏发
            NotifyBackgroundKindVisibility();
            SchedulePreviewSync();
        }
    }

    /// <summary>切档后把「哪几行该露出来」统一通知一遍（可见性都是直接读设置的 getter）。</summary>
    private void NotifyBackgroundKindVisibility()
    {
        OnPropertyChanged(nameof(IsWallpaperBackground));
        OnPropertyChanged(nameof(IsSolidColorBackground));
        OnPropertyChanged(nameof(IsCustomImageBackground));
        OnPropertyChanged(nameof(IsCurrentScreenBackground));
        OnPropertyChanged(nameof(IsWebBackground));
        OnPropertyChanged(nameof(IsTransparentBackground));
    }

    /// <summary>当前背景是不是「提取当前桌面壁纸」——景深放大、模糊半径两行只在此时露出。</summary>
    public bool IsWallpaperBackground => _settings.BackgroundKind == (int)BackgroundKind.Wallpaper;

    /// <summary>当前背景是不是纯色——背景颜色行只在此时露出。</summary>
    public bool IsSolidColorBackground => _settings.BackgroundKind == (int)BackgroundKind.SolidColor;

    /// <summary>当前背景是不是用户导入的那张图——背景图片、填充方式两行只在此时露出。</summary>
    public bool IsCustomImageBackground => _settings.BackgroundKind == (int)BackgroundKind.CustomImage;

    /// <summary>
    /// 当前画面：把获取那一刻的屏幕截屏做成固定模糊底图，是本地绘制的位图，不需要窗口透明。
    /// </summary>
    public bool IsCurrentScreenBackground => _settings.BackgroundKind == (int)BackgroundKind.CurrentScreen;

    /// <summary>网页背景：WebView2 在独立的下层窗口里画网页，组件叠在网页上。</summary>
    public bool IsWebBackground => _settings.BackgroundKind == (int)BackgroundKind.WebPage;

    /// <summary>网页：大屏窗口需要透明（背景由下层 WebView2 窗口提供）；当前画面已回到本地绘制，不再需要。</summary>
    public bool IsTransparentBackground => IsWebBackground;

    /// <summary>
    /// 背景档位的提示文案：只在「切换被拦下」时给出原因（例如 WebView2 不可用）。
    /// 正常切换时保持空串，设置页不必显示任何提示。
    /// </summary>
    public string BackgroundKindHint { get; private set; } = "";

    /// <summary>有没有「切换被拦下」的提示要显示（有才在背景类型下面露那一行）。</summary>
    public bool HasBackgroundKindHint => !string.IsNullOrEmpty(BackgroundKindHint);

    /// <summary>
    /// 「重新检测」：运行时可能是在 CI 开着的时候装上的，探测结果有缓存，需要手动丢一次。
    /// </summary>
    private void RefreshWebView2_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        WebView2Availability.Refresh();
        BackgroundKindHint = WebView2Availability.IsAvailable ? "" : WebView2Availability.UnavailableReason;
        OnPropertyChanged(nameof(BackgroundKindHint));
        OnPropertyChanged(nameof(HasBackgroundKindHint));
    }

    // ===== 壁纸：景深放大 + 模糊半径 =====

    /// <summary>景深放大：壁纸放大多少倍来铺满（1.0 ~ 1.6），越大边缘裁得越多、越不容易露出黑边。</summary>
    public double WallpaperZoom
    {
        get => _settings.WallpaperZoom;
        set
        {
            if (Math.Abs(_settings.WallpaperZoom - value) < 0.001) return;
            _settings.WallpaperZoom = value;
            OnPropertyChanged(nameof(WallpaperZoom));
            OnPropertyChanged(nameof(WallpaperZoomText));
            SchedulePreviewSync();
        }
    }

    public string WallpaperZoomText => $"{_settings.WallpaperZoom:0.##}×";

    /// <summary>壁纸模糊半径（0 ~ 64，0 = 不模糊）。半径按屏幕宽度换算，大屏小屏观感一致。</summary>
    public double WallpaperBlurRadius
    {
        get => _settings.WallpaperBlurRadius;
        set
        {
            if (Math.Abs(_settings.WallpaperBlurRadius - value) < 0.01) return;
            _settings.WallpaperBlurRadius = value;
            OnPropertyChanged(nameof(WallpaperBlurRadius));
            OnPropertyChanged(nameof(WallpaperBlurRadiusText));
            SchedulePreviewSync();
        }
    }

    public string WallpaperBlurRadiusText => $"{_settings.WallpaperBlurRadius:0}";

    /// <summary>开屏/退场动画速率（0.5 ~ 2.0 倍，越大越快，1.0 = 默认时长）。</summary>
    public double AnimationSpeed
    {
        get => _settings.AnimationSpeed;
        set
        {
            if (Math.Abs(_settings.AnimationSpeed - value) < 0.005) return;
            _settings.AnimationSpeed = value;
            OnPropertyChanged(nameof(AnimationSpeed));
            OnPropertyChanged(nameof(AnimationSpeedText));
        }
    }

    public string AnimationSpeedText => $"{_settings.AnimationSpeed:0.00}×";

    // ===== 自定义图片 =====

    /// <summary>当前背景图的文件名；没选就是空。</summary>
    public string BackgroundImageSummary
        => BackgroundImageStore.ResolvePath(_settings.BackgroundImageFile) is null
            ? "未选择（退回纯色底）"
            : _settings.BackgroundImageFile;

    public string BackgroundImageHint { get; private set; } = "选中的图片会复制一份到插件配置目录，原图之后挪走也不影响";

    /// <summary>填充方式：0 铺满裁切 / 1 完整显示 / 2 拉伸。</summary>
    public int BackgroundImageStretchIndex
    {
        get => _settings.BackgroundImageStretch;
        set
        {
            if (_settings.BackgroundImageStretch == value) return;
            _settings.BackgroundImageStretch = value;
            OnPropertyChanged(nameof(BackgroundImageStretchIndex));
            SchedulePreviewSync();
        }
    }

    private async void PickBackgroundImage_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择背景图片",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("图片")
                    {
                        Patterns = ["*.jpg", "*.jpeg", "*.png", "*.bmp", "*.webp", "*.gif"],
                    },
                ],
            });

            if (files.Count == 0) return;
            var source = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) return;

            // 复制/校验/清理旧图是慢 IO（一张图可能几十 MB）：丢给线程池。
            // 属性写入必须回 UI 线程（绑定通知在非 UI 线程触发会踩到布局）。
            var imported = await Task.Run(() => BackgroundImageStore.Import(source, "background"));
            _settings.BackgroundImageFile = imported;
            BackgroundImageHint = $"已导入背景图：{Path.GetFileName(source)}";
            NotifyBackgroundChanged();
        }
        catch (Exception ex)
        {
            BackgroundImageHint = "导入失败：" + ex.Message;
            OnPropertyChanged(nameof(BackgroundImageHint));
        }
    }

    private void ClearBackgroundImage_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        BackgroundImageStore.Clear(_settings);
        BackgroundImageHint = "已清除，退回纯色底";
        NotifyBackgroundChanged();
    }

    private void NotifyBackgroundChanged()
    {
        OnPropertyChanged(nameof(BackgroundImageSummary));
        OnPropertyChanged(nameof(BackgroundImageHint));
        RefreshThemeFromBackground();   // 「自动」主题档要按新图重判一次
    }

    // ===== 网页背景地址（1.4.0.0） =====

    /// <summary>
    /// 网页背景地址。写入前统一清洗：没写协议补 https://，非 http/https/file/about 的协议
    /// （javascript: 之类）不接受——设置页和 BackgroundExtrasPanel 都走同一个入口，
    /// 免得两处各写一套校验、行为不一致。
    /// </summary>
    public string BackgroundWebUrl
    {
        get => _settings.BackgroundWebUrl;
        set
        {
            var normalized = WebViewHost.NormalizeUrl(value);
            if (normalized.Length == 0) return;
            if (string.Equals(_settings.BackgroundWebUrl, normalized, StringComparison.Ordinal)) return;
            _settings.BackgroundWebUrl = normalized;
            OnPropertyChanged(nameof(BackgroundWebUrl));
        }
    }

    // ===== 背景明暗 =====

    /// <summary>背景明暗：负数把整张背景压暗、正数提亮（0 = 不调），保证背景再花字也读得清。</summary>
    public double BackgroundDim
    {
        get => _settings.BackgroundDim;
        set
        {
            if (Math.Abs(_settings.BackgroundDim - value) < 0.01) return;
            _settings.BackgroundDim = value;
            OnPropertyChanged(nameof(BackgroundDim));
            OnPropertyChanged(nameof(BackgroundDimText));
            RefreshThemeFromBackground();
        }
    }

    public string BackgroundDimText => _settings.BackgroundDim switch
    {
        > 0.5 => $"提亮 {_settings.BackgroundDim:0}%",
        < -0.5 => $"压暗 {-_settings.BackgroundDim:0}%",
        _ => "不调",
    };
}
