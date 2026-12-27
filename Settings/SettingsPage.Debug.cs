#if DEBUG
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;

namespace LargeScreenClockRevived.Settings;

public partial class SettingsPage
{
    public bool DebugShowComponentOutlines
    {
        get => _settings.DebugShowComponentOutlines;
        set
        {
            _settings.DebugShowComponentOutlines = value;
            OnPropertyChanged(nameof(DebugShowComponentOutlines));
        }
    }

    public bool DebugWindowedMode
    {
        get => _settings.DebugWindowedMode;
        set
        {
            _settings.DebugWindowedMode = value;
            OnPropertyChanged(nameof(DebugWindowedMode));
        }
    }

    private void InstallDebugSettings()
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        panel.Children.Add(new TextBlock
        {
            Text = "Debug 构建",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
        });
        panel.Children.Add(CreateDebugToggle(
            "组件渲染区域标记",
            "显示名称与实际尺寸，全屏中可按 F9 切换",
            nameof(DebugShowComponentOutlines)));
        panel.Children.Add(CreateDebugToggle(
            "窗口化显示",
            "可移动、可缩放窗口，全屏中可按 F8 切换",
            nameof(DebugWindowedMode)));
        RunSettingsPanel.Children.Insert(0, panel);
    }

    private Control CreateDebugToggle(string title, string description, string propertyName)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(0, 4, 0, 4),
        };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 14 });
        text.Children.Add(new TextBlock { Text = description, FontSize = 12, Opacity = 0.65 });
        grid.Children.Add(text);

        var toggle = new ToggleSwitch { VerticalAlignment = VerticalAlignment.Center };
        toggle.Bind(ToggleSwitch.IsCheckedProperty,
            new Binding(propertyName) { Source = this, Mode = BindingMode.TwoWay });
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(toggle);
        return grid;
    }
}
#endif
