using System.Globalization;
using System.Text.Json;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public static class CiScheduleJsonParser
{
    private static readonly string[] StartTimeNames = { "StartTime", "StartSecond", "Start" };
    private static readonly string[] EndTimeNames = { "EndTime", "EndSecond", "End" };

    public static (string? SelectedProfile, int? OffsetSeconds) ParseSettingsMetadata(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (null, null);

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            string? selectedProfile = null;
            if (CiDataLocator.TryGetProperty(root, "SelectedProfile", out var profileElement))
            {
                selectedProfile = profileElement.ValueKind == JsonValueKind.String
                    ? profileElement.GetString()
                    : profileElement.ToString();
            }

            int? offsetSeconds = null;
            if (CiDataLocator.TryGetProperty(root, "TimeOffsetSeconds", out var offsetElement)
                && TryReadDouble(offsetElement, out var offsetValue))
                offsetSeconds = (int)Math.Round(offsetValue);

            return (selectedProfile, offsetSeconds);
        }
        catch
        {
            return (null, null);
        }
    }

    public static bool TryParseToday(
        string profileJson,
        DateTime date,
        out IReadOnlyList<TimeSlot> slots)
    {
        slots = Array.Empty<TimeSlot>();
        if (string.IsNullOrWhiteSpace(profileJson)) return false;

        try
        {
            using var document = JsonDocument.Parse(profileJson);
            var root = document.RootElement;
            if (!CiDataLocator.TryGetProperty(root, "TimeLayouts", out var layouts)) return false;
            if (!CiDataLocator.TryGetProperty(root, "ClassPlans", out var classPlans)) return false;
            CiDataLocator.TryGetProperty(root, "Subjects", out var subjects);

            if (!TryFindPlan(classPlans, (int)date.DayOfWeek, allowFallback: true, out var plan)) return false;
            if (!TryResolveLayout(root, layouts, plan, out var layout)) return false;
            if (!TryGetLayoutItems(layout, out var items)) return false;

            CiDataLocator.TryGetProperty(plan, "Classes", out var classesElement);
            var hasClasses = classesElement.ValueKind == JsonValueKind.Array;
            var classIndex = 0;
            var parsed = new List<TimeSlot>();

            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) return false;

                var timeType = 0;
                if (CiDataLocator.TryGetProperty(item, "TimeType", out var timeTypeElement)
                    && TryReadInt(timeTypeElement, out var parsedTimeType))
                    timeType = parsedTimeType;

                if (!TryReadSlotTime(item, isStart: true, out var start)
                    || !TryReadSlotTime(item, isStart: false, out var end))
                    return false;

                string? subjectName = null;
                string? subjectId = null;
                if (timeType == 0)
                {
                    if (hasClasses && classIndex < classesElement.GetArrayLength())
                    {
                        var classElement = classesElement[classIndex];
                        if (classElement.ValueKind == JsonValueKind.Object)
                        {
                            if (CiDataLocator.TryGetProperty(classElement, "SubjectId", out var subjectElement)
                                && subjectElement.ValueKind == JsonValueKind.String)
                                subjectId = subjectElement.GetString();
                            if (string.IsNullOrWhiteSpace(subjectId)) subjectId = null;

                            if (CiDataLocator.TryGetProperty(classElement, "Name", out var classNameElement)
                                && classNameElement.ValueKind == JsonValueKind.String)
                                subjectName = classNameElement.GetString();
                        }

                        classIndex++;
                    }

                    if (string.IsNullOrEmpty(subjectId)
                        && CiDataLocator.TryGetProperty(item, "DefaultClassId", out var defaultClassElement)
                        && defaultClassElement.ValueKind == JsonValueKind.String)
                        subjectId = defaultClassElement.GetString();

                    if (string.IsNullOrWhiteSpace(subjectId)) subjectId = null;
                    else if (string.IsNullOrEmpty(subjectName)) subjectName = LookupSubjectName(subjects, subjectId);
                }

                parsed.Add(new TimeSlot(start, end, timeType == 0, subjectName, subjectId));
            }

            if (parsed.Count == 0) return false;
            slots = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<WeekCourseDay> ParseWeek(string profileJson, DateTime today, int days = 7)
    {
        if (string.IsNullOrWhiteSpace(profileJson)) return Array.Empty<WeekCourseDay>();

        try
        {
            using var document = JsonDocument.Parse(profileJson);
            var root = document.RootElement;
            if (!CiDataLocator.TryGetProperty(root, "TimeLayouts", out var layouts)) return Array.Empty<WeekCourseDay>();
            if (!CiDataLocator.TryGetProperty(root, "ClassPlans", out var classPlans)) return Array.Empty<WeekCourseDay>();
            CiDataLocator.TryGetProperty(root, "Subjects", out var subjects);

            var dayCount = Math.Clamp(days, 1, 30);
            var result = new List<WeekCourseDay>();
            for (var offset = 1; offset <= dayCount; offset++)
            {
                var date = today.AddDays(offset);
                if (!TryFindPlan(classPlans, (int)date.DayOfWeek, allowFallback: false, out var plan)) continue;
                if (!TryResolveLayout(root, layouts, plan, out var layout)) continue;
                if (!TryGetLayoutItems(layout, out var items)) continue;

                CiDataLocator.TryGetProperty(plan, "Classes", out var classesElement);
                var hasClasses = classesElement.ValueKind == JsonValueKind.Array;
                var classIndex = 0;
                var dividerPending = false;
                var entries = new List<WeekCourseEntry>();

                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;

                    var timeType = 0;
                    if (CiDataLocator.TryGetProperty(item, "TimeType", out var timeTypeElement)
                        && TryReadInt(timeTypeElement, out var parsedTimeType))
                        timeType = parsedTimeType;
                    if (timeType == 2)
                    {
                        if (entries.Count > 0) dividerPending = true;
                        continue;
                    }
                    if (timeType != 0) continue;

                    if (!TryReadSlotTime(item, isStart: true, out var start)
                        || !TryReadSlotTime(item, isStart: false, out var end))
                        continue;

                    var period = classIndex + 1;
                    JsonElement? classInfo = hasClasses && classIndex < classesElement.GetArrayLength()
                        ? classesElement[classIndex]
                        : null;
                    classIndex++;

                    if (CiDataLocator.TryGetProperty(item, "IsHideDefault", out var hideElement)
                        && TryReadBool(hideElement, out var hideDefault) && hideDefault)
                        continue;

                    if (classInfo is { ValueKind: JsonValueKind.Object } info
                        && CiDataLocator.TryGetProperty(info, "IsEnabled", out var enabledElement)
                        && TryReadBool(enabledElement, out var isEnabled) && !isEnabled)
                        continue;

                    string? subjectId = null;
                    if (classInfo is { ValueKind: JsonValueKind.Object } classObject
                        && CiDataLocator.TryGetProperty(classObject, "SubjectId", out var subjectElement)
                        && subjectElement.ValueKind == JsonValueKind.String)
                        subjectId = subjectElement.GetString();

                    if (string.IsNullOrWhiteSpace(subjectId)
                        && CiDataLocator.TryGetProperty(item, "DefaultClassId", out var defaultClassElement)
                        && defaultClassElement.ValueKind == JsonValueKind.String)
                        subjectId = defaultClassElement.GetString();
                    if (string.IsNullOrWhiteSpace(subjectId)) continue;

                    var subjectName = LookupSubjectName(subjects, subjectId);
                    if (string.IsNullOrWhiteSpace(subjectName)) continue;

                    entries.Add(new WeekCourseEntry(period, start, end, subjectName, dividerPending));
                    dividerPending = false;
                }

                if (entries.Count > 0)
                    result.Add(new WeekCourseDay(date, entries));
            }

            return result;
        }
        catch
        {
            return Array.Empty<WeekCourseDay>();
        }
    }

    private static bool TryResolveLayout(
        JsonElement profileRoot,
        JsonElement layouts,
        JsonElement plan,
        out JsonElement layout)
    {
        if (CiDataLocator.TryGetProperty(plan, "TimeLayout", out var inlineLayout)
            && inlineLayout.ValueKind == JsonValueKind.Object)
        {
            layout = inlineLayout;
            return true;
        }

        string? layoutId = null;
        if (CiDataLocator.TryGetProperty(plan, "TimeLayoutId", out var layoutIdElement))
        {
            layoutId = layoutIdElement.ValueKind == JsonValueKind.String
                ? layoutIdElement.GetString()
                : layoutIdElement.ToString();
        }

        return TryFindLayout(layouts, layoutId, out layout);
    }

    private static bool TryGetLayoutItems(JsonElement layout, out JsonElement items)
    {
        if (!CiDataLocator.TryGetProperty(layout, "Layouts", out items)
            && !CiDataLocator.TryGetProperty(layout, "Items", out items))
            return false;

        return items.ValueKind == JsonValueKind.Array;
    }

    private static bool TryFindPlan(
        JsonElement classPlans,
        int weekDay,
        bool allowFallback,
        out JsonElement plan)
    {
        plan = default;
        JsonElement? activated = null;
        JsonElement? onlyEnabled = null;
        var enabledCount = 0;

        foreach (var (_, candidate) in EnumerateDictionary(classPlans))
        {
            if (candidate.ValueKind != JsonValueKind.Object) continue;
            if (CiDataLocator.TryGetProperty(candidate, "IsOverlay", out var overlayElement)
                && TryReadBool(overlayElement, out var isOverlay) && isOverlay)
                continue;

            var isEnabled = true;
            if (CiDataLocator.TryGetProperty(candidate, "IsEnabled", out var enabledElement)
                && TryReadBool(enabledElement, out var enabled))
                isEnabled = enabled;
            if (!isEnabled) continue;

            enabledCount++;
            onlyEnabled ??= candidate;
            if (CiDataLocator.TryGetProperty(candidate, "IsActivated", out var activatedElement)
                && TryReadBool(activatedElement, out var isActivated) && isActivated)
                activated ??= candidate;

            if (!CiDataLocator.TryGetProperty(candidate, "TimeRule", out var timeRule)) continue;
            if (!CiDataLocator.TryGetProperty(timeRule, "WeekDay", out var weekDayElement)) continue;
            if (!TryReadInt(weekDayElement, out var candidateDay) || candidateDay != weekDay) continue;

            plan = candidate;
            return true;
        }

        if (!allowFallback) return false;

        if (activated is { } activatedPlan)
        {
            plan = activatedPlan;
            return true;
        }

        if (enabledCount == 1 && onlyEnabled is { } singlePlan)
        {
            plan = singlePlan;
            return true;
        }

        return false;
    }

    private static bool TryFindLayout(JsonElement layouts, string? layoutId, out JsonElement layout)
    {
        layout = default;
        Guid? wantedId = Guid.TryParse(layoutId, out var parsedId) ? parsedId : null;

        if (layouts.ValueKind == JsonValueKind.Object)
        {
            if (!string.IsNullOrEmpty(layoutId) && CiDataLocator.TryGetProperty(layouts, layoutId, out layout))
                return true;

            if (wantedId is { } wanted)
            {
                foreach (var property in layouts.EnumerateObject())
                {
                    if (!Guid.TryParse(property.Name, out var keyId) || keyId != wanted) continue;
                    layout = property.Value;
                    return true;
                }
            }

            var dictionaryProperties = layouts.EnumerateObject().ToList();
            if (dictionaryProperties.Count == 1)
            {
                layout = dictionaryProperties[0].Value;
                return true;
            }
        }
        else if (layouts.ValueKind == JsonValueKind.Array)
        {
            foreach (var candidate in layouts.EnumerateArray())
            {
                if (candidate.ValueKind != JsonValueKind.Object) continue;
                if (!CiDataLocator.TryGetProperty(candidate, "Id", out var idElement)
                    && !CiDataLocator.TryGetProperty(candidate, "Guid", out idElement)
                    && !CiDataLocator.TryGetProperty(candidate, "Key", out idElement))
                    continue;

                var idText = idElement.ValueKind == JsonValueKind.String ? idElement.GetString() : idElement.ToString();
                if (wantedId is not { } arrayWanted) continue;
                if (!Guid.TryParse(idText, out var candidateId) || candidateId != arrayWanted) continue;
                layout = candidate;
                return true;
            }

            if (layouts.GetArrayLength() == 1)
            {
                layout = layouts[0];
                return true;
            }
        }

        return false;
    }

    private static string? LookupSubjectName(JsonElement subjects, string subjectId)
    {
        if (subjects.ValueKind == JsonValueKind.Object)
        {
            if (CiDataLocator.TryGetProperty(subjects, subjectId, out var directSubject)
                && CiDataLocator.TryGetProperty(directSubject, "Name", out var directName)
                && directName.ValueKind == JsonValueKind.String)
                return directName.GetString();

            if (Guid.TryParse(subjectId, out var wanted))
            {
                foreach (var property in subjects.EnumerateObject())
                {
                    if (!Guid.TryParse(property.Name, out var keyId) || keyId != wanted) continue;
                    if (CiDataLocator.TryGetProperty(property.Value, "Name", out var nameElement)
                        && nameElement.ValueKind == JsonValueKind.String)
                        return nameElement.GetString();
                }
            }

            var subjectProperties = subjects.EnumerateObject().ToList();
            if (subjectProperties.Count == 1
                && CiDataLocator.TryGetProperty(subjectProperties[0].Value, "Name", out var onlyName)
                && onlyName.ValueKind == JsonValueKind.String)
                return onlyName.GetString();
        }
        else if (subjects.ValueKind == JsonValueKind.Array)
        {
            foreach (var subject in subjects.EnumerateArray())
            {
                if (subject.ValueKind != JsonValueKind.Object) continue;
                if (!CiDataLocator.TryGetProperty(subject, "Id", out var idElement)) continue;
                var idText = idElement.ValueKind == JsonValueKind.String ? idElement.GetString() : idElement.ToString();
                if (!Guid.TryParse(idText, out var keyId)
                    || !Guid.TryParse(subjectId, out var wanted)
                    || keyId != wanted)
                    continue;

                if (CiDataLocator.TryGetProperty(subject, "Name", out var nameElement)
                    && nameElement.ValueKind == JsonValueKind.String)
                    return nameElement.GetString();
            }
        }

        return null;
    }

    private static IEnumerable<KeyValuePair<string?, JsonElement>> EnumerateDictionary(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
                yield return new KeyValuePair<string?, JsonElement>(property.Name, property.Value);
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                yield return new KeyValuePair<string?, JsonElement>(null, item);
        }
    }

    private static bool TryReadBool(JsonElement element, out bool value)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.True:
                value = true;
                return true;
            case JsonValueKind.False:
                value = false;
                return true;
            case JsonValueKind.Number:
                if (element.TryGetDouble(out var number))
                {
                    value = number != 0;
                    return true;
                }
                break;
            case JsonValueKind.String:
                if (bool.TryParse(element.GetString(), out var parsed))
                {
                    value = parsed;
                    return true;
                }
                break;
        }

        value = false;
        return false;
    }

    private static bool TryReadInt(JsonElement element, out int value)
    {
        value = 0;
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                if (element.TryGetInt32(out value)) return true;
                if (element.TryGetDouble(out var number))
                {
                    value = (int)Math.Round(number);
                    return true;
                }
                return false;
            case JsonValueKind.String:
                var text = element.GetString();
                if (string.IsNullOrWhiteSpace(text)) return false;
                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedNumber))
                {
                    value = (int)Math.Round(parsedNumber);
                    return true;
                }
                return false;
            case JsonValueKind.True:
                value = 1;
                return true;
            case JsonValueKind.False:
                value = 0;
                return true;
            default:
                return false;
        }
    }

    private static bool TryReadDouble(JsonElement element, out double value)
    {
        value = 0;
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                return element.TryGetDouble(out value);
            case JsonValueKind.String:
                return double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }

    private static bool TryReadSlotTime(JsonElement item, bool isStart, out TimeSpan time)
    {
        var names = isStart ? StartTimeNames : EndTimeNames;
        foreach (var name in names)
        {
            if (!CiDataLocator.TryGetProperty(item, name, out var element)) continue;
            if (TryReadTimeValue(element, name.EndsWith("Second", StringComparison.OrdinalIgnoreCase), out time))
                return true;
        }

        if (!isStart && TryReadSlotTime(item, isStart: true, out time)) return true;

        time = default;
        return false;
    }

    private static bool TryReadTimeValue(JsonElement element, bool secondsFirst, out TimeSpan time)
    {
        time = default;
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var text = element.GetString();
                if (string.IsNullOrWhiteSpace(text)) return false;
                if (secondsFirst)
                {
                    if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var secondsFromText))
                    {
                        time = TimeSpan.FromSeconds(secondsFromText);
                        return true;
                    }
                    return TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out time);
                }
                if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out time)) return true;
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var numericSeconds))
                {
                    time = TimeSpan.FromSeconds(numericSeconds);
                    return true;
                }
                return false;
            case JsonValueKind.Number:
                if (!element.TryGetDouble(out var number)) return false;
                time = TimeSpan.FromSeconds(number);
                return true;
            default:
                return false;
        }
    }
}
