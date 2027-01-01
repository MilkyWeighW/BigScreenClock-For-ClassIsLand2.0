using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Settings;

public partial class TextPanel : UserControl
{
    private readonly TextPanelViewModel _viewModel = new();

    public TextPanel()
    {
        InitializeComponent();
        PanelRoot.DataContext = _viewModel;
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var page = this.FindAncestorOfType<SettingsPage>();
        _viewModel.Attach(page?.ViewModel.Settings, page?.ViewModel.SettingsService);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _viewModel.Detach();
    }

    private void AddText_Click(object? sender, RoutedEventArgs e) => _viewModel.AddText();

    private void DeleteText_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: TextRow row }) return;
        _viewModel.DeleteText(row.Instance);
    }
}

public sealed class TextPanelViewModel : INotifyPropertyChanged
{
    private PluginSettings? _settings;
    private SettingsService? _settingsService;
    private string _hint = "";

    public ObservableCollection<TextRow> Items { get; } = new();

    public bool IsEmpty => Items.Count == 0;

    public string Hint
    {
        get => _hint;
        private set
        {
            if (_hint == value) return;
            _hint = value;
            OnPropertyChanged();
        }
    }

    public void Attach(PluginSettings? settings, SettingsService? settingsService = null)
    {
        if (ReferenceEquals(_settings, settings))
        {
            _settingsService = settingsService;
            Refresh();
            return;
        }

        Detach();
        _settings = settings;
        _settingsService = settingsService;
        if (_settings is null) return;

        _settings.PropertyChanged -= OnSettingsPropertyChanged;
        _settings.PropertyChanged += OnSettingsPropertyChanged;
        Refresh();
    }

    public void Detach()
    {
        if (_settings is not null) _settings.PropertyChanged -= OnSettingsPropertyChanged;
        _settings = null;
        _settingsService = null;
        foreach (var item in Items) item.Detach();
        Items.Clear();
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginSettings.TextInstances)
            or nameof(PluginSettings.ComponentLayouts)
            or null or "")
            Refresh();
    }

    private static void Persist() => Plugin.SaveSettings();

    public void AddText()
    {
        if (_settings is null) return;
        try
        {
            _settings.AddTextInstance();
            Hint = "已添加";
            Persist();
            Refresh();
        }
        catch (Exception ex)
        {
            Hint = "添加失败：" + ex.Message;
        }
    }

    public void DeleteText(TextInstance instance)
    {
        if (_settings is null) return;
        _settings.RemoveTextInstance(instance);
        Hint = "已删除";
        Persist();
        Refresh();
    }

    private void Refresh()
    {
        if (_settings is null) return;

        var instances = _settings.TextInstances;
        var matched = new List<TextRow>();
        for (var i = 0; i < instances.Count; i++)
        {
            var instance = instances[i];
            var layout = _settings.GetOrAddComponentLayout(instance.ComponentId);
            var row = Items.FirstOrDefault(r => ReferenceEquals(r.Instance, instance));
            if (row is null) row = new TextRow(instance, layout);
            else row.UpdateLayout(layout);
            row.Title = "自定义文本 " + (i + 1);
            matched.Add(row);
        }

        for (var i = 0; i < matched.Count; i++)
        {
            var index = Items.IndexOf(matched[i]);
            if (index < 0) Items.Insert(i, matched[i]);
            else if (index != i) Items.Move(index, i);
        }
        while (Items.Count > matched.Count)
        {
            Items[^1].Detach();
            Items.RemoveAt(Items.Count - 1);
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class TextRow : INotifyPropertyChanged
{
    private ComponentLayout _layout;
    private string _title = "自定义文本";

    public TextRow(TextInstance instance, ComponentLayout layout)
    {
        Instance = instance;
        _layout = layout;
        _layout.PropertyChanged += OnLayoutPropertyChanged;
        Instance.PropertyChanged += OnInstancePropertyChanged;
    }

    public TextInstance Instance { get; }

    public string Title
    {
        get => _title;
        set
        {
            if (string.Equals(_title, value, StringComparison.Ordinal)) return;
            _title = value;
            OnPropertyChanged();
        }
    }

    public string Name
    {
        get => Instance.Name;
        set
        {
            var next = value ?? "";
            if (string.Equals(Instance.Name, next, StringComparison.Ordinal)) return;
            Instance.Name = next;
            OnPropertyChanged();
        }
    }

    public string TextContent
    {
        get => _layout.TextContent;
        set
        {
            var next = value ?? "";
            if (string.Equals(_layout.TextContent, next, StringComparison.Ordinal)) return;
            _layout.TextContent = next;
            OnPropertyChanged();
        }
    }

    public void UpdateLayout(ComponentLayout layout)
    {
        if (ReferenceEquals(_layout, layout)) return;
        _layout.PropertyChanged -= OnLayoutPropertyChanged;
        _layout = layout;
        _layout.PropertyChanged += OnLayoutPropertyChanged;
        OnPropertyChanged(nameof(TextContent));
    }

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ComponentLayout.TextContent) or null or "")
            OnPropertyChanged(nameof(TextContent));
    }

    private void OnInstancePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TextInstance.Name) or null or "")
            OnPropertyChanged(nameof(Name));
    }

    public void Detach()
    {
        _layout.PropertyChanged -= OnLayoutPropertyChanged;
        Instance.PropertyChanged -= OnInstancePropertyChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
