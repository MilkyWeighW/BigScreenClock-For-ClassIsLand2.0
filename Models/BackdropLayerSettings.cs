using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace LargeScreenClockRevived.Models;

public enum BackdropSourceKind
{

    SolidColor = 0,

    CustomImage = 1,

    CurrentScreen = 2,

    Wallpaper = 3,

}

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
    private string _tintColor = "#000000";
    private double _tintStrength = 20;
    private double _blurRadius;
    private double _depthZoom = 115;

    public bool Enabled
    {
        get => _enabled;
        set => Set(ref _enabled, value);
    }

    public int SourceKind
    {
        get => _sourceKind;
        set => Set(ref _sourceKind, Math.Clamp(value, 0, 3));
    }

    public string Color
    {
        get => _color;
        set => Set(ref _color, value ?? "");
    }

    public string ImageFile
    {
        get => _imageFile;
        set => Set(ref _imageFile, value ?? "");
    }

    public string TextureFile
    {
        get => _textureFile;
        set => Set(ref _textureFile, value ?? "");
    }

    public double TextureOpacity
    {
        get => _textureOpacity;
        set => Set(ref _textureOpacity, Math.Clamp(value, 0, 100));
    }

    public double Brightness
    {
        get => _brightness;
        set => Set(ref _brightness, Math.Clamp(value, -100, 100));
    }

    public double Opacity
    {
        get => _opacity;
        set => Set(ref _opacity, Math.Clamp(value, 0, 100));
    }

    public double Scale
    {
        get => _scale;
        set => Set(ref _scale, Math.Clamp(value, 50, 200));
    }

    public string TintColor
    {
        get => _tintColor;
        set => Set(ref _tintColor, value ?? "");
    }

    public double TintStrength
    {
        get => _tintStrength;
        set => Set(ref _tintStrength, Math.Clamp(value, 0, 100));
    }

    public double BlurRadius
    {
        get => _blurRadius;
        set => Set(ref _blurRadius, Math.Clamp(value, 0, 64));
    }

    public double DepthZoom
    {
        get => _depthZoom;
        set => Set(ref _depthZoom, Math.Clamp(value, 100, 180));
    }

    [JsonIgnore]
    public bool IsDefault =>
            !Enabled && SourceKind == 0 && string.IsNullOrEmpty(ImageFile) &&
            string.IsNullOrEmpty(TextureFile) && Math.Abs(TextureOpacity - 100) < 0.01 &&
            Math.Abs(Brightness) < 0.01 && Math.Abs(Opacity - 100) < 0.01 &&
            Math.Abs(Scale - 100) < 0.01 &&
            string.Equals(TintColor, "#000000", StringComparison.OrdinalIgnoreCase) &&
            Math.Abs(TintStrength - 20) < 0.01 && Math.Abs(BlurRadius) < 0.01 &&
            Math.Abs(DepthZoom - 115) < 0.01;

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
        TintColor = "#000000";
        TintStrength = 20;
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
