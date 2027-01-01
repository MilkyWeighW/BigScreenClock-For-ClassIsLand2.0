using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Enums.SettingsWindow;
using FluentAvalonia.UI.Controls;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.ViewModels;

namespace LargeScreenClockRevived.Settings;

[SettingsPageInfo("com.largescreenclockrevived.settings", "大屏时钟", SettingsPageCategory.External)]
[FullWidthPage]
public partial class SettingsPage : ClassIsland.Core.Abstractions.Controls.SettingsPageBase
{
    private readonly SettingsPageViewModel _viewModel;
    private readonly List<Slider> _layoutSliders = new();
    private IPointer? _layoutPointer;

    public SettingsPage()
        : this(
            Plugin.Settings!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!)
    {
    }

    public SettingsPage(
        PluginSettings settings,
        ClockViewModelFactory viewModelFactory,
        ClockSessionController clockSessionController,
        CameraActivityService cameraService,
        EarthquakeReader earthquakeReader,
        DecibelMeterService decibelService,
        SettingsService settingsService,
        PresetService presetService,
        BackgroundCoordinator backgroundCoordinator)
    {
        InitializeComponent();
        _viewModel = new SettingsPageViewModel(
            settings,
            settingsService ?? throw new InvalidOperationException("SettingsPage 需要 SettingsService"),
            presetService ?? throw new InvalidOperationException("SettingsPage 需要 PresetService"),
            new AvaloniaFileDialogService(() => TopLevel.GetTopLevel(this)),
            viewModelFactory ?? throw new InvalidOperationException("SettingsPage 需要 ClockViewModelFactory"),
            clockSessionController ?? throw new InvalidOperationException("SettingsPage 需要 ClockSessionController"),
            cameraService ?? throw new InvalidOperationException("SettingsPage 需要 CameraActivityService"),
            earthquakeReader ?? throw new InvalidOperationException("SettingsPage 需要 EarthquakeReader"),
            decibelService ?? throw new InvalidOperationException("SettingsPage 需要 DecibelMeterService"),
            Plugin.ConfigFolder ?? "",
            backgroundCoordinator ?? throw new InvalidOperationException("SettingsPage 需要 BackgroundCoordinator"));
        DataContext = _viewModel;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeVariantChanged += (_, _) => _viewModel.SetDarkTheme(ActualThemeVariant != ThemeVariant.Light);

        _viewModel.InitializeTheme(ActualThemeVariant != ThemeVariant.Light);
#if DEBUG
        InstallDebugSettings();
#endif
    }

