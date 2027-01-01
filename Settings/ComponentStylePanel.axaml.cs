using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.ViewModels;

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
            _page.ViewModel.PropertyChanged -= OnPagePropertyChanged;
            _page.ViewModel.PropertyChanged += OnPagePropertyChanged;
        }

        _viewModel.SelectComponent(
            _page?.ViewModel.SelectedComponent?.Descriptor.Id,
            _page?.ViewModel.Settings,
            _page?.ViewModel.SettingsService);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_page is not null) _page.ViewModel.PropertyChanged -= OnPagePropertyChanged;
        _page = null;

        _viewModel.SelectComponent(null);
    }

    private void OnPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SettingsPageViewModel.SelectedComponent) or null or "")) return;
        _viewModel.SelectComponent(
            _page?.ViewModel.SelectedComponent?.Descriptor.Id,
            _page?.ViewModel.Settings,
            _page?.ViewModel.SettingsService);
    }

    private void Reset_Click(object? sender, RoutedEventArgs e) => _viewModel.Reset();
}

public sealed class ComponentStyleViewModel : INotifyPropertyChanged
{

    private const string DefaultFontLabel = "默认";

    private static readonly int[] FontWeights = { 0, 300, 400, 500, 600, 700, 800, 900 };

    private ComponentLayout? _layout;
    private ComponentLayout? _sourceLayout;
    private PluginSettings? _settings;
    private SettingsService? _settingsService;
    private string? _componentId;
    private bool _refreshing;
    private bool _suppressCommit;

    public IReadOnlyList<string> FontFamilyOptions { get; } = FontNameMatcher.GetOptions(DefaultFontLabel);

    public void SelectComponent(
        string? componentId,
        PluginSettings? settings = null,
        SettingsService? settingsService = null)
    {
        _settings = settings ?? _settings;
        _settingsService = settingsService ?? _settingsService;
        var live = string.IsNullOrWhiteSpace(componentId) || _settings is null
            ? null
            : _settings.GetComponentLayout(componentId);

        if (string.Equals(_componentId, componentId, StringComparison.Ordinal)
            && ReferenceEquals(_sourceLayout, live)
            && _layout is not null)
        {
            RaiseAll();
            return;
        }

        _componentId = componentId;
        _sourceLayout = live;
        if (_layout is not null) _layout.PropertyChanged -= OnLayoutPropertyChanged;
        _layout = live is null ? null : SettingsLayoutNormalizer.CloneLayout(live);
        if (_layout is not null)
        {
            if (!IsClockComponent && _layout.TextMaterial == ComponentLayout.TextMaterialGlass)
                _layout.TextMaterial = ComponentLayout.TextMaterialNone;
            _layout.PropertyChanged += OnLayoutPropertyChanged;
        }

        RaiseAll();
    }

    private void CommitDraft()
    {
        if (_layout is null || string.IsNullOrWhiteSpace(_componentId)) return;
        _settingsService?.TryUpdate(settings =>
        {
            var live = settings.GetOrAddComponentLayout(_componentId);
            SettingsLayoutNormalizer.CopyLayoutValues(_layout, live);
        }, out _);
    }

    public bool IsSticker => !string.IsNullOrWhiteSpace(_componentId)
                                 && ComponentIds.TryGetImageInstanceId(_componentId, out _);

    public bool IsCustomText => !string.IsNullOrWhiteSpace(_componentId)
                                     && ComponentIds.TryGetTextInstanceId(_componentId, out _);

    public bool IsClockComponent => ComponentIds.IsClockComponent(_componentId);

    public bool IsVolumeComponent => string.Equals(_componentId, "volume", StringComparison.Ordinal);

    public bool IsRainComponent => string.Equals(_componentId, "rainMerge", StringComparison.Ordinal);

    public bool IsWeekCourses => string.Equals(_componentId, FullScreenClockViewModel.WeekCoursesComponentId,
        StringComparison.Ordinal);

    public double CourseDays
    {
        get => _layout?.CourseDays ?? ComponentLayout.DefaultCourseDays;
        set
        {
            if (_layout is null) return;
            var next = (int)Math.Round(Math.Clamp(value, ComponentLayout.MinCourseDays, ComponentLayout.MaxCourseDays));
            if (_layout.CourseDays == next) return;
            _layout.CourseDays = next;
            OnPropertyChanged(nameof(CourseDays));
            OnPropertyChanged(nameof(CourseDaysText));
        }
    }

