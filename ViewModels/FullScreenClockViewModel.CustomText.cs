using System.Globalization;
using Avalonia.Media;
using ClassIsland.Shared.Enums;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel
{
    public const string CustomTextComponentId = "customText";

    private string _customText = "";
    private IBrush _customTextBrush = Brushes.White;
    private TextAlignment _customTextAlignment;
    private string _customTextSourceSignature = "";
    private string _customTextColorHex = "";
    private int _customTextPageIndex;
    private DateTime _customTextNextSwitch;

    public string CustomText
    {
        get => _customText;
        private set => SetProperty(ref _customText, value);
    }

    public IBrush CustomTextBrush
    {
        get => _customTextBrush;
        private set => SetProperty(ref _customTextBrush, value);
    }

    public TextAlignment CustomTextAlignment
    {
        get => _customTextAlignment;
        private set => SetProperty(ref _customTextAlignment, value);
    }

    public double CustomTextMaxWidth => 960;
    public double CustomTextMinWidth => 480;

    private void RefreshCustomText(DateTime now)
    {
        var layout = _settings.GetComponentLayout(CustomTextComponentId);
        var templates = ParseCustomTextTemplates(layout.TextCarousel, layout.TextContent);
        var interval = layout.TextCarouselSeconds > 0
            ? Math.Clamp(layout.TextCarouselSeconds, 2, 120)
            : 6;

        var signature = interval.ToString(CultureInfo.InvariantCulture) + "|" + string.Join("\u001f", templates);
        if (!string.Equals(signature, _customTextSourceSignature, StringComparison.Ordinal))
        {
            _customTextSourceSignature = signature;
            _customTextPageIndex = 0;
            _customTextNextSwitch = now.AddSeconds(interval);
        }
        else if (templates.Count > 1 && now >= _customTextNextSwitch)
        {
            _customTextPageIndex = (_customTextPageIndex + 1) % templates.Count;
            _customTextNextSwitch = now.AddSeconds(interval);
        }

        var template = templates[Math.Clamp(_customTextPageIndex, 0, templates.Count - 1)];
        CustomText = CustomTextTemplate.Render(
            template,
            now,
            ResolveCurrentCourse(now),
            ResolveCurrentClassName(now),
            ResolveNextCourse(now),
            CourseInfoText);

        var resolvedColor = string.IsNullOrWhiteSpace(layout.FontColor)
            ? _settings.FontColor
            : layout.FontColor;
        if (!string.Equals(resolvedColor, _customTextColorHex, StringComparison.OrdinalIgnoreCase))
        {
            _customTextColorHex = resolvedColor;
            CustomTextBrush = new SolidColorBrush(
                Color.TryParse(resolvedColor, out var color) ? color : Colors.White);
        }

        CustomTextAlignment = layout.TextAlignment switch
        {
            1 => TextAlignment.Center,
            2 => TextAlignment.Right,
            _ => TextAlignment.Left,
        };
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

        try
        {
            if (LessonsService is { } lessons)
            {
                if (lessons.CurrentState != TimeState.OnClass)
                    return string.Empty;
                if (!string.IsNullOrWhiteSpace(_currentClassName))
                    return _currentClassName;
                if (!string.IsNullOrWhiteSpace(CurrentCourseName))
                    return CurrentCourseName;
            }
        }
        catch
        {
            // Fall back to the local schedule when ClassIsland state is unavailable.
        }

        foreach (var slot in _todaySlots)
        {
            if (slot.IsClass && !string.IsNullOrWhiteSpace(slot.SubjectName) &&
                now.TimeOfDay >= slot.Start && now.TimeOfDay < slot.End)
                return slot.SubjectName;
        }

        return string.Empty;
    }

    private string ResolveCurrentClassName(DateTime now)
        => ResolveCurrentCourse(now);

    private string ResolveNextCourse(DateTime now)
    {
        foreach (var slot in _todaySlots)
        {
            if (!slot.IsClass || string.IsNullOrWhiteSpace(slot.SubjectName)) continue;
            if (now.TimeOfDay < slot.Start) return slot.SubjectName;
        }
        return "";
    }
}
