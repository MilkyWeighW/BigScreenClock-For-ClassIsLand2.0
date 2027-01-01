using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;

namespace LargeScreenClockRevived.Settings;

public partial class StickerPanel : UserControl
{
    private readonly StickerPanelViewModel _viewModel = new();

    public StickerPanel()
    {
        InitializeComponent();

        PanelRoot.DataContext = _viewModel;
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var page = this.FindAncestorOfType<SettingsPage>();
        _viewModel.Attach(page?.ViewModel.Settings ?? Plugin.Settings, page?.ViewModel.SettingsService);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _viewModel.Detach();
    }

    private async void AddSticker_Click(object? sender, RoutedEventArgs e)
    {
        var instance = _viewModel.AddSticker();
        if (instance is not null) await PickImageForAsync(instance);
    }

    private async void PickImage_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: StickerRow row }) return;
        await PickImageForAsync(row.Instance);
    }

    private async Task PickImageForAsync(ImageInstance instance)
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择贴纸图片",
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

            _viewModel.SetImage(instance, source);
        }
        catch (Exception ex)
        {
            _viewModel.SetHint("导入失败：" + ex.Message);
        }
    }

    private void ClearImage_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: StickerRow row }) return;
        _viewModel.ClearImage(row.Instance);
    }

    private void DeleteSticker_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: StickerRow row }) return;
        _viewModel.DeleteSticker(row.Instance);
    }

    private void Prune_Click(object? sender, RoutedEventArgs e) => _viewModel.Prune();
}

public sealed class StickerPanelViewModel : INotifyPropertyChanged
{
    private PluginSettings? _settings;
    private SettingsService? _settingsService;
    private string _hint = "";

    private readonly HashSet<ImageInstance> _hookedInstances = new();

    public ObservableCollection<StickerRow> Items { get; } = new();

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

        foreach (var instance in _hookedInstances) instance.PropertyChanged -= OnInstancePropertyChanged;
        _hookedInstances.Clear();

        _settings = null;
        Items.Clear();
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void HookInstances()
    {
        if (_settings is null) return;

        var current = new HashSet<ImageInstance>(_settings.ImageInstances);
        foreach (var instance in _hookedInstances.Where(i => !current.Contains(i)).ToList())
        {
            instance.PropertyChanged -= OnInstancePropertyChanged;
            _hookedInstances.Remove(instance);
        }
        foreach (var instance in current.Where(i => !_hookedInstances.Contains(i)))
        {
            instance.PropertyChanged += OnInstancePropertyChanged;
            _hookedInstances.Add(instance);
        }
    }

    private void OnInstancePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ImageInstance.File)
            or nameof(ImageInstance.Name)
            or nameof(ImageInstance.Stretch)
            or null
            or "")
        {
            Refresh();
        }
    }

    private static void Persist()
    {
        Plugin.SaveSettings();
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginSettings.ImageInstances))
            Refresh();
    }

    public ImageInstance? AddSticker()
    {
        if (_settings is null) return null;

        try
        {
            var instance = _settings.AddImageInstance();
            var index = _settings.ImageInstances.IndexOf(instance);
            if (index > 0)
            {
                var layout = _settings.GetComponentLayout(instance.ComponentId);
                layout.OffsetY = Math.Min(ComponentLayout.MaxOffsetPercent, index * 12);
            }

            Hint = "已添加";
            Refresh();
            return instance;
        }
        catch (Exception ex)
        {
            Hint = "添加失败：" + ex.Message;
            return null;
        }
    }

    public void SetImage(ImageInstance instance, string sourcePath)
    {
        if (_settings is null) return;

        _ = SetImageAsync(instance, sourcePath);
    }

    private async Task SetImageAsync(ImageInstance instance, string sourcePath)
    {
        try
        {
            var name = await Task.Run(() => ComponentImageStore.ImportForInstance(sourcePath));

            var previous = instance.File;
            instance.File = name;
            Hint = Path.GetFileName(sourcePath);
            Persist();
            Refresh();

            if (_settings is { } settings)
                _ = Task.Run(() => ComponentImageStore.CleanupReplacedFile(previous, instance, settings));
        }
        catch (Exception ex)
        {
            Hint = "导入失败：" + ex.Message;
        }
    }

    public void ClearImage(ImageInstance instance)
    {
        if (_settings is null) return;

        ComponentImageStore.ClearForInstance(instance, _settings);
        Hint = "已清除";
        Persist();
        Refresh();
    }

    public void DeleteSticker(ImageInstance instance)
    {
        if (_settings is null) return;

        _settings.RemoveImageInstance(instance);
        ComponentImageStore.PruneUnusedInstanceFiles(_settings);
        Hint = "已删除";
        Persist();
        Refresh();
    }

    public void Prune()
    {
        if (_settings is null) return;

        ComponentImageStore.PruneUnusedInstanceFiles(_settings);
        Hint = "已清理";
    }

    public void SetHint(string hint) => Hint = hint;

    private void Refresh()
    {
        if (_settings is null) return;

        var instances = _settings.ImageInstances;
        var matched = new List<StickerRow>();
        for (var instanceIndex = 0; instanceIndex < instances.Count; instanceIndex++)
        {
            var instance = instances[instanceIndex];
            var row = Items.FirstOrDefault(r => ReferenceEquals(r.Instance, instance));
            if (row is null) row = new StickerRow(instance);
            else row.Refresh();
            row.Title = "贴纸 " + (instanceIndex + 1);
            matched.Add(row);
        }

        for (var i = 0; i < matched.Count; i++)
        {
            var index = Items.IndexOf(matched[i]);
            if (index < 0) Items.Insert(i, matched[i]);
            else if (index != i) Items.Move(index, i);
        }
        while (Items.Count > matched.Count) Items.RemoveAt(Items.Count - 1);

        HookInstances();
        OnPropertyChanged(nameof(IsEmpty));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class StickerRow : INotifyPropertyChanged
{
    public StickerRow(ImageInstance instance)
    {
        Instance = instance;
    }

    public ImageInstance Instance { get; }

    private string _title = "贴纸";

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

    public string FileName => string.IsNullOrWhiteSpace(Instance.File)
        ? "未选择图片（大屏上不显示）"
        : Instance.File;

    public int StretchIndex
    {
        get => Instance.Stretch;
        set
        {
            if (Instance.Stretch == value) return;
            Instance.Stretch = value;
            OnPropertyChanged();
        }
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(FileName));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
