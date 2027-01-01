using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using ClassIsland.Core.Controls;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using FluentAvalonia.UI.Controls;

namespace LargeScreenClockRevived.Settings;

public sealed partial class SettingsPageViewModel
{
    public ObservableCollection<ComponentSettingItem> ComponentItems { get; } = new();
    public ObservableCollection<ComponentSettingItem> EnabledItems { get; } = new();
    public ObservableCollection<ComponentSettingItem> DisabledItems { get; } = new();

    private ComponentSettingItem? _selectedComponent;

    public ComponentSettingItem? SelectedComponent
    {
        get => _selectedComponent;
        set
        {
            if (ReferenceEquals(_selectedComponent, value)) return;
            _selectedComponent = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedComponent));
            OnPropertyChanged(nameof(SelectedOrderText));
            RaiseSelectionFlags();
        }
    }

    public bool IsClockSelected => PluginSettings.ClockComponentIds.Any(IsComponentSelected);
    public bool IsDateSelected => IsComponentSelected("date");
    public bool IsWeatherSelected => IsComponentSelected("weather");
    public bool IsRainSelected => IsComponentSelected("rainMerge");
    public bool IsTextSelected => IsComponentSelected("textMerge");
    public bool IsAlertDetailSelected => IsComponentSelected("alertDetail");
    public bool IsVolumeSelected => IsComponentSelected("volume");
    public bool IsCounterSelected => IsComponentSelected("counter");
    public bool IsEarthquakeSelected => IsComponentSelected("earthquake");
    public bool IsImageSelected => IsComponentSelected("image");

    private bool IsComponentSelected(string componentId) =>
        string.Equals(SelectedComponent?.Descriptor.Id, componentId, StringComparison.Ordinal);

    private void RaiseSelectionFlags()
    {
        OnPropertyChanged(nameof(IsClockSelected));
        OnPropertyChanged(nameof(IsDateSelected));
        OnPropertyChanged(nameof(IsWeatherSelected));
        OnPropertyChanged(nameof(IsRainSelected));
        OnPropertyChanged(nameof(IsTextSelected));
        OnPropertyChanged(nameof(IsAlertDetailSelected));
        OnPropertyChanged(nameof(IsVolumeSelected));
        OnPropertyChanged(nameof(IsCounterSelected));
        OnPropertyChanged(nameof(IsEarthquakeSelected));
        OnPropertyChanged(nameof(IsImageSelected));
    }

    public bool HasSelectedComponent => SelectedComponent is not null;

    public bool HasEnabledItems => EnabledItems.Count > 0;

    public bool HasDisabledItems => DisabledItems.Count > 0;

    public string SelectedOrderText
    {
        get
        {
            if (SelectedComponent is null) return "";
            var index = EnabledItems.IndexOf(SelectedComponent);
            return index < 0 ? "" : $"第 {index + 1} 个 / 共 {EnabledItems.Count} 个";
        }
    }

    private bool _suppressListRebuild;
    private bool _suppressLayoutCommit;
    private bool _rebuildingItems;

    private void InitializeComponentItems()
    {
        ReloadComponentItemsFromSettings();
    }

    private void ReloadComponentItemsFromSettings()
    {
        if (_rebuildingItems) return;
        _rebuildingItems = true;
        try
        {
            foreach (var item in ComponentItems) item.DetachLayout();
            ComponentItems.Clear();

            for (var i = 0; i < ComponentCatalog.All.Count; i++)
            {
                var descriptor = ComponentCatalog.All[i];
                AddDraftItem(descriptor, i);
            }

            for (var i = 0; i < _settings.ImageInstances.Count; i++)
            {
                var instance = _settings.ImageInstances[i];
                var descriptor = new ComponentDescriptor(
                    instance.ComponentId,
                    ResolveInstanceName(instance.Name, "贴纸", i),
                    "自定义图片",
                    "\uE9B2");
                AddDraftItem(descriptor, ComponentCatalog.All.Count + i);
            }

            for (var i = 0; i < _settings.TextInstances.Count; i++)
            {
                var instance = _settings.TextInstances[i];
                var descriptor = new ComponentDescriptor(
                    instance.ComponentId,
                    ResolveInstanceName(instance.Name, "自定义文本", i),
                    "多段文本与变量",
                    "\uE8D2");
                AddDraftItem(descriptor, ComponentCatalog.All.Count + _settings.ImageInstances.Count + i);
            }

            RebuildLists();
        }
        finally
        {
            _rebuildingItems = false;
        }
    }

    private void AddDraftItem(ComponentDescriptor descriptor, int catalogIndex)
    {
        var live = _settings.GetComponentLayout(descriptor.Id);
        var draft = SettingsLayoutNormalizer.CloneLayout(live);
        var item = new ComponentSettingItem(descriptor, draft, catalogIndex, OnDraftLayoutChanged);
        ComponentItems.Add(item);
    }

    private void OnDraftLayoutChanged(ComponentSettingItem item, string? propertyName)
    {
        if (_suppressLayoutCommit || _rebuildingItems) return;

        if (propertyName is nameof(ComponentLayout.Enabled) or nameof(ComponentLayout.Order))
        {
            Commit(item.Descriptor.Id);
            RebuildLists();
            return;
        }

        Commit(item.Descriptor.Id);
    }

    private void Commit(string componentId)
    {
        var item = ComponentItems.FirstOrDefault(x =>
            string.Equals(x.Descriptor.Id, componentId, StringComparison.Ordinal));
        if (item is null) return;

        Commit(s =>
        {
            var live = s.GetOrAddComponentLayout(item.Descriptor.Id);
            CopyGeometryAndState(item.Layout, live);
        });
    }

    private static void CopyGeometryAndState(ComponentLayout source, ComponentLayout target)
    {
        target.Scale = source.Scale;
        target.OffsetX = source.OffsetX;
        target.OffsetY = source.OffsetY;
        target.Opacity = source.Opacity;
        target.Enabled = source.Enabled;
        target.Order = source.Order;
    }

    private void CommitAllDraftLayouts()
    {
        var snapshots = ComponentItems.ToList();
        Commit(s =>
        {
            foreach (var item in snapshots)
            {
                var live = s.GetOrAddComponentLayout(item.Descriptor.Id);
                CopyGeometryAndState(item.Layout, live);
            }
        });
    }

    private void RefreshStickerComponentItems()
    {
        if (_suppressListRebuild || _rebuildingItems) return;

        var expected = _settings.ImageInstances.Select(instance => instance.ComponentId)
            .Concat(_settings.TextInstances.Select(instance => instance.ComponentId))
            .ToList();
        var current = ComponentItems
            .Where(item => IsStickerItem(item) || IsTextItem(item))
            .Select(item => item.Descriptor.Id)
            .ToList();
        if (!expected.SequenceEqual(current))
        {
            ReloadComponentItemsFromSettings();
            return;
        }

        foreach (var item in ComponentItems)
        {
            if (ComponentIds.TryGetImageInstanceId(item.Descriptor.Id, out var imageId))
            {
                for (var i = 0; i < _settings.ImageInstances.Count; i++)
                {
                    var instance = _settings.ImageInstances[i];
                    if (!string.Equals(instance.Id, imageId, StringComparison.Ordinal)) continue;
                    item.UpdateName(ResolveInstanceName(instance.Name, "贴纸", i));
                    break;
                }
            }
            else if (ComponentIds.TryGetTextInstanceId(item.Descriptor.Id, out var textId))
            {
                for (var i = 0; i < _settings.TextInstances.Count; i++)
                {
                    var instance = _settings.TextInstances[i];
                    if (!string.Equals(instance.Id, textId, StringComparison.Ordinal)) continue;
                    item.UpdateName(ResolveInstanceName(instance.Name, "自定义文本", i));
                    break;
                }
            }
        }
    }

    private static string ResolveInstanceName(string? customName, string fallbackPrefix, int zeroBasedIndex)
        => string.IsNullOrWhiteSpace(customName)
            ? $"{fallbackPrefix} {zeroBasedIndex + 1}"
            : customName.Trim();

    private static bool IsStickerItem(ComponentSettingItem item)
        => ComponentIds.TryGetImageInstanceId(item.Descriptor.Id, out _);

    private static bool IsTextItem(ComponentSettingItem item)
        => ComponentIds.TryGetTextInstanceId(item.Descriptor.Id, out _);

    private void RebuildLists()
    {
        var previous = SelectedComponent;
        var ordered = ComponentItems
            .OrderBy(EffectiveOrder)
            .ThenBy(item => item.CatalogIndex)
            .ToList();
        var enabled = ordered.Where(item => item.Layout.Enabled).ToList();

        EnabledItems.Clear();
        foreach (var item in enabled) EnabledItems.Add(item);

        DisabledItems.Clear();
        foreach (var item in ordered.Where(item => !item.Layout.Enabled)) DisabledItems.Add(item);

        OnPropertyChanged(nameof(HasEnabledItems));
        OnPropertyChanged(nameof(HasDisabledItems));

        SelectedComponent = previous is not null && enabled.Contains(previous)
            ? previous
            : PickNear(ordered, enabled, previous);
        OnPropertyChanged(nameof(SelectedOrderText));
    }

    private static ComponentSettingItem? PickNear(
        IReadOnlyList<ComponentSettingItem> ordered,
        IReadOnlyList<ComponentSettingItem> enabled,
        ComponentSettingItem? previous)
    {
        if (enabled.Count == 0) return null;
        if (previous is null) return enabled[0];

        var index = -1;
        for (var i = 0; i < ordered.Count; i++)
            if (ReferenceEquals(ordered[i], previous)) { index = i; break; }
        if (index < 0) return enabled[0];

        for (var i = index; i < ordered.Count; i++)
            if (enabled.Contains(ordered[i])) return ordered[i];
        for (var i = index - 1; i >= 0; i--)
            if (enabled.Contains(ordered[i])) return ordered[i];
        return enabled[0];
    }

    private static int EffectiveOrder(ComponentSettingItem item) => item.Layout.Order ?? item.CatalogIndex;

    private void NormalizeOrders()
    {
        var ordered = ComponentItems
            .OrderBy(EffectiveOrder)
            .ThenBy(item => item.CatalogIndex)
            .ToList();

        _suppressListRebuild = true;
        try
        {
            for (var i = 0; i < ordered.Count; i++)
                ordered[i].Layout.Order = i;
        }
        finally
        {
            _suppressListRebuild = false;
        }
    }

    public void AddComponent(ComponentSettingItem? item)
    {
        if (item is null) return;

        var maxOrder = ComponentItems
            .Where(other => !ReferenceEquals(other, item))
            .Select(EffectiveOrder)
            .DefaultIfEmpty(-1)
            .Max();

        var previousSuppress = _suppressLayoutCommit;
        _suppressListRebuild = true;
        _suppressLayoutCommit = true;
        try
        {
            item.Layout.Order = maxOrder + 1;
            item.Layout.Enabled = true;
        }
        finally
        {
            _suppressListRebuild = false;
            _suppressLayoutCommit = previousSuppress;
        }

        CommitAllDraftLayouts();
        RebuildLists();
        SelectedComponent = item;
    }

    public void ResetComponent(ComponentSettingItem? item)
    {
        item ??= SelectedComponent;
        if (item is null) return;

        var previousSuppress = _suppressLayoutCommit;
        _suppressLayoutCommit = true;
        try
        {
            item.Layout.Reset();
            if (ComponentIds.TryGetTextInstanceId(item.Descriptor.Id, out _))
                item.Layout.TextAlignment = 1;
        }
        finally
        {
            _suppressLayoutCommit = previousSuppress;
        }

        var itemId = item.Descriptor.Id;
        Commit(s =>
        {
            var live = s.GetOrAddComponentLayout(itemId);
            SettingsLayoutNormalizer.CopyLayoutValues(item.Layout, live);
        });
    }

    public void MoveSelectedComponent(int delta)
    {
        if (SelectedComponent is null) return;

        NormalizeOrders();
        var list = EnabledItems.ToList();
        var index = list.FindIndex(item => ReferenceEquals(item, SelectedComponent));
        var target = index + delta;
        if (index < 0 || target < 0 || target >= list.Count) return;

        SwapComponentOrder(list, index, target);
    }

    private void SwapComponentOrder(IReadOnlyList<ComponentSettingItem> enabled, int from, int to)
    {
        if (from == to) return;
        if (from < 0 || to < 0 || from >= enabled.Count || to >= enabled.Count) return;

        var moved = enabled[from];
        var reordered = enabled.ToList();
        reordered.RemoveAt(from);
        reordered.Insert(to, moved);

        var previousSuppress = _suppressLayoutCommit;
        _suppressListRebuild = true;
        _suppressLayoutCommit = true;
        try
        {
            var order = 0;
            foreach (var item in reordered) item.Layout.Order = order++;

            foreach (var item in ComponentItems
                         .Where(item => !item.Layout.Enabled)
                         .OrderBy(item => item.Layout.Order ?? EffectiveOrder(item))
                         .ThenBy(item => item.CatalogIndex))
                item.Layout.Order = order++;
        }
        finally
        {
            _suppressListRebuild = false;
            _suppressLayoutCommit = previousSuppress;
        }

        CommitAllDraftLayouts();
        RebuildLists();
        SelectedComponent = moved;
    }
}

