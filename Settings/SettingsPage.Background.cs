

using Avalonia.Controls;
using Avalonia.Platform.Storage;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Settings;

public partial class SettingsPage
{

    public BackdropLayerSettings BaseLayer => _settings.BaseLayer;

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
        OnPropertyChanged(nameof(HasImageBackground));
        OnPropertyChanged(nameof(IsBlurSupported));
        OnPropertyChanged(nameof(BackgroundZoom));
        OnPropertyChanged(nameof(BackgroundZoomText));
    }

    public bool IsWallpaperBackground => _settings.BackgroundKind == (int)BackgroundKind.Wallpaper;

    public bool IsSolidColorBackground => _settings.BackgroundKind == (int)BackgroundKind.SolidColor;

    public bool IsCustomImageBackground => _settings.BackgroundKind == (int)BackgroundKind.CustomImage;

    public bool IsCurrentScreenBackground => _settings.BackgroundKind == (int)BackgroundKind.CurrentScreen;

    public bool HasImageBackground => !IsSolidColorBackground;

    public bool IsBlurSupported => IsWallpaperBackground || IsCurrentScreenBackground;

    public double BackgroundZoom
    {
        get => IsCurrentScreenBackground ? _settings.CurrentScreenZoom : _settings.WallpaperZoom;
        set
        {
            var next = Math.Clamp(value, 1.0, 1.8);
            if (IsCurrentScreenBackground)
            {
                if (Math.Abs(_settings.CurrentScreenZoom - next) < 0.001) return;
                _settings.CurrentScreenZoom = next;
            }
            else
            {
                if (Math.Abs(_settings.WallpaperZoom - next) < 0.001) return;
                _settings.WallpaperZoom = next;
            }
            OnPropertyChanged(nameof(BackgroundZoom));
            OnPropertyChanged(nameof(BackgroundZoomText));
            SchedulePreviewSync();
        }
    }

    public string BackgroundZoomText => $"{BackgroundZoom:0.##}×";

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
        RefreshBackgroundPreview();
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
            RefreshBackgroundPreview();
        }
    }

    public string BackgroundDimText => _settings.BackgroundDim switch
    {
        > 0.5 => $"提亮 {_settings.BackgroundDim:0}%",
        < -0.5 => $"压暗 {-_settings.BackgroundDim:0}%",
        _ => "不调",
    };
}
