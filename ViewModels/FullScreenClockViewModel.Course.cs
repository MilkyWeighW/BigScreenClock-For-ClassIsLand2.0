

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Timers;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using ClassIsland.Core;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Icons;
using ClassIsland.Core.Models.Components;
using ClassIsland.Shared.Enums;
using ClassIsland.Shared.Models.Profile;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.NoiseDetection;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.Views;
using Microsoft.Extensions.DependencyInjection;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel : INotifyPropertyChanged
{
    public bool ShowCourseInfo
    {
        get => _showCourseInfo;
        set { _showCourseInfo = value; OnPropertyChanged(); }
    }

    public string CourseInfoText
    {
        get => _courseInfoText;
        set => SetProperty(ref _courseInfoText, value);
    }

    private double _courseProgress;

    public double CourseProgress
    {
        get => _courseProgress;
        set => SetProperty(ref _courseProgress, value);
    }

    private bool _showCourseProgress;

    public bool ShowCourseProgress
    {
        get => _showCourseProgress;
        set => SetProperty(ref _showCourseProgress, value);
    }

    public int CourseInfoFontSize
    {
        get => _courseInfoFontSize;
        set { _courseInfoFontSize = value; OnPropertyChanged(); }
    }

    private void LoadTodaySchedule()
    {
        _scheduleDate = DateTime.Today;
        _todaySlots.Clear();

        if ((TryReadScheduleFromServices() ?? ReadScheduleFromDisk()) is not { } data) return;
        _todaySlots.AddRange(data.Slots);
        _timeOffsetSeconds = data.OffsetSeconds;
    }

    private async void ReloadTodayScheduleAsync()
    {
        if (_loadingSchedule) return;
        _loadingSchedule = true;

        _scheduleDate = DateTime.Today;
        try
        {
            var data = await Task.Run(ReadScheduleFromDisk);

            data ??= TryReadScheduleFromServices();
            if (data is not { } loaded) return;
            _todaySlots.Clear();
            _todaySlots.AddRange(loaded.Slots);
            _timeOffsetSeconds = loaded.OffsetSeconds;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ViewModel] 异步重载课表: {ex}");
        }
        finally
        {
            _loadingSchedule = false;
        }
    }

    private (List<TimeSlot> Slots, int OffsetSeconds)? TryReadScheduleFromServices()
    {
        try
        {
            var lessons = _serviceProvider.GetService<ILessonsService>();
            if (lessons is null) return null;

            ClassPlan? plan = null;
            try
            {

                plan = lessons.GetClassPlanByDate(NowVirtual.Date, out _);
            }
            catch
            {

            }
            plan ??= lessons.CurrentClassPlan;
            if (plan is null) return null;

            var profile = _serviceProvider.GetService<IProfileService>()?.Profile;
            if (profile is null) return null;
            if (!profile.TimeLayouts.TryGetValue(plan.TimeLayoutId, out var layout)) return null;
            if (layout.Layouts.Count == 0) return null;

            var slots = new List<TimeSlot>();
            var classes = plan.Classes;
            var classIndex = 0;
            foreach (var item in layout.Layouts)
            {
                string? subjectName = null;
                string? subjectId = null;
                if (item.TimeType == 0)
                {

                    var subjectGuid = classIndex < classes.Count ? classes[classIndex].SubjectId : Guid.Empty;
                    if (subjectGuid == Guid.Empty) subjectGuid = item.DefaultClassId;
                    if (subjectGuid != Guid.Empty)
                    {
                        subjectId = subjectGuid.ToString();
                        if (profile.Subjects.TryGetValue(subjectGuid, out var subject)) subjectName = subject.Name;
                    }
                    classIndex++;
                }

                slots.Add(new TimeSlot
                {
                    Start = item.StartTime,
                    End = item.EndTime,
                    IsClass = item.TimeType == 0,
                    SubjectName = subjectName,
                    SubjectId = subjectId,
                });
            }

            if (slots.Count == 0) return null;

            return (slots, ReadCiTimeOffsetSeconds() ?? _timeOffsetSeconds);
        }
        catch
        {

            return null;
        }
    }

    private static (List<TimeSlot> Slots, int OffsetSeconds)? ReadScheduleFromDisk()
    {
        try
        {
            var root = FindCiRoot();
            if (root is null)
            {
                LogScheduleIssueOnce("找不到 CI 数据目录（Plugin.ConfigFolder 未初始化）");
                return null;
            }

            string? selectedProfile = null;
            var offsetSeconds = 0;
            if (FindCiSettingsFile(root) is { } settingsPath)
            {
                try
                {
                    using var settingsDoc = JsonDocument.Parse(File.ReadAllText(settingsPath));
                    var settingsRoot = settingsDoc.RootElement;
                    if (TryGetProperty(settingsRoot, "SelectedProfile", out var profileElement))
                        selectedProfile = profileElement.ValueKind == JsonValueKind.String ? profileElement.GetString() : profileElement.ToString();

                    if (TryGetProperty(settingsRoot, "TimeOffsetSeconds", out var offsetElement) && TryReadDouble(offsetElement, out var offsetValue))
                        offsetSeconds = (int)Math.Round(offsetValue);
                }
                catch (Exception ex)
                {

                    LogScheduleIssueOnce("读取 CI Settings.json", ex);
                }
            }

            var profilePath = FindProfileFile(root, selectedProfile);
            if (profilePath is null)
            {
                LogScheduleIssueOnce("在 Profiles 目录里找不到可用的档案文件");
                return null;
            }

            using var profileDoc = JsonDocument.Parse(File.ReadAllText(profilePath));
            var profileRoot = profileDoc.RootElement;
            if (!TryGetProperty(profileRoot, "TimeLayouts", out var layouts))
            {
                LogScheduleIssueOnce("档案里没有 TimeLayouts");
                return null;
            }
            if (!TryGetProperty(profileRoot, "ClassPlans", out var classPlans))
            {
                LogScheduleIssueOnce("档案里没有 ClassPlans");
                return null;
            }

            TryGetProperty(profileRoot, "Subjects", out var subjects);

            if (!TryFindTodayPlan(classPlans, (int)DateTime.Now.DayOfWeek, out var plan))
            {
                LogScheduleIssueOnce("档案里没有匹配今天（含兜底）的课表");
                return null;
            }

            JsonElement layout;
            if (!TryGetProperty(plan, "TimeLayout", out var inlineLayout) || inlineLayout.ValueKind != JsonValueKind.Object)
            {
                string? layoutId = null;
                if (TryGetProperty(plan, "TimeLayoutId", out var layoutIdElement))
                    layoutId = layoutIdElement.ValueKind == JsonValueKind.String ? layoutIdElement.GetString() : layoutIdElement.ToString();
                if (!TryFindLayout(layouts, layoutId, out layout))
                {
                    LogScheduleIssueOnce("当天课表引用的时间表在 TimeLayouts 里找不到");
                    return null;
                }
            }
            else
            {
                layout = inlineLayout;
            }

            if (!TryGetProperty(layout, "Layouts", out var items) && !TryGetProperty(layout, "Items", out items))
            {
                LogScheduleIssueOnce("时间表里没有 Layouts 数组");
                return null;
            }
            if (items.ValueKind != JsonValueKind.Array)
            {
                LogScheduleIssueOnce("时间表的 Layouts 不是数组");
                return null;
            }

            TryGetProperty(plan, "Classes", out var classesElement);
            var hasClasses = classesElement.ValueKind == JsonValueKind.Array;
            var classIndex = 0;
            var slots = new List<TimeSlot>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    LogScheduleIssueOnce("时间点不是对象");
                    return null;
                }

                var timeType = 0;
                if (TryGetProperty(item, "TimeType", out var timeTypeElement) && TryReadInt(timeTypeElement, out var parsedTimeType))
                    timeType = parsedTimeType;

                if (!TryReadSlotTime(item, isStart: true, out var start) || !TryReadSlotTime(item, isStart: false, out var end))
                {
                    LogScheduleIssueOnce("时间点缺少可解析的起止时间（StartTime/StartSecond）");
                    return null;
                }

                string? subjectName = null;
                string? subjectId = null;
                if (timeType == 0)
                {
                    if (hasClasses && classIndex < classesElement.GetArrayLength())
                    {
                        var classElement = classesElement[classIndex];
                        if (classElement.ValueKind == JsonValueKind.Object)
                        {
                            if (TryGetProperty(classElement, "SubjectId", out var subjectElement) && subjectElement.ValueKind == JsonValueKind.String)
                                subjectId = subjectElement.GetString();
                            if (string.IsNullOrWhiteSpace(subjectId)) subjectId = null;
                            if (TryGetProperty(classElement, "Name", out var classNameElement) && classNameElement.ValueKind == JsonValueKind.String)
                                subjectName = classNameElement.GetString();
                        }
                        classIndex++;
                    }

                    if (string.IsNullOrEmpty(subjectId) && TryGetProperty(item, "DefaultClassId", out var defaultClassElement) && defaultClassElement.ValueKind == JsonValueKind.String)
                        subjectId = defaultClassElement.GetString();
                    if (string.IsNullOrWhiteSpace(subjectId)) subjectId = null;
                    else if (string.IsNullOrEmpty(subjectName)) subjectName = LookupSubjectName(subjects, subjectId);
                }

                slots.Add(new TimeSlot
                {
                    Start = start,
                    End = end,
                    IsClass = timeType == 0,
                    SubjectName = subjectName,
                    SubjectId = subjectId,
                });
            }

            if (slots.Count == 0)
            {
                LogScheduleIssueOnce("时间表里没有可用时段");
                return null;
            }

            return (slots, offsetSeconds);
        }
        catch (Exception ex)
        {
            LogScheduleIssueOnce("读取档案", ex);
            return null;
        }
    }

    private static readonly string[] StartTimeNames = { "StartTime", "StartSecond", "Start" };
    private static readonly string[] EndTimeNames = { "EndTime", "EndSecond", "End" };

    private static readonly object ScheduleLogGate = new();
    private static bool _scheduleIssueLogged;

    private static void LogScheduleIssueOnce(string step, Exception? exception = null)
    {
        lock (ScheduleLogGate)
        {
            if (_scheduleIssueLogged) return;
            _scheduleIssueLogged = true;
        }

        System.Diagnostics.Debug.WriteLine(exception is null
            ? $"[ViewModel] 课表解析失败：{step}"
            : $"[ViewModel] 课表解析失败（{step}）：{exception}");
    }

    private static string? FindCiRoot()
    {
        try
        {
            var start = Plugin.ConfigFolder;
            if (string.IsNullOrEmpty(start)) return null;

            var dir = new DirectoryInfo(start).Parent;
            for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "Profiles"))) return dir.FullName;
                var settings = Path.Combine(dir.FullName, "Settings.json");
                if (File.Exists(settings) && LooksLikeCiSettings(settings)) return dir.FullName;
            }

            return Path.GetFullPath(Path.Combine(start, "..", "..", ".."));
        }
        catch
        {
            return null;
        }
    }

    private static bool LooksLikeCiSettings(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return TryGetProperty(doc.RootElement, "SelectedProfile", out _)
                   || TryGetProperty(doc.RootElement, "TimeOffsetSeconds", out _);
        }
        catch
        {
            return false;
        }
    }

    private static string? FindCiSettingsFile(string root)
    {
        var direct = Path.Combine(root, "Settings.json");
        if (File.Exists(direct)) return direct;
        var underConfig = Path.Combine(root, "Config", "Settings.json");
        return File.Exists(underConfig) ? underConfig : null;
    }

    private static string? FindProfileFile(string root, string? selectedProfile)
    {
        var profilesDir = Path.Combine(root, "Profiles");
        if (!Directory.Exists(profilesDir)) return null;

        if (!string.IsNullOrWhiteSpace(selectedProfile))
        {
            var direct = Path.Combine(profilesDir, selectedProfile);
            if (File.Exists(direct)) return direct;
            if (!Path.HasExtension(selectedProfile) && File.Exists(direct + ".json")) return direct + ".json";
        }

        var files = Directory.GetFiles(profilesDir, "*.json");
        if (files.Length == 0) return null;
        if (files.Length == 1) return files[0];
        var defaultFile = files.FirstOrDefault(file =>
            string.Equals(Path.GetFileName(file), "Default.json", StringComparison.OrdinalIgnoreCase));
        return defaultFile ?? files.OrderByDescending(File.GetLastWriteTimeUtc).First();
    }

    private static bool TryFindTodayPlan(JsonElement classPlans, int weekDay, out JsonElement plan)
    {
        plan = default;
        JsonElement? activated = null;
        JsonElement? onlyEnabled = null;
        var enabledCount = 0;

        foreach (var (_, candidate) in EnumerateDictionary(classPlans))
        {
            if (candidate.ValueKind != JsonValueKind.Object) continue;
            if (TryGetProperty(candidate, "IsOverlay", out var overlayElement)
                && TryReadBool(overlayElement, out var isOverlay) && isOverlay) continue;

            var isEnabled = true;
            if (TryGetProperty(candidate, "IsEnabled", out var enabledElement)
                && TryReadBool(enabledElement, out var enabled)) isEnabled = enabled;
            if (!isEnabled) continue;

            enabledCount++;
            onlyEnabled ??= candidate;
            if (TryGetProperty(candidate, "IsActivated", out var activatedElement)
                && TryReadBool(activatedElement, out var isActivated) && isActivated)
                activated ??= candidate;

            if (!TryGetProperty(candidate, "TimeRule", out var timeRule)) continue;
            if (!TryGetProperty(timeRule, "WeekDay", out var weekDayElement)) continue;
            if (!TryReadInt(weekDayElement, out var candidateDay) || candidateDay != weekDay) continue;

            plan = candidate;
            return true;
        }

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
            if (!string.IsNullOrEmpty(layoutId) && TryGetProperty(layouts, layoutId, out layout)) return true;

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
                if (!TryGetProperty(candidate, "Id", out var idElement)
                    && !TryGetProperty(candidate, "Guid", out idElement)
                    && !TryGetProperty(candidate, "Key", out idElement))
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
            if (TryGetProperty(subjects, subjectId, out var directSubject)
                && TryGetProperty(directSubject, "Name", out var directName)
                && directName.ValueKind == JsonValueKind.String)
                return directName.GetString();

            if (Guid.TryParse(subjectId, out var wanted))
            {
                foreach (var property in subjects.EnumerateObject())
                {
                    if (!Guid.TryParse(property.Name, out var keyId) || keyId != wanted) continue;
                    if (TryGetProperty(property.Value, "Name", out var nameElement)
                        && nameElement.ValueKind == JsonValueKind.String)
                        return nameElement.GetString();
                }
            }

            var subjectProperties = subjects.EnumerateObject().ToList();
            if (subjectProperties.Count == 1
                && TryGetProperty(subjectProperties[0].Value, "Name", out var onlyName)
                && onlyName.ValueKind == JsonValueKind.String)
                return onlyName.GetString();
        }
        else if (subjects.ValueKind == JsonValueKind.Array)
        {
            foreach (var subject in subjects.EnumerateArray())
            {
                if (subject.ValueKind != JsonValueKind.Object) continue;
                if (!TryGetProperty(subject, "Id", out var idElement)) continue;
                var idText = idElement.ValueKind == JsonValueKind.String ? idElement.GetString() : idElement.ToString();
                if (!Guid.TryParse(idText, out var keyId) || !Guid.TryParse(subjectId, out var wanted) || keyId != wanted) continue;
                if (TryGetProperty(subject, "Name", out var nameElement)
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

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.Object) return false;
        if (element.TryGetProperty(name, out value)) return true;

        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }
        return false;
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
            if (!TryGetProperty(item, name, out var element)) continue;
            if (TryReadTimeValue(element, name.EndsWith("Second", StringComparison.OrdinalIgnoreCase), out time)) return true;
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

    private static int? ReadCiTimeOffsetSeconds()
    {
        try
        {
            var root = FindCiRoot();
            if (root is null) return null;
            if (FindCiSettingsFile(root) is not { } settingsPath) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (!TryGetProperty(doc.RootElement, "TimeOffsetSeconds", out var offsetElement)) return null;
            return TryReadDouble(offsetElement, out var offsetValue) ? (int)Math.Round(offsetValue) : null;
        }
        catch
        {
            return null;
        }
    }

    private void UpdateCourseInfo(DateTime now)
    {
        var time = now.TimeOfDay;
        TimeSlot? current = null;
        TimeSlot? nextClass = null;

        for (int i = 0; i < _todaySlots.Count; i++)
        {
            var s = _todaySlots[i];
            if (time >= s.Start && time < s.End)
            {
                current = s;
                for (int j = i + 1; j < _todaySlots.Count; j++)
                {
                    if (_todaySlots[j].IsClass && !string.IsNullOrEmpty(_todaySlots[j].SubjectName))
                    { nextClass = _todaySlots[j]; break; }
                }
                break;
            }
        }

        if (current != null && current.IsClass && !string.IsNullOrEmpty(current.SubjectName))
        {

            CourseInfoText = $"当前课程为 {current.SubjectName}   {current.Start:hh\\:mm} — {current.End:hh\\:mm}{FormatBellTime(current)}";
        }
        else if (_isInBreak && nextClass != null)
        {

            CourseInfoText = $"下节课程为 {nextClass.SubjectName}   {nextClass.Start:hh\\:mm} — {nextClass.End:hh\\:mm}{FormatBellTime(nextClass)}";
        }
        else
        {
            CourseInfoText = "";
        }

        if (current != null)
        {
            CourseProgress = ProgressCalculator.Calc(time, current.Start, current.End);
            ShowCourseProgress = true;
        }
        else
        {
            ShowCourseProgress = false;
            CourseProgress = 0;
        }
    }

    private string FormatBellTime(TimeSlot slot)
    {
        if (!_settings.ShowBellTime || _timeOffsetSeconds == 0) return "";
        var offset = TimeSpan.FromSeconds(_timeOffsetSeconds);
        var bellStart = slot.Start - offset;
        var bellEnd = slot.End - offset;
        var fmt = _timeOffsetSeconds % 60 == 0 ? @"hh\:mm" : @"hh\:mm\:ss";
        return $"（实际打铃 {bellStart.ToString(fmt)} — {bellEnd.ToString(fmt)}）";
    }

    private void SubscribeToClassEvents()
    {
        try
        {
            var lessonsService = _serviceProvider.GetRequiredService<ILessonsService>();

            lessonsService.CurrentTimeStateChanged -= OnTimeStateChanged;
            lessonsService.CurrentTimeStateChanged += OnTimeStateChanged;

            Dispatcher.UIThread.Post(() => OnTimeStateChanged(null, EventArgs.Empty));
        }
        catch { }
    }

    private void UnsubscribeToClassEvents()
    {
        try
        {
            var lessonsService = _serviceProvider.GetRequiredService<ILessonsService>();
            lessonsService.CurrentTimeStateChanged -= OnTimeStateChanged;
        }
        catch { }
    }

    private DateTime? LookupActualClassStart(string subjectName, string? subjectId = null)
    {
        if (_todaySlots.Count == 0) return null;
        if (string.IsNullOrEmpty(subjectName) && string.IsNullOrWhiteSpace(subjectId)) return null;

        var now = NowVirtual;
        foreach (var slot in _todaySlots)
        {
            if (!slot.IsClass) continue;
            if (now.TimeOfDay < slot.Start || now.TimeOfDay >= slot.End) continue;

            var matches = !string.IsNullOrWhiteSpace(subjectId) && !string.IsNullOrWhiteSpace(slot.SubjectId)
                ? slot.SubjectId == subjectId
                : slot.SubjectName == subjectName;
            if (matches) return now.Date + slot.Start;
        }
        return null;
    }

    private string? LookupCurrentClassSubjectId()
    {
        if (_todaySlots.Count == 0) return null;
        var now = NowVirtual;
        foreach (var slot in _todaySlots)
        {
            if (slot.IsClass && !string.IsNullOrEmpty(slot.SubjectName)
                && now.TimeOfDay >= slot.Start && now.TimeOfDay < slot.End)
            {
                return slot.SubjectId;
            }
        }
        return null;
    }

    private DateTime? LookupCurrentClassStart()
    {
        if (_todaySlots.Count == 0) return null;
        var now = NowVirtual;
        foreach (var slot in _todaySlots)
        {
            if (slot.IsClass && !string.IsNullOrEmpty(slot.SubjectName)
                && now.TimeOfDay >= slot.Start && now.TimeOfDay < slot.End)
            {
                return now.Date + slot.Start;
            }
        }
        return null;
    }

    private DateTime? LookupCiClassStart()
    {
        try
        {
            var lessons = _serviceProvider.GetService<ILessonsService>();
            if (lessons is null) return null;
            if (lessons.CurrentState != ClassIsland.Shared.Enums.TimeState.OnClass) return null;

            var item = lessons.CurrentTimeLayoutItem;
            if (item is null || item.TimeType != 0 || item.StartTime <= TimeSpan.Zero) return null;

            return DateTime.Today + item.StartTime;
        }
        catch
        {
            return null;
        }
    }

    private void OnTimeStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var lessonsService = _serviceProvider.GetRequiredService<ILessonsService>();
                var state = lessonsService.CurrentState;
                var subjectName = lessonsService.CurrentSubject?.Name ?? "";

                if (state == ClassIsland.Shared.Enums.TimeState.OnClass)
                {
                    _currentClassName = subjectName;
                    _counter.SetBreak(false);
                    _counter.StartNewClass();

                    var subjectId = LookupCurrentClassSubjectId();
                    _classStartTime = LookupActualClassStart(subjectName, subjectId)
                                      ?? LookupCurrentClassStart()
                                      ?? LookupCiClassStart()
                                      ?? default;
                    _isInBreak = false;
                    UpdateNoisyDisplay();
                    UpdateRecording();
                }
                else if (state == ClassIsland.Shared.Enums.TimeState.Breaking)
                {
                    _counter.SetBreak(true);
                    _isInBreak = true;
                    UpdateNoisyDisplay();
                    UpdateRecording();
                }
            }
            catch { }
        });
    }
}

internal class TimeSlot
{
    public TimeSpan Start { get; set; }
    public TimeSpan End { get; set; }
    public bool IsClass { get; set; }
    public string? SubjectName { get; set; }

    public string? SubjectId { get; set; }
}
