

using Avalonia.Controls;
using Avalonia.Platform.Storage;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.Views;

namespace LargeScreenClockRevived.Settings;

public partial class SettingsPage
{

    public BackdropLayerSettings BaseLayer => _settings.BaseLayer;

    public BackdropLayerSettings FilterLayer => _settings.FilterLayer;

    public BackdropLayerSettings AnimeLayer => _settings.AnimeLayer;

    private int _selectedLayerIndex;

    public int SelectedLayerIndex
    {
        get => _selectedLayerIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, 1);
            if (_selectedLayerIndex == clamped) return;
            _selectedLayerIndex = clamped;

            OnPropertyChanged(nameof(SelectedLayerIndex));
            OnPropertyChanged(nameof(SelectedLayer));
            OnPropertyChanged(nameof(IsBaseLayerSelected));
            OnPropertyChanged(nameof(IsFilterLayerSelected));
        }
    }

    public BackdropLayerSettings SelectedLayer => _selectedLayerIndex switch
    {
        1 => _settings.FilterLayer,
        _ => _settings.BaseLayer,
    };

    public bool IsBaseLayerSelected => _selectedLayerIndex == 0;

    public bool IsFilterLayerSelected => _selectedLayerIndex == 1;

    public string FilterImageSummary => string.IsNullOrWhiteSpace(_settings.FilterLayer.ImageFile)
            ? "未选择"
            : _settings.FilterLayer.ImageFile;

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

            var prefix = texture ? "texture" : "filter";
            var name = await Task.Run(() => BackgroundImageStore.Import(source, prefix));

            if (texture) _settings.FilterLayer.TextureFile = name;
            else _settings.FilterLayer.ImageFile = name;

            OnPropertyChanged(nameof(FilterImageSummary));
            OnPropertyChanged(nameof(FilterTextureSummary));
        }
        catch (Exception ex)
        {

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
            var clamped = Math.Clamp(value, 0, (int)BackgroundKind.CurrentScreen);
            if (_settings.BackgroundKind == clamped) return;

            _settings.BackgroundKind = clamped;
            OnPropertyChanged(nameof(BackgroundKindIndex));

            NotifyBackgroundKindVisibility();
            SchedulePreviewSync();
        }
    }

    private void NotifyBackgroundKindVisibility()
    {
        OnPropertyChanged(nameof(IsWallpaperBackground));
        OnPropertyChanged(nameof(IsSolidColorBackground));
        OnPropertyChanged(nameof(IsCustomImageBackground));
        OnPropertyChanged(nameof(IsCurrentScreenBackground));
    }

    public bool IsWallpaperBackground => _settings.BackgroundKind == (int)BackgroundKind.Wallpaper;

    public bool IsSolidColorBackground => _settings.BackgroundKind == (int)BackgroundKind.SolidColor;

    public bool IsCustomImageBackground => _settings.BackgroundKind == (int)BackgroundKind.CustomImage;

    public bool IsCurrentScreenBackground => _settings.BackgroundKind == (int)BackgroundKind.CurrentScreen;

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

    public string BackgroundImageSummary
            => BackgroundImageStore.ResolvePath(_settings.BackgroundImageFile) is null
                ? "未选择"
                : _settings.BackgroundImageFile;

    public string BackgroundImageHint { get; private set; } = "图片会复制到配置目录";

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

            var imported = await Task.Run(() => BackgroundImageStore.Import(source, "background"));
            _settings.BackgroundImageFile = imported;
            BackgroundImageHint = Path.GetFileName(source);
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
        BackgroundImageHint = "已清除";
        NotifyBackgroundChanged();
    }

    private void NotifyBackgroundChanged()
    {
        OnPropertyChanged(nameof(BackgroundImageSummary));
        OnPropertyChanged(nameof(BackgroundImageHint));
        RefreshThemeFromBackground();
    }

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
