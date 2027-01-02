using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using ClassIsland.Core;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.ViewModels;

namespace LargeScreenClockRevived.Views;

public partial class ClockSurface
{
    public new BackgroundLayer Background => BackLayer;

    internal GlassBackdropProvider GlassBackdrop { get; }

    public CornerRadius BackdropCornerRadius
    {
        get => BackLayer.CornerRadius;
        set => BackLayer.CornerRadius = value;
    }

    private bool _backdropBound;

    private void SetupBackdrop()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;

        if (!_backdropBound)
        {
            _backdropBound = true;

            HookSignals();
        }

        ApplyButtonHalo();
        ApplyBackdrop();
    }

    private void OnBackdropSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginSettings.BackgroundKind)
            or nameof(PluginSettings.BackgroundImageFile)
            or nameof(PluginSettings.BackgroundImageStretch)
            or nameof(PluginSettings.BackgroundDim)
            or nameof(PluginSettings.BackgroundColor)
            or nameof(PluginSettings.WallpaperZoom)
            or nameof(PluginSettings.CurrentScreenZoom)
            or nameof(PluginSettings.WallpaperBlurRadius)
            or nameof(PluginSettings.BaseLayer)
            or nameof(PluginSettings.AdjustingLayout))
            ApplyBackdrop();
    }

    private void ApplyBackdrop()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;
        if (Settings is not { } settings) return;

        BackLayer.Apply(settings, IsPreview);
        ApplyQuakeFrost(vm);
        UpdateGlassBackdrop();
    }

    private void UpdateGlassBackdrop()
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            GlassBackdrop.Clear();
            return;
        }

        if (Settings is not { } settings || !HasActiveGlass())
        {
            GlassBackdrop.Clear();
            return;
        }

        GlassBackdrop.Update(settings, Bounds.Size);
    }

    private bool HasActiveGlass()
    {
        if (Settings is not { } settings) return false;
        foreach (var id in PluginSettings.ClockComponentIds)
        {
            if (settings.GetComponentLayout(id).TextMaterial == ComponentLayout.TextMaterialGlass)
                return true;
        }

        return false;
    }

    private void ApplyQuakeFrost(FullScreenClockViewModel vm)
    {
        var light = vm.Chrome.IsLight;

        QuakeSheet.Background = new SolidColorBrush(light
            ? Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x59, 0x00, 0x00, 0x00));

        EqFrost.Background = new SolidColorBrush(light
            ? Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xC8, 0x12, 0x14, 0x1A));

        QuakeVeil.Background = new SolidColorBrush(light
            ? Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xE8, 0x08, 0x08, 0x0C));
    }

    private void UpdateSizeDependentLayout()
    {
        if (DataContext is not FullScreenClockViewModel vm) return;
        if (Bounds.Width <= 0) return;
        vm.EarthquakeAlertMaxWidth = Math.Max(240, Bounds.Width - 80 - 72);

        foreach (var sticker in _stickers.Values)
            ApplyStickerSize(sticker);

        ApplyBodyPositions();
    }
}
