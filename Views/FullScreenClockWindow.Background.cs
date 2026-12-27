using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Views;

public partial class FullScreenClockWindow
{
    private PluginSettings? _backgroundSettings;
    private bool _backgroundHooked;
    private bool _syncingBg;

    private static readonly WindowTransparencyLevel[] OpaqueHint =
        {
        WindowTransparencyLevel.None,
    };

    private void HookBackgroundModes()
    {
        if (_backgroundHooked) return;
        _backgroundHooked = true;

        _backgroundSettings = Plugin.Settings;
        TransparencyLevelHint = OpaqueHint;
        Background = ResolveWindowBackground();

        Opened += (_, _) => SyncBackgroundMode();
        Closed += (_, _) => ReleaseBackgroundMode();

        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
            {
                if (IsVisible) SyncBackgroundMode();
                else ReleaseBackgroundBitmaps();
            }
            else if (e.Property == WindowStateProperty)
            {
                SyncBackgroundMode();
            }
            else if (e.Property == TopLevel.ActualTransparencyLevelProperty)
            {
                SyncBackgroundMode();
            }
        };

        if (_backgroundSettings is not null)
            _backgroundSettings.PropertyChanged += OnBackgroundSettingChanged;
    }

    private void OnBackgroundSettingChanged(object? sender, PropertyChangedEventArgs e)
    {

        if (e.PropertyName is nameof(PluginSettings.BackgroundKind)
            or nameof(PluginSettings.BackgroundColor))
        {
            SyncBackgroundMode();
        }
    }

    private void SyncBackgroundMode()
    {

        if (_syncingBg) return;
        _syncingBg = true;
        try
        {
            if (!IsVisible) return;
            Background = ResolveWindowBackground();
        }
        catch
        {

        }
        finally
        {
            _syncingBg = false;
        }
    }

    private IBrush ResolveWindowBackground()
    {
        var hex = _backgroundSettings?.BackgroundColor ?? Plugin.Settings?.BackgroundColor;
        return Color.TryParse(hex, out var color) ? new SolidColorBrush(color) : Brushes.Black;
    }

    private void ReleaseBackgroundBitmaps()
    {
        try
        {
            Surface?.Background?.ReleaseBitmaps();
        }
        catch
        {

        }
    }

    private void ReleaseBackgroundMode()
    {
        if (_backgroundSettings is not null)
        {
            _backgroundSettings.PropertyChanged -= OnBackgroundSettingChanged;
            _backgroundSettings = null;
        }
    }
}
