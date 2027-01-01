using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Settings;

public sealed partial class SettingsPageViewModel
{
    public AsyncCommand PickBackgroundImageCommand { get; private set; } = null!;
    public AsyncCommand ClearBackgroundImageCommand { get; private set; } = null!;

    public BackdropLayerSettings BaseLayer => _settings.BaseLayer;

    public int BackgroundKindIndex
    {
        get => _settings.BackgroundKind;
        set
        {
            var clamped = Math.Clamp(value, 0, (int)BackgroundKind.CurrentScreen);
            if (_settings.BackgroundKind == clamped) return;
            Commit(s => s.BackgroundKind = clamped);
            OnPropertyChanged();
            NotifyBackgroundKindVisibility();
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
                Commit(s => s.CurrentScreenZoom = next);
            }
            else
            {
                if (Math.Abs(_settings.WallpaperZoom - next) < 0.001) return;
                Commit(s => s.WallpaperZoom = next);
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(BackgroundZoomText));
            Preview.ScheduleRefresh();
        }
    }

    public string BackgroundZoomText => $"{BackgroundZoom:0.##}×";

    public double WallpaperBlurRadius
    {
        get => _settings.WallpaperBlurRadius;
        set
        {
            if (Math.Abs(_settings.WallpaperBlurRadius - value) < 0.01) return;
            Commit(s => s.WallpaperBlurRadius = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(WallpaperBlurRadiusText));
            Preview.ScheduleRefresh();
        }
    }

    public string WallpaperBlurRadiusText => $"{_settings.WallpaperBlurRadius:0}";

    public double AnimationSpeed
    {
        get => _settings.AnimationSpeed;
        set
        {
            if (Math.Abs(_settings.AnimationSpeed - value) < 0.005) return;
            Commit(s => s.AnimationSpeed = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(AnimationSpeedText));
        }
    }

    public string AnimationSpeedText => $"{_settings.AnimationSpeed:0.00}×";

    public string BackgroundImageSummary
        => BackgroundImageStore.ResolvePath(_settings.BackgroundImageFile) is null
            ? "未选择"
            : _settings.BackgroundImageFile;

    private string _backgroundImageHint = "图片会复制到配置目录";

    public string BackgroundImageHint
    {
        get => _backgroundImageHint;
        private set
        {
            if (string.Equals(_backgroundImageHint, value, StringComparison.Ordinal)) return;
            _backgroundImageHint = value;
            OnPropertyChanged();
        }
    }

    public int BackgroundImageStretchIndex
    {
        get => _settings.BackgroundImageStretch;
        set
        {
            if (_settings.BackgroundImageStretch == value) return;
            Commit(s => s.BackgroundImageStretch = value);
            OnPropertyChanged();
        }
    }

    private async Task PickBackgroundImageAsync()
    {
        try
        {
            var source = await _fileDialogs.OpenFileAsync(
                "选择背景图片",
                ["*.jpg", "*.jpeg", "*.png", "*.bmp", "*.webp", "*.gif"]);
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) return;

            var imported = await Task.Run(() => BackgroundImageStore.Import(source, "background"));
            Commit(s => s.BackgroundImageFile = imported);
            BackgroundImageHint = Path.GetFileName(source);
            NotifyBackgroundChanged();
        }
        catch (Exception ex)
        {
            BackgroundImageHint = "导入失败：" + ex.Message;
        }
    }

    private Task ClearBackgroundImageAsync()
    {
        BackgroundImageStore.ClearFile();
        Commit(s => s.BackgroundImageFile = "");
        BackgroundImageHint = "已清除";
        NotifyBackgroundChanged();
        return Task.CompletedTask;
    }

    private void NotifyBackgroundChanged()
    {
        OnPropertyChanged(nameof(BackgroundImageSummary));
        OnPropertyChanged(nameof(BackgroundImageHint));
        Preview.ScheduleRefresh();
    }

    public double BackgroundDim
    {
        get => _settings.BackgroundDim;
        set
        {
            if (Math.Abs(_settings.BackgroundDim - value) < 0.01) return;
            Commit(s => s.BackgroundDim = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(BackgroundDimText));
            Preview.ScheduleRefresh();
        }
    }

    public string BackgroundDimText => _settings.BackgroundDim switch
    {
        > 0.5 => $"提亮 {_settings.BackgroundDim:0}%",
        < -0.5 => $"压暗 {-_settings.BackgroundDim:0}%",
        _ => "不调",
    };
}