    public SettingsPageViewModel ViewModel => _viewModel;

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _viewModel.IsLayoutPointerBusy = IsLayoutPointerBusy;
        HookLayoutSliders();
        var size = ResolvePreviewSize();
        _viewModel.UpdatePreviewSize(size);
        _viewModel.Activate(size);
        try { PreviewClockSurface.Background.Apply(_viewModel.Settings, true); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] 应用预览背景失败：{ex.Message}");
        }
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        _viewModel.Deactivate();
        try { PreviewClockSurface.Background.ReleaseBitmaps(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] 释放预览背景位图失败：{ex.Message}");
        }

        _layoutPointer = null;
    }

    private Size ResolvePreviewSize()
    {
        try
        {
            var top = TopLevel.GetTopLevel(this);
            var screens = top?.Screens;
            var screen = screens?.Primary;
            if (top is Window window && screens?.ScreenFromWindow(window) is { } own)
                screen = own;

            if (screen is { } s && s.Bounds.Width > 0 && s.Bounds.Height > 0)
            {
                var scale = s.Scaling > 0 ? s.Scaling : 1.0;
                return new Size(s.Bounds.Width / scale, s.Bounds.Height / scale);
            }
        }
        catch
        {
        }

        return new Size(1920, 1080);
    }

    private void HookLayoutSliders()
    {
        if (_layoutSliders.Count > 0) return;

        _layoutSliders.AddRange(new[]
        {
            ClockFontSlider, CountFontSlider,
            CameraAlertFontSlider,
        });

        foreach (var slider in _layoutSliders)
        {
            slider.AddHandler(PointerPressedEvent, OnLayoutSliderPressed, RoutingStrategies.Tunnel, true);
            slider.AddHandler(PointerReleasedEvent, OnLayoutSliderReleased, RoutingStrategies.Tunnel, true);
            slider.AddHandler(PointerCaptureLostEvent, OnLayoutSliderReleased, RoutingStrategies.Tunnel, true);
        }
    }

    private void OnLayoutSliderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _layoutPointer = e.Pointer;
        _viewModel.BeginLayoutPointerAdjust();
    }

    private void OnLayoutSliderReleased(object? sender, RoutedEventArgs e)
    {
        if (_layoutPointer is null) return;
        _layoutPointer = null;
        _viewModel.EndLayoutPointerAdjust();
    }

    private bool IsLayoutPointerBusy()
    {
        if (_layoutPointer?.Captured is not Visual captured) return false;

        foreach (var slider in _layoutSliders)
            if (ReferenceEquals(captured, slider) || slider.GetVisualDescendants().Contains(captured))
                return true;

        return false;
    }

    private void AddComponent_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ComponentSettingItem item })
            _viewModel.AddComponent(item);
    }

    private void ResetComponent_Click(object? sender, RoutedEventArgs e)
    {
        var target = (sender as Control)?.DataContext as ComponentSettingItem ?? _viewModel.SelectedComponent;
        _viewModel.ResetComponent(target);
    }

    private void MoveEarlier_Click(object? sender, RoutedEventArgs e) => _viewModel.MoveSelectedComponent(-1);

    private void MoveLater_Click(object? sender, RoutedEventArgs e) => _viewModel.MoveSelectedComponent(+1);

    private void RefreshCameras_Click(object? sender, RoutedEventArgs e)
        => _viewModel.RefreshCamerasCommand.Execute(null);

    private void RefreshMicrophones_Click(object? sender, RoutedEventArgs e)
        => _viewModel.RefreshMicrophonesCommand.Execute(null);

    private void OpenLogFolder_Click(object? sender, RoutedEventArgs e)
        => _viewModel.OpenLogFolderCommand.Execute(null);

    private void TestButton_Click(object? sender, RoutedEventArgs e)
        => _viewModel.TestClockCommand.Execute(null);

    private void PickBackgroundImage_Click(object? sender, RoutedEventArgs e)
        => _viewModel.PickBackgroundImageCommand.Execute(null);

    private void ClearBackgroundImage_Click(object? sender, RoutedEventArgs e)
        => _viewModel.ClearBackgroundImageCommand.Execute(null);

    private void SavePreset_Click(object? sender, RoutedEventArgs e)
        => _viewModel.SavePresetCommand.Execute(null);

    private void ApplyPreset_Click(object? sender, RoutedEventArgs e)
        => _viewModel.ApplyPresetCommand.Execute(null);

    private void ExportPreset_Click(object? sender, RoutedEventArgs e)
        => _viewModel.ExportPresetCommand.Execute(null);

    private void ImportPreset_Click(object? sender, RoutedEventArgs e)
        => _viewModel.ImportPresetCommand.Execute(null);

    private void DeletePreset_Click(object? sender, RoutedEventArgs e)
        => _viewModel.DeletePresetCommand.Execute(null);

    private async void ResetAllSettings_Click(object? sender, RoutedEventArgs e)
    {
        var root = TopLevel.GetTopLevel(this);
        if (root is null) return;

        var dialog = new TaskDialog
        {
            Header = "重置所有设置？",
            Content = "所有设置将恢复默认，无法撤销。",
            XamlRoot = root,
            Buttons =
            {
                new TaskDialogButton("取消", false),
                new TaskDialogButton("重置", true) { IsDefault = true },
            },
        };

        var result = await dialog.ShowAsync();
        if (result is not bool confirmed || !confirmed) return;
        await _viewModel.ResetAllSettingsCommand.ExecuteAsync();
    }
}
