#if DEBUG
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Views;

public partial class FullScreenClockWindow
{
    private const double DebugWindowWidth = 960;
    private const double DebugWindowHeight = 540;
    private const double DebugWindowMinWidth = 640;
    private const double DebugWindowMinHeight = 360;

    private bool _debugWindowedMode;
    private PluginSettings? _debugWindowSettings;
    private double _debugWindowWidth = DebugWindowWidth;
    private double _debugWindowHeight = DebugWindowHeight;
    private PixelPoint? _debugWindowPosition;

    private bool IsWindowedMode => _debugWindowedMode;

    private void HookDebugWindowMode()
    {
        _debugWindowSettings = Plugin.Settings;
        if (_debugWindowSettings is { } settings)
        {
            _debugWindowedMode = settings.DebugWindowedMode;
            settings.PropertyChanged += OnDebugWindowSettingChanged;
        }

        Closed += (_, _) => UnhookDebugWindowMode();
        if (_debugWindowedMode) ApplyWindowedConfiguration();
    }

    private void UnhookDebugWindowMode()
    {
        if (_debugWindowSettings is not null)
            _debugWindowSettings.PropertyChanged -= OnDebugWindowSettingChanged;
        _debugWindowSettings = null;
    }

    private void OnDebugWindowSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not nameof(PluginSettings.DebugWindowedMode)) return;
        SetDebugWindowedMode(_debugWindowSettings?.DebugWindowedMode == true);
    }

    private void SetDebugWindowedMode(bool enabled)
    {
        if (_debugWindowedMode == enabled) return;
        if (enabled)
            EnterDebugWindowedMode();
        else
            LeaveDebugWindowedMode();
    }

    private void EnterDebugWindowedMode()
    {
        _debugWindowedMode = true;
        _topmostGuardTimer.Stop();
        _fullTimer.Stop();

        if (IsVisible && WindowState != WindowState.Normal)
            WindowState = WindowState.Normal;

        ApplyWindowedConfiguration();
    }

    private void LeaveDebugWindowedMode()
    {
        if (IsVisible && WindowState == WindowState.Normal)
            SaveDebugWindowBounds();

        _debugWindowedMode = false;
        Topmost = true;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        MinWidth = 0;
        MinHeight = 0;

        if (IsVisible)
        {
            WindowState = WindowState.FullScreen;
            EnsureFullScreenState();
            ArrangeClassIslandTopmost();
            UpdateTopmostGuardTimer();
        }
        else
        {
            WindowState = WindowState.FullScreen;
        }
    }

    private void ApplyWindowedConfiguration()
    {
        Topmost = false;
        SystemDecorations = SystemDecorations.Full;
        CanResize = true;
        MinWidth = DebugWindowMinWidth;
        MinHeight = DebugWindowMinHeight;
        Width = Math.Max(DebugWindowMinWidth, _debugWindowWidth);
        Height = Math.Max(DebugWindowMinHeight, _debugWindowHeight);

        if (IsVisible)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            if (_debugWindowPosition is { } position)
                Position = position;
            else
                CenterWindowedWindow();
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private void SaveDebugWindowBounds()
    {
        if (!double.IsFinite(Width) || !double.IsFinite(Height)) return;
        _debugWindowWidth = Math.Max(DebugWindowMinWidth, Width);
        _debugWindowHeight = Math.Max(DebugWindowMinHeight, Height);
        _debugWindowPosition = Position;
    }

    private void CenterWindowedWindow()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;

        var scale = screen.Scaling > 0 ? screen.Scaling : 1;
        var area = screen.WorkingArea;
        var width = (int)Math.Round(Width * scale);
        var height = (int)Math.Round(Height * scale);
        Position = new PixelPoint(
            area.X + Math.Max(0, (area.Width - width) / 2),
            area.Y + Math.Max(0, (area.Height - height) / 2));
    }
}
#endif
