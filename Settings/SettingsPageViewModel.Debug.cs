#if DEBUG
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Settings;

public sealed partial class SettingsPageViewModel
{
    public bool DebugShowComponentOutlines
    {
        get => _settings.DebugShowComponentOutlines;
        set
        {
            if (_settings.DebugShowComponentOutlines == value) return;
            Commit(s => s.DebugShowComponentOutlines = value);
            OnPropertyChanged();
        }
    }

    public bool DebugWindowedMode
    {
        get => _settings.DebugWindowedMode;
        set
        {
            if (_settings.DebugWindowedMode == value) return;
            Commit(s => s.DebugWindowedMode = value);
            OnPropertyChanged();
        }
    }
}
#endif
