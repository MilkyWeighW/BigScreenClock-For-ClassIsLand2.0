using System.Globalization;
using System.Text;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared.Enums;
using ClassIsland.Shared.Models.Profile;
using LargeScreenClockRevived.Models;
using Microsoft.Extensions.DependencyInjection;

namespace LargeScreenClockRevived.ViewModels;

public partial class FullScreenClockViewModel
{
    public const string WeekCoursesComponentId = "weekCourses";

    private static readonly CultureInfo ChineseCulture = CultureInfo.GetCultureInfo("zh-CN");

    private string _weekCoursesText = "";
    private DateTime _weekCoursesDate;
    private int _weekCoursesHiddenMask = -1;
    private int _weekCoursesRefreshCountdown;

    public string WeekCoursesText
    {
        get => _weekCoursesText;
        private set => SetProperty(ref _weekCoursesText, value);
    }

    private void RefreshWeekCourses(DateTime now, bool force = false)
    {
        var layout = _settings.GetComponentLayout(WeekCoursesComponentId);
        if (!force &&
            _weekCoursesDate == now.Date &&
            _weekCoursesHiddenMask == layout.CourseHiddenMask &&
            _weekCoursesRefreshCountdown > 0)
        {
            _weekCoursesRefreshCountdown--;
            return;
        }

        _weekCoursesDate = now.Date;
        _weekCoursesHiddenMask = layout.CourseHiddenMask;
        _weekCoursesRefreshCountdown = 15;
        try { WeekCoursesText = BuildWeekCoursesText(now, layout.CourseHiddenMask); }
        catch { WeekCoursesText = "暂无剩余课程"; }
    }

    private string BuildWeekCoursesText(DateTime now, int hiddenMask)
    {
        var today = now.Date;
        var daysUntilSunday = ((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7;
        if (daysUntilSunday <= 0) return "暂无剩余课程";

        var lessons = _serviceProvider.GetService<ILessonsService>();
        var profile = _serviceProvider.GetService<IProfileService>()?.Profile;
        if (lessons is null && profile is null) return "暂无剩余课程";

        var builder = new StringBuilder();
        for (var date = today.AddDays(1); date <= today.AddDays(daysUntilSunday); date = date.AddDays(1))
        {
            var plan = ResolveWeekPlan(lessons, profile, date);
            if (plan is null) continue;

            var lines = BuildWeekCourseDayLines(profile, plan, hiddenMask);
            if (lines.Count == 0) continue;

            if ((hiddenMask & 1) == 0)
                builder.AppendLine(date.ToString("M月d日 dddd", ChineseCulture));
            foreach (var line in lines) builder.AppendLine(line);
        }

        return builder.Length == 0 ? "暂无剩余课程" : builder.ToString().TrimEnd();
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

        ClassPlan? plan = null;
        if (lessons is not null)
        {
            try { plan = lessons.GetClassPlanByDate(date, out _); }
            catch { }
        }

        if (plan is not null) return plan;
        return profile is null ? null : FindPlanInGroup(profile, profile.SelectedClassPlanGroupId, date, lessons);
    }

    private static ClassPlan? FindPlanInGroup(
        Profile profile,
        Guid groupId,
        DateTime date,
        ILessonsService? lessons)
    {
        ClassPlan? fallback = null;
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
            fallback ??= plan;
        }

        return fallback;
    }

    private static bool MatchesWeekCycle(TimeRule rule, DateTime date, ILessonsService? lessons)
    {
        if (rule.WeekCountDiv <= 0) return true;
        if (lessons is null) return true;

        try
        {
            var positions = lessons.GetCyclePositionsByDate(date);
            if (positions is null || positions.Count == 0) return true;

            var total = Math.Max(1, rule.WeekCountDivTotal);
            foreach (var position in positions)
            {
                if (position == rule.WeekCountDiv) return true;
                if ((position - 1) % total + 1 == rule.WeekCountDiv) return true;
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    private static List<string> BuildWeekCourseDayLines(Profile? profile, ClassPlan plan, int hiddenMask)
    {
        var lines = new List<string>();
        var layout = plan.TimeLayout;
        if (layout is null && profile is not null &&
            profile.TimeLayouts.TryGetValue(plan.TimeLayoutId, out var found))
            layout = found;
        if (layout is null) return lines;

        var classes = plan.Classes;
        var subjects = profile?.Subjects;
        var classIndex = 0;
        foreach (var item in layout.Layouts)
        {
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

            var parts = new List<string>(3);
            if ((hiddenMask & 4) == 0) parts.Add($"第{period}节");
            if ((hiddenMask & 2) == 0)
                parts.Add($"{FormatTime(item.StartTime)}-{FormatTime(item.EndTime)}");
            if ((hiddenMask & 8) == 0) parts.Add(subject.Name);
            if (parts.Count > 0) lines.Add(string.Join("  ", parts));
        }

        return lines;
    }

    private static string FormatTime(TimeSpan value)
        => value.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
}
