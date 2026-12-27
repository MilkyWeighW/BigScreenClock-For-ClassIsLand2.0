using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using LargeScreenClockRevived.Models;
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

    public bool IsCustomText => string.Equals(_componentId, FullScreenClockViewModel.CustomTextComponentId,
        StringComparison.Ordinal);

    public bool IsWeekCourses => string.Equals(_componentId, FullScreenClockViewModel.WeekCoursesComponentId,
        StringComparison.Ordinal);

    public bool CourseShowDay
    {
        get => IsCourseVisible(1);
        set => SetCourseVisible(1, value);
    }

    public bool CourseShowTime
    {
        get => IsCourseVisible(2);
        set => SetCourseVisible(2, value);
    }

    public bool CourseShowPeriod
    {
        get => IsCourseVisible(4);
        set => SetCourseVisible(4, value);
    }

    public bool CourseShowSubject
    {
        get => IsCourseVisible(8);
        set => SetCourseVisible(8, value);
    }

    private bool IsCourseVisible(int bit) => ((_layout?.CourseHiddenMask ?? 0) & bit) == 0;

    private void SetCourseVisible(int bit, bool visible)
    {
        if (_layout is null) return;
        var mask = _layout.CourseHiddenMask;
        var next = visible ? mask & ~bit : mask | bit;
        if (mask == next) return;
        _layout.CourseHiddenMask = next;
        OnPropertyChanged(nameof(CourseShowDay));
        OnPropertyChanged(nameof(CourseShowTime));
        OnPropertyChanged(nameof(CourseShowPeriod));
        OnPropertyChanged(nameof(CourseShowSubject));
    }

    public void Reset()
    {
        _layout?.Reset();
        if (IsCustomText && _layout is not null) _layout.TextAlignment = 1;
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

    public string TextCarouselSecondsText => $"{TextCarouselSeconds:0.#} 秒";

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
                ? Plugin.Settings?.FontColor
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
            OnPropertyChanged(nameof(IsCustomText));
            OnPropertyChanged(nameof(IsWeekCourses));
            OnPropertyChanged(nameof(CourseShowDay));
            OnPropertyChanged(nameof(CourseShowTime));
            OnPropertyChanged(nameof(CourseShowPeriod));
            OnPropertyChanged(nameof(CourseShowSubject));
            OnPropertyChanged(nameof(TextContent));
            OnPropertyChanged(nameof(TextCarousel));
            OnPropertyChanged(nameof(TextCarouselSeconds));
            OnPropertyChanged(nameof(TextCarouselSecondsText));
            OnPropertyChanged(nameof(TextAlignmentIndex));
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
