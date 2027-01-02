using System.Diagnostics;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared.Enums;
using ClassIsland.Shared.Models.Profile;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public sealed class ClassIslandScheduleProvider : IScheduleProvider
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ICiSettingsProvider _settingsProvider;
    private readonly object _gate = new();

    private ILessonsService? _lessonsService;
    private bool _lessonsResolved;
    private IProfileService? _profileService;
    private bool _profileResolved;
    private EventHandler? _timeStateChanged;
    private bool _timeStateSubscribed;
    private bool _scheduleIssueLogged;

    public ClassIslandScheduleProvider(
        IServiceProvider serviceProvider,
        ICiSettingsProvider settingsProvider)
    {
        _serviceProvider = serviceProvider;
        _settingsProvider = settingsProvider;
    }

    public event EventHandler? TimeStateChanged
    {
        add
        {
            if (value is null) return;
            EnsureTimeStateSubscribed();
            lock (_gate) _timeStateChanged += value;
        }
        remove
        {
            if (value is null) return;
            lock (_gate) _timeStateChanged -= value;
        }
    }

    public async Task<ScheduleSnapshot?> ReadTodayAsync(
        DateTime date,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (TryReadTodayFromServices(date, out var servicesSnapshot))
        {
            var offsetSeconds = await ReadTimeOffsetSecondsAsync(cancellationToken).ConfigureAwait(false);
            return servicesSnapshot with { OffsetSeconds = offsetSeconds };
        }

        return await ReadTodayFromDiskAsync(date, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<WeekCourseDay>> ReadWeekAsync(
        DateTime today,
        int days = 7,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        days = Math.Clamp(days, 1, 7);

        var lessons = GetLessonsService();
        var profile = GetProfileService()?.Profile;
        if (lessons is not null || profile is not null)
            return BuildWeekFromServices(today, days, lessons, profile, cancellationToken);

        return await ReadWeekFromDiskAsync(today, days, cancellationToken).ConfigureAwait(false);
    }

    public ClassroomState GetCurrentState(
        DateTime now,
        LessonTimeline timeline,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var lessons = GetLessonsService();
        if (lessons is not null)
        {
            try
            {
                var state = lessons.CurrentState;
                if (state == TimeState.OnClass)
                {
                    var currentClass = timeline.FindCurrentClass(now);
                    var subjectName = lessons.CurrentSubject?.Name;
                    if (string.IsNullOrWhiteSpace(subjectName)) subjectName = currentClass?.SubjectName;

                    var subjectId = TryGetCurrentClassSubjectId(lessons) ?? currentClass?.SubjectId;
                    var classStart = timeline.LookupActualClassStart(now, subjectName, subjectId)
                                     ?? timeline.FindCurrentClassStart(now)
                                     ?? LookupCiClassStart(lessons, now);

                    return new ClassroomState(
                        true,
                        false,
                        string.IsNullOrWhiteSpace(subjectName) ? null : subjectName,
                        subjectId,
                        classStart);
                }

                if (state == TimeState.Breaking)
                    return new ClassroomState(false, true, null, null, null);

                return ClassroomState.Idle;
            }
            catch (Exception ex)
            {
                LogScheduleIssueOnce("读取 ClassIsland 当前课堂状态", ex);
            }
        }

        return timeline.ResolveClassroomState(now);
    }

    private bool TryReadTodayFromServices(DateTime date, out ScheduleSnapshot snapshot)
    {
        snapshot = default!;
        try
        {
            var lessons = GetLessonsService();
            if (lessons is null) return false;

            ClassPlan? plan = null;
            try { plan = lessons.GetClassPlanByDate(date, out _); }
            catch (Exception ex) { LogScheduleIssueOnce("按日期读取 ClassIsland 课表", ex); }
            plan ??= lessons.CurrentClassPlan;
            if (plan is null) return false;

            var profile = GetProfileService()?.Profile;
            if (profile is null) return false;
            if (!profile.TimeLayouts.TryGetValue(plan.TimeLayoutId, out var layout)) return false;

            var layoutItems = ResolveLayoutItems(layout);
            if (layoutItems.Count == 0) return false;

            var slots = new List<TimeSlot>(layoutItems.Count);
            var classes = plan.Classes;
            var classIndex = 0;
            foreach (var item in layoutItems)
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
                        if (profile.Subjects.TryGetValue(subjectGuid, out var subject))
                            subjectName = subject.Name;
                    }

                    classIndex++;
                }

                slots.Add(new TimeSlot(
                    item.StartTime,
                    item.EndTime,
                    item.TimeType == 0,
                    subjectName,
                    subjectId));
            }

            if (slots.Count == 0) return false;
            snapshot = new ScheduleSnapshot(slots);
            return true;
        }
        catch (Exception ex)
        {
            LogScheduleIssueOnce("读取 ClassIsland 服务课表", ex);
            return false;
        }
    }

    private async Task<ScheduleSnapshot?> ReadTodayFromDiskAsync(
        DateTime date,
        CancellationToken cancellationToken)
    {
        var settingsJson = await _settingsProvider.ReadRawSettingsJsonAsync(cancellationToken).ConfigureAwait(false);
        var (selectedProfile, offsetSeconds) = CiScheduleJsonParser.ParseSettingsMetadata(settingsJson);
        var profileJson = await _settingsProvider.ReadProfileJsonAsync(selectedProfile, cancellationToken)
            .ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(profileJson))
        {
            LogScheduleIssueOnce("在 Profiles 目录里找不到可用的档案文件");
            return null;
        }

        if (!CiScheduleJsonParser.TryParseToday(profileJson, date, out var slots))
        {
            LogScheduleIssueOnce("解析档案中的当天课表失败");
            return null;
        }

        return new ScheduleSnapshot(slots, offsetSeconds ?? 0);
    }

    private async Task<IReadOnlyList<WeekCourseDay>> ReadWeekFromDiskAsync(
        DateTime today,
        int days,
        CancellationToken cancellationToken)
    {
        var settingsJson = await _settingsProvider.ReadRawSettingsJsonAsync(cancellationToken).ConfigureAwait(false);
        var (selectedProfile, _) = CiScheduleJsonParser.ParseSettingsMetadata(settingsJson);
        var profileJson = await _settingsProvider.ReadProfileJsonAsync(selectedProfile, cancellationToken)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(profileJson)) return Array.Empty<WeekCourseDay>();

        cancellationToken.ThrowIfCancellationRequested();
        return CiScheduleJsonParser.ParseWeek(profileJson, today, days);
    }

    private async Task<int?> ReadTimeOffsetSecondsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var settingsJson = await _settingsProvider.ReadRawSettingsJsonAsync(cancellationToken).ConfigureAwait(false);
            return CiScheduleJsonParser.ParseSettingsMetadata(settingsJson).OffsetSeconds;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private IReadOnlyList<WeekCourseDay> BuildWeekFromServices(
        DateTime today,
        int dayCount,
        ILessonsService? lessons,
        Profile? profile,
        CancellationToken cancellationToken)
    {
        var days = new List<WeekCourseDay>();
        for (var offset = 1; offset <= dayCount; offset++)
        {
            var date = today.AddDays(offset);
            cancellationToken.ThrowIfCancellationRequested();
            var plan = ResolveWeekPlan(lessons, profile, date);
            if (plan is null) continue;

            var entries = BuildWeekCourseEntries(profile, plan);
            if (entries.Count > 0) days.Add(new WeekCourseDay(date, entries));
        }

        return days;
    }

    private static ClassPlan? ResolveWeekPlan(
        ILessonsService? lessons,
        Profile? profile,
        DateTime date)
    {
        if (profile is not null)
        {
            if (profile.IsTempClassPlanGroupEnabled &&
                profile.TempClassPlanGroupId is { } groupId &&
                profile.TempClassPlanGroupExpireTime > date)
            {
                var tempGroupPlan = FindPlanInGroup(profile, groupId, date, lessons);
                if (tempGroupPlan is not null) return tempGroupPlan;
                if (profile.TempClassPlanGroupType == TempClassPlanGroupType.Override) return null;
            }

            if (profile.TempClassPlanId is { } tempId &&
                profile.TempClassPlanSetupTime.Date == date &&
                profile.ClassPlans.TryGetValue(tempId, out var tempPlan))
                return tempPlan;

            if (profile.IsOverlayClassPlanEnabled &&
                profile.OverlayClassPlanId is { } overlayId &&
                profile.ClassPlans.TryGetValue(overlayId, out var overlayPlan) &&
                overlayPlan.OverlaySetupTime.Date == date)
                return overlayPlan;
        }

        if (lessons is not null)
        {
            try { return lessons.GetClassPlanByDate(date, out _); }
            catch { /* 课表服务按日期查询失败时,回退到下方按档案分组的计划查找 */ }
        }

        return profile is null ? null : FindPlanInGroup(profile, profile.SelectedClassPlanGroupId, date, lessons);
    }

    private static ClassPlan? FindPlanInGroup(
        Profile profile,
        Guid groupId,
        DateTime date,
        ILessonsService? lessons)
    {
        foreach (var plan in profile.ClassPlans.Values)
        {
            if (!plan.IsEnabled || plan.IsOverlay) continue;
            if (plan.AssociatedGroup != groupId &&
                !(plan.AssociatedGroup == Guid.Empty && groupId == profile.SelectedClassPlanGroupId))
                continue;

            var rule = plan.TimeRule;
            if (rule is null || rule.WeekDay != (int)date.DayOfWeek) continue;

            if (rule.WeekCountDiv <= 0) return plan;
            if (MatchesWeekCycle(rule, date, lessons)) return plan;
        }

        return null;
    }

    private static bool MatchesWeekCycle(TimeRule rule, DateTime date, ILessonsService? lessons)
    {
        if (rule.WeekCountDiv <= 0) return true;
        if (lessons is null) return true;

        try
        {
            var positions = lessons.GetCyclePositionsByDate(date);
            if (positions is null || positions.Count == 0) return true;

            // GetCyclePositionsByDate returns 1-based positions ordered from
            // a 2-week cycle upwards, so index 0 corresponds to a 2-week cycle.
            var cycleIndex = rule.WeekCountDivTotal - 2;
            if (cycleIndex < 0 || cycleIndex >= positions.Count) return true;
            return positions[cycleIndex] == rule.WeekCountDiv;
        }
        catch
        {
            return true;
        }
    }

    private static List<WeekCourseEntry> BuildWeekCourseEntries(Profile? profile, ClassPlan plan)
    {
        var entries = new List<WeekCourseEntry>();
        var layout = plan.TimeLayout;
        if (layout is null && profile is not null &&
            profile.TimeLayouts.TryGetValue(plan.TimeLayoutId, out var found))
            layout = found;
        if (layout is null) return entries;

        var layoutItems = ResolveLayoutItems(layout);
        var classes = plan.Classes;
        var subjects = profile?.Subjects;
        var classIndex = 0;
        var dividerPending = false;
        foreach (var item in layoutItems)
        {
            if (item.TimeType == 2)
            {
                if (entries.Count > 0) dividerPending = true;
                continue;
            }

            if (item.TimeType != 0) continue;

            var period = classIndex + 1;
            var info = classIndex < classes.Count ? classes[classIndex] : null;
            classIndex++;

            if (item.IsHideDefault || (info is not null && !info.IsEnabled)) continue;

            var subjectId = info is not null && info.SubjectId != Guid.Empty
                ? info.SubjectId
                : item.DefaultClassId;
            if (subjectId == Guid.Empty || subjects is null ||
                !subjects.TryGetValue(subjectId, out var subject) ||
                string.IsNullOrWhiteSpace(subject.Name))
                continue;

            entries.Add(new WeekCourseEntry(period, item.StartTime, item.EndTime, subject.Name, dividerPending));
            dividerPending = false;
        }

        return entries;
    }

    private static IReadOnlyList<TimeLayoutItem> ResolveLayoutItems(TimeLayout layout)
        => layout.Layouts;

    private static string? TryGetCurrentClassSubjectId(ILessonsService lessons)
    {
        if (lessons.CurrentState != TimeState.OnClass) return null;
        if (lessons.CurrentClassPlan is not { } plan) return null;

        var current = lessons.CurrentTimeLayoutItem;
        if (current is null) return null;

        foreach (var info in plan.Classes)
        {
            if (info.SubjectId == Guid.Empty) continue;

            var item = info.CurrentTimeLayoutItem;
            if (item is null) continue;

            var same = ReferenceEquals(item, current)
                       || (item.StartTime == current.StartTime && item.EndTime == current.EndTime);
            if (same) return info.SubjectId.ToString();
        }

        return null;
    }

    private static DateTime? LookupCiClassStart(ILessonsService lessons, DateTime now)
    {
        if (lessons.CurrentState != TimeState.OnClass) return null;

        var item = lessons.CurrentTimeLayoutItem;
        if (item is null || item.TimeType != 0 || item.StartTime <= TimeSpan.Zero) return null;
        return now.Date + item.StartTime;
    }

    private ILessonsService? GetLessonsService()
    {
        if (_lessonsResolved) return _lessonsService;

        lock (_gate)
        {
            if (_lessonsResolved) return _lessonsService;
            try { _lessonsService = _serviceProvider.GetService(typeof(ILessonsService)) as ILessonsService; }
            catch { _lessonsService = null; }
            _lessonsResolved = true;
            return _lessonsService;
        }
    }

    private IProfileService? GetProfileService()
    {
        if (_profileResolved) return _profileService;

        lock (_gate)
        {
            if (_profileResolved) return _profileService;
            try { _profileService = _serviceProvider.GetService(typeof(IProfileService)) as IProfileService; }
            catch { _profileService = null; }
            _profileResolved = true;
            return _profileService;
        }
    }

    private void EnsureTimeStateSubscribed()
    {
        if (_timeStateSubscribed) return;
        var lessons = GetLessonsService();
        if (lessons is null) return;

        lock (_gate)
        {
            if (_timeStateSubscribed) return;
            try
            {
                lessons.CurrentTimeStateChanged -= OnLessonsTimeStateChanged;
                lessons.CurrentTimeStateChanged += OnLessonsTimeStateChanged;
                _timeStateSubscribed = true;
            }
            catch (Exception ex)
            {
                LogScheduleIssueOnce("订阅 ClassIsland 课堂状态事件", ex);
            }
        }
    }

    private void OnLessonsTimeStateChanged(object? sender, EventArgs e)
    {
        EventHandler? handler;
        lock (_gate) handler = _timeStateChanged;
        try { handler?.Invoke(this, e); }
        catch (Exception ex) { Debug.WriteLine($"[ClassIslandScheduleProvider] 转发课堂状态事件失败：{ex.Message}"); }
    }

    private void LogScheduleIssueOnce(string step, Exception? exception = null)
    {
        if (_scheduleIssueLogged) return;
        lock (_gate)
        {
            if (_scheduleIssueLogged) return;
            _scheduleIssueLogged = true;
        }

        Debug.WriteLine(exception is null
            ? $"[ClassIslandScheduleProvider] 课表解析失败：{step}"
            : $"[ClassIslandScheduleProvider] 课表解析失败（{step}）：{exception}");
    }
}
