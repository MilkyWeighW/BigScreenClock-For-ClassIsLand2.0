using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Settings;

public partial class ComponentStylePanel : UserControl
{
    private readonly ComponentStyleViewModel _viewModel = new();
    private SettingsPage? _page;

    public ComponentStylePanel()
    {
        InitializeComponent();

        PanelRoot.DataContext = _viewModel;
    }

    public void SelectComponent(string? componentId) => _viewModel.SelectComponent(componentId);

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _page = this.FindAncestorOfType<SettingsPage>();
        if (_page is not null)
        {
            _page.PropertyChanged -= OnPagePropertyChanged;
            _page.PropertyChanged += OnPagePropertyChanged;
        }

        _viewModel.SelectComponent(_page?.SelectedComponent?.Descriptor.Id);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_page is not null) _page.PropertyChanged -= OnPagePropertyChanged;
        _page = null;

        _viewModel.SelectComponent(null);
    }

    private void OnPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SettingsPage.SelectedComponent) or null or "")) return;
        _viewModel.SelectComponent(_page?.SelectedComponent?.Descriptor.Id);
    }

    private void Reset_Click(object? sender, RoutedEventArgs e) => _viewModel.Reset();
}

public sealed class ComponentStyleViewModel : INotifyPropertyChanged
{

    private const string DefaultFontLabel = "默认";

    private static readonly string[] CommonFonts =
        {
        DefaultFontLabel,
        "Microsoft YaHei", "Microsoft YaHei UI", "SimHei", "SimSun", "KaiTi", "FangSong",
        "DengXian", "Segoe UI", "Arial", "Times New Roman", "Consolas",
    };

    private static readonly int[] FontWeights = { 0, 300, 400, 500, 600, 700, 800, 900 };

    private ComponentLayout? _layout;
    private string? _componentId;
    private bool _refreshing;

    public ComponentStyleViewModel()
    {
        FontFamilyOptions = CommonFonts;
    }

    public IReadOnlyList<string> FontFamilyOptions { get; }

    public void SelectComponent(string? componentId)
    {
        var layout = string.IsNullOrWhiteSpace(componentId) || Plugin.Settings is not { } settings
            ? null
            : settings.GetComponentLayout(componentId);

        _componentId = componentId;

        if (ReferenceEquals(_layout, layout))
        {
            RaiseAll();
            return;
        }

        if (_layout is not null) _layout.PropertyChanged -= OnLayoutPropertyChanged;
        _layout = layout;
        if (_layout is not null) _layout.PropertyChanged += OnLayoutPropertyChanged;

        RaiseAll();
    }

    public bool IsSticker => !string.IsNullOrWhiteSpace(_componentId)
                                 && ComponentIds.TryGetImageInstanceId(_componentId, out _);

    public void Reset()
    {
        _layout?.Reset();
        RaiseAll();
    }

    public double StretchX
    {
        get => _layout?.StretchX ?? 1.0;
        set
        {
            if (_layout is null) return;
            var snapped = Math.Round(Math.Clamp(value, ComponentLayout.MinStretch, ComponentLayout.MaxStretch), 2);
            if (Math.Abs(_layout.StretchX - snapped) < 1e-6) return;
            _layout.StretchX = snapped;
            OnPropertyChanged(nameof(StretchXText));
        }
    }

    public string StretchXText => FormatRatio(StretchX);

    public double StretchY
    {
        get => _layout?.StretchY ?? 1.0;
        set
        {
            if (_layout is null) return;
            var snapped = Math.Round(Math.Clamp(value, ComponentLayout.MinStretch, ComponentLayout.MaxStretch), 2);
            if (Math.Abs(_layout.StretchY - snapped) < 1e-6) return;
            _layout.StretchY = snapped;
            OnPropertyChanged(nameof(StretchYText));
        }
    }

    public string StretchYText => FormatRatio(StretchY);

    public string FontFamilyOption
    {
        get => string.IsNullOrWhiteSpace(_layout?.FontFamily) ? DefaultFontLabel : _layout!.FontFamily;
        set
        {
            if (_layout is null) return;
            var family = string.Equals(value, DefaultFontLabel, StringComparison.Ordinal) ? "" : (value ?? "");
            if (string.Equals(_layout.FontFamily, family, StringComparison.Ordinal)) return;
            _layout.FontFamily = family;
            OnPropertyChanged(nameof(FontFamilyOption));
        }
    }

    public double ComponentFontSize
    {
        get => _layout?.FontSize ?? 0;
        set
        {
            if (_layout is null) return;
            var snapped = Math.Round(Math.Clamp(value, 0, 400));
            if (Math.Abs(_layout.FontSize - snapped) < 1e-6) return;
            _layout.FontSize = snapped;
            OnPropertyChanged(nameof(ComponentFontSizeText));
        }
    }

    public string ComponentFontSizeText => ComponentFontSize <= 0
        ? "默认"
        : ComponentFontSize.ToString("0", System.Globalization.CultureInfo.InvariantCulture);

    public int FontWeightIndex
    {
        get
        {
            var weight = _layout?.FontWeight ?? 0;
            var index = Array.IndexOf(FontWeights, weight);
            return index < 0 ? 0 : index;
        }
        set
        {
            if (_layout is null) return;
            if (value < 0 || value >= FontWeights.Length) return;
            var weight = FontWeights[value];
            if (_layout.FontWeight == weight) return;
            _layout.FontWeight = weight;
            OnPropertyChanged(nameof(FontWeightIndex));
        }
    }

    public IReadOnlyList<string> TextMaterialOptions { get; } = new[]
        {
        "关闭",
        "染色",
        "正片叠底",
        "强染色",
    };

    public int TextMaterialIndex
    {
        get => _layout?.TextMaterial ?? 0;
        set
        {
            if (_layout is null) return;
            var clamped = Math.Clamp(value, ComponentLayout.MinTextMaterial, ComponentLayout.MaxTextMaterial);
            if (_layout.TextMaterial == clamped) return;
            _layout.TextMaterial = clamped;
            OnPropertyChanged(nameof(TextMaterialIndex));
        }
    }

    public string MaterialTint
    {
        get => _layout?.MaterialTint ?? "";
        set
        {
            if (_layout is null) return;
            var next = value ?? "";
            if (string.Equals(_layout.MaterialTint, next, StringComparison.Ordinal)) return;
            _layout.MaterialTint = next;
            OnPropertyChanged(nameof(MaterialTint));
        }
    }

    private static string FormatRatio(double value)
        => value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_refreshing) return;
        RaiseAll();
    }

    private void RaiseAll()
    {
        _refreshing = true;
        try
        {
            OnPropertyChanged(nameof(StretchX));
            OnPropertyChanged(nameof(StretchXText));
            OnPropertyChanged(nameof(StretchY));
            OnPropertyChanged(nameof(StretchYText));
            OnPropertyChanged(nameof(FontFamilyOption));
            OnPropertyChanged(nameof(ComponentFontSize));
            OnPropertyChanged(nameof(ComponentFontSizeText));
            OnPropertyChanged(nameof(FontWeightIndex));
            OnPropertyChanged(nameof(TextMaterialIndex));
            OnPropertyChanged(nameof(IsSticker));
        }
        finally
        {
            _refreshing = false;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
