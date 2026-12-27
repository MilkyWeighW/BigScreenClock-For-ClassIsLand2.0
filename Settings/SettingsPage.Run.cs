using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using FluentAvalonia.UI.Controls;

namespace LargeScreenClockRevived.Settings;

public partial class SettingsPage
{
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

        _settings.ResetAllToDefaults();

        RefreshComponentItemsAfterReset();
        LoadAllCourseNames();
        RestoreSelectedCourses();
        _ = LoadCameraDevicesAsync();

        NotifyAllSettingsBindings();
        NotifyAllColorsChanged();
        SchedulePreviewSync();
    }

    private void NotifyAllSettingsBindings()
    {
        foreach (var property in GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0) continue;
            OnPropertyChanged(property.Name);
        }
    }
}
