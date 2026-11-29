using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace LargeScreenClockRevived.Models;

/// <summary>
/// 背景图层的来源（1.4.3.0 的四层堆叠里，base / filter / anime 各自选一种）。
///
/// 取值与 <see cref="BackgroundKind"/> 的整数一致，方便老配置迁移：
/// 0 = A 颜色填充、1 = B 自定义图片、2 = C 截屏（当前画面）、3 = D 壁纸、4 = E 网页。
/// 网页只对 base 有意义：它由下层 WebView2 窗口提供，另外两层不参与。
/// </summary>
public enum BackdropSourceKind
{
    /// <summary>A：颜色填充（<see cref="BackdropLayerSettings.Color"/>）。</summary>
    SolidColor = 0,

    /// <summary>B：自定义图片（<see cref="BackdropLayerSettings.ImageFile"/>）。</summary>
    CustomImage = 1,

    /// <summary>C：截屏（「当前画面」）。base 选它时开屏会走截屏动画。</summary>
    CurrentScreen = 2,

    /// <summary>D：当前桌面壁纸（只按静态图处理）。</summary>
    Wallpaper = 3,

    /// <summary>E：网页（仅 base 层有效）。</summary>
    WebPage = 4,
}

/// <summary>
/// 一层背景的全部可调项（1.4.3.0）。base / filter / anime 三层各持一份。
///
/// 字段与方案里的 a~f 一一对应：
/// * a <see cref="Brightness"/>：亮度，负压暗 / 正提亮；
/// * b <see cref="Opacity"/>：透明度（设置值 × 运行时透明度，相乘）；
/// * c <see cref="Scale"/>：大小（常规缩放，百分比）；
/// * d <see cref="TintColor"/>：颜色附加（配合 <see cref="TintStrength"/> 控制混合程度）；
/// * e <see cref="BlurRadius"/>：模糊半径（base 的模糊由 WallpaperService 烘，filter/anime 各自处理）；
/// * f <see cref="DepthZoom"/>：景深比例，**只用于启动动画放大**，不是常规缩放属性。
///
/// filter 层另有 <see cref="TextureFile"/> / <see cref="TextureOpacity"/>：纹理叠加（来源 B）。
/// </summary>
public sealed class BackdropLayerSettings : INotifyPropertyChanged
{
    private bool _enabled;
    private int _sourceKind;
    private string _color = "#FF1B1B1F";
    private string _imageFile = "";
    private string _textureFile = "";
    private double _textureOpacity = 100;
    private double _brightness;
    private double _opacity = 100;
    private double _scale = 100;
    private string _tintColor = "";
    private double _tintStrength = 35;
    private double _blurRadius;
    private double _depthZoom = 115;

    /// <summary>这一层开不开。base 永远算开；filter / anime 默认关。</summary>
    public bool Enabled
    {
        get => _enabled;
        set => Set(ref _enabled, value);
    }

    /// <summary>来源（见 <see cref="BackdropSourceKind"/>）。base 层的来源仍以 <see cref="PluginSettings.BackgroundKind"/> 为准。</summary>
    public int SourceKind
    {
        get => _sourceKind;
        set => Set(ref _sourceKind, Math.Clamp(value, 0, 4));
    }

    /// <summary>A 档的颜色（HEX）。空 = 用主题底色。</summary>
    public string Color
    {
        get => _color;
        set => Set(ref _color, value ?? "");
    }

    /// <summary>B 档的图片文件名（相对插件配置目录）。</summary>
    public string ImageFile
    {
        get => _imageFile;
        set => Set(ref _imageFile, value ?? "");
    }

    /// <summary>纹理叠加的文件名（filter 层专用，来源 B）。空 = 不叠加。</summary>
    public string TextureFile
    {
        get => _textureFile;
        set => Set(ref _textureFile, value ?? "");
    }

    /// <summary>纹理叠加的强度（0~100）。</summary>
    public double TextureOpacity
    {
        get => _textureOpacity;
        set => Set(ref _textureOpacity, Math.Clamp(value, 0, 100));
    }

    /// <summary>a：亮度（-100 全黑 ~ 100 全白，0 = 不改）。</summary>
    public double Brightness
    {
        get => _brightness;
        set => Set(ref _brightness, Math.Clamp(value, -100, 100));
    }

    /// <summary>b：透明度（0 = 完全透明，100 = 不透明）。</summary>
    public double Opacity
    {
        get => _opacity;
        set => Set(ref _opacity, Math.Clamp(value, 0, 100));
    }

    /// <summary>c：大小（百分比，50~200，100 = 原尺寸）。</summary>
    public double Scale
    {
        get => _scale;
        set => Set(ref _scale, Math.Clamp(value, 50, 200));
    }

    /// <summary>d：颜色附加（HEX，空 = 不加色）。</summary>
    public string TintColor
    {
        get => _tintColor;
        set => Set(ref _tintColor, value ?? "");
    }

    /// <summary>d 的混合程度（0~100）：颜色层的不透明度。</summary>
    public double TintStrength
    {
        get => _tintStrength;
        set => Set(ref _tintStrength, Math.Clamp(value, 0, 100));
    }

    /// <summary>e：模糊半径（0~64，按 1080p 视觉调）。</summary>
    public double BlurRadius
    {
        get => _blurRadius;
        set => Set(ref _blurRadius, Math.Clamp(value, 0, 64));
    }

    /// <summary>f：景深比例（100~180）：只用于启动动画的放大倍率，不做常规缩放。</summary>
    public double DepthZoom
    {
        get => _depthZoom;
        set => Set(ref _depthZoom, Math.Clamp(value, 100, 180));
    }

    /// <summary>这一层是不是全默认值（设置页拿它决定「恢复默认」灰不灰）。不存盘。</summary>
    [JsonIgnore]
    public bool IsDefault =>
        !Enabled && SourceKind == 0 && string.IsNullOrEmpty(ImageFile) &&
        string.IsNullOrEmpty(TextureFile) && Math.Abs(TextureOpacity - 100) < 0.01 &&
        Math.Abs(Brightness) < 0.01 && Math.Abs(Opacity - 100) < 0.01 &&
        Math.Abs(Scale - 100) < 0.01 && string.IsNullOrEmpty(TintColor) &&
        Math.Abs(TintStrength - 35) < 0.01 && Math.Abs(BlurRadius) < 0.01 &&
        Math.Abs(DepthZoom - 115) < 0.01;

    /// <summary>恢复默认（不动 <see cref="Enabled"/>：那由用户显式开关）。</summary>
    public void Reset()
    {
        SourceKind = 0;
        Color = "#FF1B1B1F";
        ImageFile = "";
        TextureFile = "";
        TextureOpacity = 100;
        Brightness = 0;
        Opacity = 100;
        Scale = 100;
        TintColor = "";
        TintStrength = 35;
        BlurRadius = 0;
        DepthZoom = 115;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
