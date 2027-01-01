using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel
{
    public const double CustomTextMinWidth = 480;
    public const double CustomTextMaxWidth = 960;

    private sealed class CustomTextState
    {
        public string Signature = "";
        public int PageIndex;
        public DateTime NextSwitch;
    }

    private readonly Dictionary<string, CustomTextState> _customTextStates = new(StringComparer.Ordinal);
    private string _hitokotoText = "";
    private string _hitokotoFrom = "";

    public ObservableCollection<CustomTextItem> CustomTextItems { get; } = new();

    private void RefreshCustomText(DateTime now)
    {
        if (_settings.TextInstances.Count == 0)
        {
            if (CustomTextItems.Count > 0) CustomTextItems.Clear();
            _customTextStates.Clear();
            return;
        }

        var wanted = new HashSet<string>(StringComparer.Ordinal);
        var targetIndex = 0;
        foreach (var instance in _settings.TextInstances)
        {
            var componentId = instance.ComponentId;
            wanted.Add(componentId);
            var layout = _settings.GetComponentLayout(componentId);
            var templates = ParseCustomTextTemplates(layout.TextCarousel, layout.TextContent);
            var interval = layout.TextCarouselSeconds > 0
                ? Math.Clamp(layout.TextCarouselSeconds, 2, 120)
                : 6;

            var signature = interval.ToString(CultureInfo.InvariantCulture) + "|" + string.Join("\u001f", templates);
            if (!_customTextStates.TryGetValue(componentId, out var state))
            {
                state = new CustomTextState();
                _customTextStates[componentId] = state;
            }

            if (!string.Equals(signature, state.Signature, StringComparison.Ordinal))
            {
                state.Signature = signature;
                state.PageIndex = 0;
                state.NextSwitch = now.AddSeconds(interval);
            }
            else if (templates.Count > 1 && now >= state.NextSwitch)
            {
                state.PageIndex = (state.PageIndex + 1) % templates.Count;
                state.NextSwitch = now.AddSeconds(interval);
            }

            var template = templates[Math.Clamp(state.PageIndex, 0, templates.Count - 1)];
            var text = CustomTextTemplate.Render(
                template,
                now,
                ResolveCurrentCourse(now),
                ResolveCurrentClassName(now),
                ResolveNextCourse(now),
                CourseInfoText,
                _hitokotoText,
                _hitokotoFrom);

            var resolvedColor = string.IsNullOrWhiteSpace(layout.FontColor)
                ? _settings.FontColor
                : layout.FontColor;
            var alignment = layout.TextAlignment switch
            {
                1 => TextAlignment.Center,
                2 => TextAlignment.Right,
                _ => TextAlignment.Left,
            };

            var item = CustomTextItems.FirstOrDefault(i =>
                string.Equals(i.ComponentId, componentId, StringComparison.Ordinal));
            if (item is null)
            {
                item = new CustomTextItem(componentId);
                var insertAt = Math.Clamp(targetIndex, 0, CustomTextItems.Count);
                CustomTextItems.Insert(insertAt, item);
            }
            else
            {
                var currentIndex = CustomTextItems.IndexOf(item);
                if (currentIndex != targetIndex && targetIndex >= 0 && targetIndex < CustomTextItems.Count)
                {
                    CustomTextItems.Move(currentIndex, targetIndex);
                }
            }

            item.Apply(text, resolvedColor, alignment, layout.AutoWrap);
            targetIndex++;
        }

        for (var i = CustomTextItems.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(CustomTextItems[i].ComponentId))
                CustomTextItems.RemoveAt(i);
        }

        foreach (var key in _customTextStates.Keys.Where(k => !wanted.Contains(k)).ToList())
            _customTextStates.Remove(key);
    }

    private static List<string> ParseCustomTextTemplates(string? carousel, string? content)
    {
        if (!string.IsNullOrWhiteSpace(carousel))
        {
            var slides = new List<string>();
            foreach (var raw in carousel.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var line = raw.TrimEnd();
                if (!string.IsNullOrWhiteSpace(line)) slides.Add(line);
            }
            if (slides.Count > 0) return slides;
        }

        return [content ?? ""];
    }

    private string ResolveCurrentCourse(DateTime now)
    {
        if (_isInBreak) return string.Empty;
        if (!string.IsNullOrWhiteSpace(_currentClassName)) return _currentClassName;
        if (!string.IsNullOrWhiteSpace(CurrentCourseName)) return CurrentCourseName;
        return _timeline.CurrentCourseName(now);
    }

    private string ResolveCurrentClassName(DateTime now)
        => ResolveCurrentCourse(now);

    private string ResolveNextCourse(DateTime now)
        => _timeline.NextCourseName(now);
}

public sealed class CustomTextItem : INotifyPropertyChanged
{
    private string _text = "";
    private IBrush _brush = Brushes.White;
    private string _colorHex = "";
    private TextAlignment _alignment;
    private bool _autoWrap = true;

    public CustomTextItem(string componentId) => ComponentId = componentId;

    public string ComponentId { get; }

    public string Text
    {
        get => _text;
        private set
        {
            if (string.Equals(_text, value, StringComparison.Ordinal)) return;
            _text = value;
            OnPropertyChanged();
        }
    }

    public IBrush Brush
    {
        get => _brush;
        private set
        {
            if (ReferenceEquals(_brush, value)) return;
            _brush = value;
            OnPropertyChanged();
        }
    }

    public TextAlignment Alignment
    {
        get => _alignment;
        private set
        {
            if (_alignment == value) return;
            _alignment = value;
            OnPropertyChanged();
        }
    }

    public bool AutoWrap
    {
        get => _autoWrap;
        private set
        {
            if (_autoWrap == value) return;
            _autoWrap = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Wrapping));
            OnPropertyChanged(nameof(MaxWidth));
            OnPropertyChanged(nameof(MinWidth));
        }
    }

    public TextWrapping Wrapping => AutoWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;

    public double MaxWidth => AutoWrap ? FullScreenClockViewModel.CustomTextMaxWidth : double.PositiveInfinity;

    public double MinWidth => AutoWrap ? FullScreenClockViewModel.CustomTextMinWidth : 0;

    public void Apply(string text, string colorHex, TextAlignment alignment, bool autoWrap)
    {
        Text = text;
        Alignment = alignment;
        AutoWrap = autoWrap;
        if (string.Equals(_colorHex, colorHex, StringComparison.OrdinalIgnoreCase)) return;

        _colorHex = colorHex;
        Brush = new SolidColorBrush(
            Color.TryParse(colorHex, out var color) ? color : Colors.White);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