    public string CourseDaysText
    {
        get => $"{CourseDays} 天";
        set
        {
            if (TryParseNumber(value, ["天"], out var parsed))
                CourseDays = Math.Round(parsed, MidpointRounding.AwayFromZero);
            OnPropertyChanged(nameof(CourseDays));
            OnPropertyChanged(nameof(CourseDaysText));
        }
    }

    public void Reset()
    {
        if (_layout is null) return;
        _suppressCommit = true;
        try
        {
            _layout.Reset();
            if (IsCustomText) _layout.TextAlignment = 1;
        }
        finally
        {
            _suppressCommit = false;
        }

        CommitDraft();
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

    public string StretchXText
    {
        get => FormatRatio(StretchX);
        set
        {
            if (TryParseNumber(value, [], out var parsed))
                StretchX = parsed;
            OnPropertyChanged(nameof(StretchX));
            OnPropertyChanged(nameof(StretchXText));
        }
    }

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

    public string StretchYText
    {
        get => FormatRatio(StretchY);
        set
        {
            if (TryParseNumber(value, [], out var parsed))
                StretchY = parsed;
            OnPropertyChanged(nameof(StretchY));
            OnPropertyChanged(nameof(StretchYText));
        }
    }

    public string FontFamilyOption
    {
        get => FontNameMatcher.MatchName(_layout?.FontFamily) ?? DefaultFontLabel;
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

    public string ComponentFontSizeText
    {
        get => ComponentFontSize <= 0
            ? "默认"
            : ComponentFontSize.ToString("0", CultureInfo.InvariantCulture);
        set
        {
            var trimmed = value?.Trim() ?? "";
            if (string.Equals(trimmed, "默认", StringComparison.Ordinal))
                ComponentFontSize = 0;
            else if (TryParseNumber(trimmed, [], out var parsed))
                ComponentFontSize = parsed;
            OnPropertyChanged(nameof(ComponentFontSize));
            OnPropertyChanged(nameof(ComponentFontSizeText));
        }
    }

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

    private static readonly string[] TextMaterialOptionsClock = { "关闭", "毛玻璃" };

    public IReadOnlyList<string> TextMaterialOptions => TextMaterialOptionsClock;

    public int TextMaterialIndex
    {
        get
        {
            if (_layout is null) return 0;
            var value = _layout.TextMaterial;
            if (value == ComponentLayout.TextMaterialGlass && !IsClockComponent)
                return ComponentLayout.TextMaterialNone;
            return Math.Clamp(value, ComponentLayout.MinTextMaterial, ComponentLayout.MaxTextMaterial);
        }
        set
        {
            if (_layout is null) return;
            var max = IsClockComponent
                ? ComponentLayout.MaxTextMaterial
                : ComponentLayout.TextMaterialNone;
            var clamped = Math.Clamp(value, ComponentLayout.MinTextMaterial, max);
            if (_layout.TextMaterial == clamped) return;
            _layout.TextMaterial = clamped;
            OnPropertyChanged(nameof(TextMaterialIndex));
        }
    }

    public Color ColorOverlayValue
    {
        get
        {
            var hex = _layout?.ColorOverlay;
            return Color.TryParse(hex, out var color) ? color : Colors.White;
        }
        set
        {
            if (_layout is null) return;
            var hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
            if (string.Equals(_layout.ColorOverlay, hex, StringComparison.OrdinalIgnoreCase)) return;
            _layout.ColorOverlay = hex;
            OnPropertyChanged(nameof(ColorOverlayValue));
            OnPropertyChanged(nameof(ColorOverlayHex));
            OnPropertyChanged(nameof(ColorOverlayBrush));
        }
    }

    public string ColorOverlayHex
        => $"#{ColorOverlayValue.R:X2}{ColorOverlayValue.G:X2}{ColorOverlayValue.B:X2}";

    public IBrush ColorOverlayBrush => new SolidColorBrush(ColorOverlayValue);

    public double ColorOverlayOpacityPercent
    {
        get => _layout?.ColorOverlayOpacity ?? 0;
        set
        {
            if (_layout is null) return;
            var next = Math.Round(Math.Clamp(value,
                ComponentLayout.MinColorOverlayOpacity, ComponentLayout.MaxColorOverlayOpacity));
            if (Math.Abs(_layout.ColorOverlayOpacity - next) < 0.01) return;
            _layout.ColorOverlayOpacity = next;
            OnPropertyChanged(nameof(ColorOverlayOpacityPercent));
            OnPropertyChanged(nameof(ColorOverlayOpacityText));
        }
    }

    public string ColorOverlayOpacityText
    {
        get => $"{ColorOverlayOpacityPercent:0}%";
        set
        {
            if (TryParseNumber(value, ["%", "％"], out var parsed))
                ColorOverlayOpacityPercent = parsed;
            OnPropertyChanged(nameof(ColorOverlayOpacityPercent));
            OnPropertyChanged(nameof(ColorOverlayOpacityText));
        }
    }

    public double VolumeBarWidthPercent
    {
        get => _layout?.VolumeBarWidthPercent ?? ComponentLayout.DefaultVolumeBarWidthPercent;
        set
        {
            if (_layout is null) return;
            var next = Math.Round(Math.Clamp(value,
                ComponentLayout.MinVolumeBarWidthPercent, ComponentLayout.MaxVolumeBarWidthPercent));
            if (Math.Abs(_layout.VolumeBarWidthPercent - next) < 0.01) return;
            _layout.VolumeBarWidthPercent = next;
            OnPropertyChanged(nameof(VolumeBarWidthPercent));
            OnPropertyChanged(nameof(VolumeBarWidthPercentText));
        }
    }

    public string VolumeBarWidthPercentText
    {
        get => $"{VolumeBarWidthPercent:0}%";
        set
        {
            if (TryParseNumber(value, ["%", "％"], out var parsed))
                VolumeBarWidthPercent = parsed;
            OnPropertyChanged(nameof(VolumeBarWidthPercent));
            OnPropertyChanged(nameof(VolumeBarWidthPercentText));
        }
    }

    public Color RainColorValue
    {
        get
        {
            var hex = string.IsNullOrWhiteSpace(_layout?.RainColor)
                ? ComponentLayout.DefaultRainColor
                : _layout.RainColor;
            return Color.TryParse(hex, out var color) ? color : Color.Parse(ComponentLayout.DefaultRainColor);
        }
        set
        {
            if (_layout is null) return;
            var hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
            if (string.Equals(_layout.RainColor, hex, StringComparison.OrdinalIgnoreCase)) return;
            _layout.RainColor = hex;
            OnPropertyChanged(nameof(RainColorValue));
            OnPropertyChanged(nameof(RainColorHex));
            OnPropertyChanged(nameof(RainColorBrush));
        }
    }

    public string RainColorHex
        => $"#{RainColorValue.R:X2}{RainColorValue.G:X2}{RainColorValue.B:X2}";

    public IBrush RainColorBrush => new SolidColorBrush(RainColorValue);

    public string TextContent
    {
        get => _layout?.TextContent ?? "";
        set
        {
            if (_layout is null) return;
            var next = value ?? "";
            if (string.Equals(_layout.TextContent, next, StringComparison.Ordinal)) return;
            _layout.TextContent = next;
            OnPropertyChanged(nameof(TextContent));
        }
    }

    public string TextCarousel
    {
        get => _layout?.TextCarousel ?? "";
        set
        {
            if (_layout is null) return;
            var next = value ?? "";
            if (string.Equals(_layout.TextCarousel, next, StringComparison.Ordinal)) return;
            _layout.TextCarousel = next;
            OnPropertyChanged(nameof(TextCarousel));
        }
    }

    public double TextCarouselSeconds
    {
        get => _layout is { TextCarouselSeconds: > 0 } ? _layout.TextCarouselSeconds : 6;
        set
        {
            if (_layout is null) return;
            var next = Math.Clamp(value, 2, 120);
            if (Math.Abs(_layout.TextCarouselSeconds - next) < 1e-6) return;
            _layout.TextCarouselSeconds = next;
            OnPropertyChanged(nameof(TextCarouselSecondsText));
        }
    }

    public string TextCarouselSecondsText
    {
        get => $"{TextCarouselSeconds:0.#} 秒";
        set
        {
            if (TryParseNumber(value, ["秒"], out var parsed))
                TextCarouselSeconds = Math.Round(parsed, 1, MidpointRounding.AwayFromZero);
            OnPropertyChanged(nameof(TextCarouselSeconds));
            OnPropertyChanged(nameof(TextCarouselSecondsText));
        }
    }

    public bool AutoWrap
    {
        get => _layout?.AutoWrap ?? true;
        set
        {
            if (_layout is null || _layout.AutoWrap == value) return;
            _layout.AutoWrap = value;
            OnPropertyChanged(nameof(AutoWrap));
        }
    }

    public int TextAlignmentIndex
    {
        get => _layout?.TextAlignment ?? 0;
        set
        {
            if (_layout is null) return;
            var clamped = Math.Clamp(value, 0, 2);
            if (_layout.TextAlignment == clamped) return;
            _layout.TextAlignment = clamped;
            OnPropertyChanged(nameof(TextAlignmentIndex));
        }
    }

    public Color FontColorValue
    {
        get
        {
            var hex = string.IsNullOrWhiteSpace(_layout?.FontColor)
                ? "#ffffff"
                : _layout.FontColor;
            return Color.TryParse(hex, out var color) ? color : Colors.White;
        }
        set
        {
            if (_layout is null) return;
            var hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
            if (string.Equals(_layout.FontColor, hex, StringComparison.OrdinalIgnoreCase)) return;
            _layout.FontColor = hex;
            OnPropertyChanged(nameof(FontColorValue));
            OnPropertyChanged(nameof(FontColorHex));
            OnPropertyChanged(nameof(FontColorBrush));
        }
    }

    public string FontColorHex => $"#{FontColorValue.R:X2}{FontColorValue.G:X2}{FontColorValue.B:X2}";

    public IBrush FontColorBrush => new SolidColorBrush(FontColorValue);

    private static string FormatRatio(double value)
        => value.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>解析拖动条旁的数值输入；允许附带「天 / 秒」等单位，非法输入返回 false 由调用方还原显示。</summary>
    private static bool TryParseNumber(string? text, string[] suffixes, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var trimmed = text.Trim();
        foreach (var suffix in suffixes)
        {
            if (!trimmed.EndsWith(suffix, StringComparison.Ordinal)) continue;
            trimmed = trimmed[..^suffix.Length].Trim();
            break;
        }

        if (trimmed.Length == 0) return false;
        if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return false;
        if (!double.IsFinite(parsed)) return false;
        value = parsed;
        return true;
    }

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_refreshing) return;
        RaiseAll();
        if (!_suppressCommit) CommitDraft();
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
            OnPropertyChanged(nameof(TextMaterialOptions));
            OnPropertyChanged(nameof(TextMaterialIndex));
            OnPropertyChanged(nameof(ColorOverlayValue));
            OnPropertyChanged(nameof(ColorOverlayHex));
            OnPropertyChanged(nameof(ColorOverlayBrush));
            OnPropertyChanged(nameof(ColorOverlayOpacityPercent));
            OnPropertyChanged(nameof(ColorOverlayOpacityText));
            OnPropertyChanged(nameof(VolumeBarWidthPercent));
            OnPropertyChanged(nameof(VolumeBarWidthPercentText));
            OnPropertyChanged(nameof(RainColorValue));
            OnPropertyChanged(nameof(RainColorHex));
            OnPropertyChanged(nameof(RainColorBrush));
            OnPropertyChanged(nameof(IsVolumeComponent));
            OnPropertyChanged(nameof(IsRainComponent));
            OnPropertyChanged(nameof(IsSticker));
            OnPropertyChanged(nameof(IsClockComponent));
            OnPropertyChanged(nameof(IsCustomText));
            OnPropertyChanged(nameof(IsWeekCourses));
            OnPropertyChanged(nameof(CourseDays));
            OnPropertyChanged(nameof(CourseDaysText));
            OnPropertyChanged(nameof(TextContent));
            OnPropertyChanged(nameof(TextCarousel));
            OnPropertyChanged(nameof(TextCarouselSeconds));
            OnPropertyChanged(nameof(TextCarouselSecondsText));
            OnPropertyChanged(nameof(TextAlignmentIndex));
            OnPropertyChanged(nameof(AutoWrap));
            OnPropertyChanged(nameof(FontColorValue));
            OnPropertyChanged(nameof(FontColorHex));
            OnPropertyChanged(nameof(FontColorBrush));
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