public sealed class ComponentSettingItem : INotifyPropertyChanged
{
    private readonly Action<ComponentSettingItem, string?>? _onLayoutChanged;

    private ComponentDescriptor _descriptor;

    public ComponentSettingItem(
        ComponentDescriptor descriptor,
        ComponentLayout layout,
        int catalogIndex,
        Action<ComponentSettingItem, string?>? onLayoutChanged = null)
    {
        _descriptor = descriptor;
        Layout = layout;
        CatalogIndex = catalogIndex;
        _onLayoutChanged = onLayoutChanged;
        IconSource = new FluentIconSource(descriptor.Glyph);
        AttachLayout();
    }

    public ComponentDescriptor Descriptor => _descriptor;
    public ComponentLayout Layout { get; }
    public int CatalogIndex { get; }
    public IconSource IconSource { get; }
    public string Name => _descriptor.Name;
    public string Description => _descriptor.Description;
    public string Glyph => _descriptor.Glyph;

    public void UpdateName(string name)
    {
        if (string.Equals(_descriptor.Name, name, StringComparison.Ordinal)) return;
        _descriptor = _descriptor with { Name = name };
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Descriptor));
    }

    public double ScalePercent
    {
        get => Layout.Scale * 100;
        set => Layout.Scale = SnapPercent(Math.Clamp(value, ComponentLayout.MinScale * 100, ComponentLayout.MaxScale * 100)) / 100;
    }

    public double OffsetXPercent
    {
        get => Layout.OffsetX;
        set => Layout.OffsetX = SnapPercent(Math.Clamp(value, ComponentLayout.MinOffsetPercent, ComponentLayout.MaxOffsetPercent));
    }

    public double OffsetYPercent
    {
        get => Layout.OffsetY;
        set => Layout.OffsetY = SnapPercent(Math.Clamp(value, ComponentLayout.MinOffsetPercent, ComponentLayout.MaxOffsetPercent));
    }

    public double OpacityPercent
    {
        get => Layout.Opacity * 100;
        set => Layout.Opacity = SnapPercent(Math.Clamp(value, ComponentLayout.MinOpacity * 100, ComponentLayout.MaxOpacity * 100)) / 100;
    }

    public string ScalePercentText
    {
        get => FormatPercent(ScalePercent);
        set => ApplyPercentText(value, nameof(ScalePercentText), v => ScalePercent = v);
    }

    public string OffsetXPercentText
    {
        get => FormatPercent(OffsetXPercent);
        set => ApplyPercentText(value, nameof(OffsetXPercentText), v => OffsetXPercent = v);
    }

    public string OffsetYPercentText
    {
        get => FormatPercent(OffsetYPercent);
        set => ApplyPercentText(value, nameof(OffsetYPercentText), v => OffsetYPercent = v);
    }

    public string OpacityPercentText
    {
        get => FormatPercent(OpacityPercent);
        set => ApplyPercentText(value, nameof(OpacityPercentText), v => OpacityPercent = v);
    }

    public void AttachLayout()
    {
        Layout.PropertyChanged -= OnLayoutPropertyChanged;
        Layout.PropertyChanged += OnLayoutPropertyChanged;
    }

    public void DetachLayout() => Layout.PropertyChanged -= OnLayoutPropertyChanged;

    private void ApplyPercentText(string? text, string propertyName, Action<double> apply)
    {
        if (!TryParsePercent(text, out var value))
        {
            OnPropertyChanged(propertyName);
            return;
        }

        apply(value);
        OnPropertyChanged(propertyName);
    }

    private static bool TryParsePercent(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var trimmed = text.Trim();
        if (trimmed.EndsWith('%') || trimmed.EndsWith('％'))
            trimmed = trimmed[..^1].Trim();

        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static double SnapPercent(double value) => Math.Round(value, MidpointRounding.AwayFromZero);

    private static string FormatPercent(double value)
    {
        var rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded) < 0.5) rounded = 0;
        return rounded.ToString("0", CultureInfo.InvariantCulture) + "%";
    }

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ComponentLayout.Scale):
                OnPropertyChanged(nameof(ScalePercent));
                OnPropertyChanged(nameof(ScalePercentText));
                break;
            case nameof(ComponentLayout.OffsetX):
                OnPropertyChanged(nameof(OffsetXPercent));
                OnPropertyChanged(nameof(OffsetXPercentText));
                break;
            case nameof(ComponentLayout.OffsetY):
                OnPropertyChanged(nameof(OffsetYPercent));
                OnPropertyChanged(nameof(OffsetYPercentText));
                break;
            case nameof(ComponentLayout.Opacity):
                OnPropertyChanged(nameof(OpacityPercent));
                OnPropertyChanged(nameof(OpacityPercentText));
                break;
            case null:
            case "":
                OnPropertyChanged(nameof(ScalePercent));
                OnPropertyChanged(nameof(ScalePercentText));
                OnPropertyChanged(nameof(OffsetXPercent));
                OnPropertyChanged(nameof(OffsetXPercentText));
                OnPropertyChanged(nameof(OffsetYPercent));
                OnPropertyChanged(nameof(OffsetYPercentText));
                OnPropertyChanged(nameof(OpacityPercent));
                OnPropertyChanged(nameof(OpacityPercentText));
                break;
        }

        _onLayoutChanged?.Invoke(this, e.PropertyName);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
