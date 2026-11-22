// =============================================================================
// FullScreenClockViewModel（partial）— 课表加载、课程定位与打铃时间
// 职责：取得当天课表（优先 CI 档案/课程服务，拿不到再读 Profiles/*.json）、
// 当前/下一节课程信息与进度、打铃时间换算，以及 CI 上课状态事件的处理（含噪音计数器的换课重置）。
// 本类按职责拆成 6 个 partial 文件（同一 namespace，均声明 partial class + INotifyPropertyChanged）：
//   FullScreenClockViewModel.cs                   核心：字段、构造、基础属性、设置变更、主题与外观
//   FullScreenClockViewModel.Lifecycle.cs         窗口生命周期、定时器与每秒刷新循环
//   FullScreenClockViewModel.Course.cs            课表加载、课程定位与打铃时间
//   FullScreenClockViewModel.Noise.cs             噪音统计、音量条、计数片段与「正在记录」
//   FullScreenClockViewModel.Reminders.cs         提醒面板、天气/预警数据、地震提醒
//   FullScreenClockViewModel.ReminderLayout.cs    提醒首行合并布局与颜文字副标题
// 成员只是原样搬移（未改逻辑/可见性/命名），每个字段/成员只在一处声明。
// =============================================================================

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

    /// <summary>当前时段进行进度（0~100）。上课=本课进度，课间=当前休息进度。</summary>
    public double CourseProgress
    {
        get => _courseProgress;
        set => SetProperty(ref _courseProgress, value);
    }

    private bool _showCourseProgress;

    /// <summary>是否显示进度条（当前存在时段槽时显示，放学/无课隐藏）。</summary>
    public bool ShowCourseProgress
    {
        get => _showCourseProgress;
        set => SetProperty(ref _showCourseProgress, value);
    }

    /// <summary>底部居中的课程信息字号（设置项，改完进大屏时钟时生效）。</summary>
    public int CourseInfoFontSize
    {
        get => _courseInfoFontSize;
        set { _courseInfoFontSize = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 同步加载当天课表。只给「马上要显示」的时刻用（打开大屏 / 从最小化恢复）：
    /// 这两个场景本来就在做窗口动画，顺手同步读一次磁盘不会有可感知的影响，
    /// 而异步加载会让第一帧的课程信息空着。
    /// 日期在这里一次记下：进入即置，失败也置（课表读失败时免得每秒重试风暴）。
    /// </summary>
    private void LoadTodaySchedule()
    {
        _scheduleDate = DateTime.Today;
        _todaySlots.Clear();
        // 先问 CI 的课程/档案服务：它已经处理好档案群、预定课表、临时层这些规则；
        // 拿不到（服务没注册 / 课表还没加载）再回退到直接读磁盘 JSON。
        if ((TryReadScheduleFromServices() ?? ReadScheduleFromDisk()) is not { } data) return;
        _todaySlots.AddRange(data.Slots);
        _timeOffsetSeconds = data.OffsetSeconds;
    }

    /// <summary>
    /// 跨午夜异步重载课表。解析要读 CI 的 Settings.json 与 Profiles 里的 JSON，
    /// 属于磁盘 IO——每秒刷新循环里直接在 UI 线程上做会让换天那一秒卡一下（1.4 把重读挪去线程池）。
    /// 旧课表先留着，新数据到了再整体替换，避免换天瞬间课程信息闪空。
    /// </summary>
    private async void ReloadTodayScheduleAsync()
    {
        if (_loadingSchedule) return;
        _loadingSchedule = true;
        // 先记账：读失败也不每秒重试（与同步版同样的策略）
        _scheduleDate = DateTime.Today;
        try
        {
            var data = await Task.Run(ReadScheduleFromDisk);
            // JSON 读不到（档案被锁 / 结构不认识）时补问一次 CI 服务：
            // await 之后已经回到 UI 线程，这里再碰 CI 的档案对象是安全的。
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

    /// <summary>
    /// 走 CI 的 DI 服务取当天课表：
    /// 课表用 <see cref="ILessonsService"/>（GetClassPlanByDate 会把档案群 / 预定 / 多周轮换算好），
    /// 时间表和科目用 <see cref="IProfileService"/> 当前档案里已解析好的模型。
    /// 这条路径不碰磁盘 JSON，也不会因为档案 JSON 的字段写法变化而失效；拿不到才回退 <see cref="ReadScheduleFromDisk"/>。
    /// </summary>
    private (List<TimeSlot> Slots, int OffsetSeconds)? TryReadScheduleFromServices()
    {
        try
        {
            var lessons = _serviceProvider.GetService<ILessonsService>();
            if (lessons is null) return null;

            ClassPlan? plan = null;
            try
            {
                // 让 CI 按日期算当天的课表（含课表群 / 预定 / 多周轮换）
                plan = lessons.GetClassPlanByDate(NowVirtual.Date, out _);
            }
            catch
            {
                // CI 版本差异 / 档案还没加载：退回它当前加载的那张课表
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
                    // CI 按「第几个上课时间点」对齐 Classes；ClassInfo 没填科目时退回时间点自带的默认科目。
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
            // 打铃偏移 CI 没有公开接口，只能读 Settings.json；读不到就沿用当前值。
            return (slots, ReadCiTimeOffsetSeconds() ?? _timeOffsetSeconds);
        }
        catch
        {
            // 服务形状不符 / 档案正在被 CI 修改：静默回退 JSON，不在这里刷日志
            return null;
        }
    }

    /// <summary>
    /// 直接解析 CI 档案（兜底路径）：数据根 → Settings.json（SelectedProfile / TimeOffsetSeconds）
    /// → Profiles/&lt;profile&gt; 的 TimeLayouts / ClassPlans / Subjects。
    /// 返回 null 表示读不到（文件缺失/结构不认识），调用方保持原课表不动。
    /// 纯函数式：只读磁盘、不碰实例状态，因此可以整体丢给线程池。
    ///
    /// 这里刻意写成「一个字段对不上也尽量往下走」：CI 不同版本 / 导入导出过的档案在大小写、
    /// TimeLayouts 是字典还是数组、ClassPlan 用 TimeLayoutId 还是内嵌 TimeLayout、
    /// 时间用 StartTime 的 TimeSpan 字符串还是 StartSecond 的秒数上都有差异；
    /// 旧实现任何一处 TryGetProperty 落空就整份丢弃，用户看到的是「课程和进度条全没了」。
    /// </summary>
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

            // ---- Settings.json：档案文件名 + 时间偏移 ----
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
                    // CI 2.1 的 TimeOffsetSeconds 是 double（旧版是 int）：统一按 double 读再取整，
                    // 否则带小数的偏移会抛 InvalidOperationException，把整份课表一起丢掉。
                    if (TryGetProperty(settingsRoot, "TimeOffsetSeconds", out var offsetElement) && TryReadDouble(offsetElement, out var offsetValue))
                        offsetSeconds = (int)Math.Round(offsetValue);
                }
                catch (Exception ex)
                {
                    // 设置读不出来不致命：档案还能按 Profiles 目录里唯一/最新的兜底
                    LogScheduleIssueOnce("读取 CI Settings.json", ex);
                }
            }

            // ---- 档案文件：SelectedProfile 缺失/过期时按目录兜底 ----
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
            // 科目表缺失只影响课名显示，不整体失败
            TryGetProperty(profileRoot, "Subjects", out var subjects);

            if (!TryFindTodayPlan(classPlans, (int)DateTime.Now.DayOfWeek, out var plan))
            {
                LogScheduleIssueOnce("档案里没有匹配今天（含兜底）的课表");
                return null;
            }

            // ---- 时间表：ClassPlan.TimeLayoutId 引用外层字典，或直接内嵌 TimeLayout 对象 ----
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

            // ---- 逐段生成时段槽：TimeType 0=上课，其余=课间/分割线/行动 ----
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

                // 老档案只有 StartSecond/EndSecond（秒数），新档案是 StartTime/EndTime 的 TimeSpan 字符串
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

                    // 老档案常把科目放在时间点的 DefaultClassId 上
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

    // ===== 课表解析的兼容工具（只服务上面的兜底路径） =====

    private static readonly string[] StartTimeNames = { "StartTime", "StartSecond", "Start" };
    private static readonly string[] EndTimeNames = { "EndTime", "EndSecond", "End" };

    private static readonly object ScheduleLogGate = new();
    private static bool _scheduleIssueLogged;

    /// <summary>
    /// 课表解析失败的一次性 Debug 日志。这条路径会被打开/恢复/跨天重载反复调用，
    /// 真出问题时逐次打日志会刷屏（也可能反过来拖慢 UI），同一进程只记第一条原因。
    /// </summary>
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

    /// <summary>
    /// 找 CI 数据根目录（Settings.json 与 Profiles/ 所在的那一级）。
    /// CI 2.1 的插件配置目录是 &lt;数据根&gt;/Config/Plugins/&lt;id&gt;，往上三级正好是数据根；
    /// 这里从上一级开始往上找「有 Profiles 目录 / 有 CI 形状的 Settings.json」的祖先，
    /// 顺带兼容老版本 CI 与以后可能再挪位置的目录布局。
    /// 注意不能从插件配置目录本身开始找：那里也有一个 Settings.json，是**本插件**自己的配置。
    /// </summary>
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

            // 兜底：按 CI 2.1 的固定层级（数据根/Config/Plugins/插件id）往上三级
            return Path.GetFullPath(Path.Combine(start, "..", "..", ".."));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>这份 Settings.json 像不像 CI 的设置：靠 CI 才有的字段判断，避免误认插件自己的配置。</summary>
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

    /// <summary>CI Settings.json：2.1 在数据根下，个别版本/以后可能挪进 Config/。</summary>
    private static string? FindCiSettingsFile(string root)
    {
        var direct = Path.Combine(root, "Settings.json");
        if (File.Exists(direct)) return direct;
        var underConfig = Path.Combine(root, "Config", "Settings.json");
        return File.Exists(underConfig) ? underConfig : null;
    }

    /// <summary>
    /// 选档案文件：优先 Settings.json 里的 SelectedProfile；缺失/过期时按 Profiles 目录兜底
    /// （只有一个就用它，多个优先 Default.json，再退到最近修改的那个）。
    /// </summary>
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

    /// <summary>
    /// 找当天课表：优先按 TimeRule.WeekDay 匹配；星期对不上（多周轮换 / 手工改过档案）时
    /// 用 CI 标了 IsActivated 的那张，再退到唯一启用的一张。
    /// 临时层（IsOverlay）不是正常课表，跳过——它由 CI 的 GetClassPlanByDate 负责（DI 路径）。
    /// </summary>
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

    /// <summary>
    /// 在 TimeLayouts 里找指定 Id 的时间表。
    /// 兼容三种形状：字典（键为 Guid 字符串，大小写/格式可能有差异）、数组（元素带 Id/Guid/Key）、
    /// 以及「整个档案只有一份时间表」的极简档案。
    /// </summary>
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

    /// <summary>按科目 Id 查课名（字典键可能是任意大小写/格式的 Guid，也兼容数组形状）。</summary>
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

            // 科目表只有一份时也兜底（导入/生成的最小档案常见）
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

    /// <summary>把「字典或数组」统一成 (键, 值) 序列：两种形状都按同一套逻辑处理。</summary>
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

    /// <summary>
    /// 大小写不敏感地取属性。CI 用 System.Text.Json 按 PascalCase 写档案，但导入导出的档案、
    /// 手工改过的 JSON、以及以后可能的命名策略变化都可能换写法；解析不能一碰就整体失败。
    /// </summary>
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

    /// <summary>
    /// 读一个时间点的开始/结束时间。字段名按「新写法 → 老写法 → 简写」依次尝试，
    /// EndSecond/StartSecond 这类字段按「一天中的秒数」解释（纯数字字符串不能交给 TimeSpan.Parse，
    /// 那会把它当成天数，"28800" 会变成 28800 天）。
    /// </summary>
    private static bool TryReadSlotTime(JsonElement item, bool isStart, out TimeSpan time)
    {
        var names = isStart ? StartTimeNames : EndTimeNames;
        foreach (var name in names)
        {
            if (!TryGetProperty(item, name, out var element)) continue;
            if (TryReadTimeValue(element, name.EndsWith("Second", StringComparison.OrdinalIgnoreCase), out time)) return true;
        }

        // 分割线/行动类时间点只有开始时间：结束时间照抄开始时间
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
                // TimeSpan 在 CI 里一定写成字符串，数字只可能是秒数
                time = TimeSpan.FromSeconds(number);
                return true;
            default:
                return false;
        }
    }

    /// <summary>只读 CI Settings.json 里的时间偏移（打铃换算用），读不到返回 null。</summary>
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
            // 上课中：显示当前课程（含实际打铃时间，如有偏移）
            CourseInfoText = $"当前课程为 {current.SubjectName}   {current.Start:hh\\:mm} — {current.End:hh\\:mm}{FormatBellTime(current)}";
        }
        else if (_isInBreak && nextClass != null)
        {
            // 课间：显示下节课程
            CourseInfoText = $"下节课程为 {nextClass.SubjectName}   {nextClass.Start:hh\\:mm} — {nextClass.End:hh\\:mm}{FormatBellTime(nextClass)}";
        }
        else
        {
            CourseInfoText = "";
        }

        // 进度条：上课槽或课间槽都显示「当前时间状态」的进行进度。
        // time 与课程定位是同一时刻（NowVirtual），current 是同一时段槽 → 时间显示与进度天然一致。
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

    /// <summary>
    /// 把课表时间换算成实际打铃时间（北京真实时间）的说明文字。
    /// 实际打铃时间 = 课表时间 - TimeOffsetSeconds。无偏移或用户关掉该子项时返回空串。
    /// </summary>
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
            // 幂等订阅：先退订再订阅，避免 Show/Hide 多次叠加（P0 修复）
            lessonsService.CurrentTimeStateChanged -= OnTimeStateChanged;
            lessonsService.CurrentTimeStateChanged += OnTimeStateChanged;
            // 立即检查当前状态（用户可能在打开时钟时已经在上课）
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

    /// <summary>
    /// 从课表里查出当前课程的开始时间（用 CI 虚拟时间定位，与实际打铃对齐）。
    /// 传了科目 Id 就按 Id 匹配（同名不同绑定的课才分得开），否则按名字匹配。
    /// 如果课表没加载或找不到，返回 null，调用方降级使用虚拟时间。
    /// </summary>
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

    /// <summary>课表里当前正在上的那节课的科目 Id（没有则 null）。</summary>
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

    /// <summary>
    /// 从课表里查出「当前正在上的那节课」的实际开始时间（用 CI 虚拟时间定位，与实际打铃对齐）。
    /// 大屏可能在上课中途才打开，此时 CI 的时段事件不会重发，保护期起点不能从打开那一刻重新算；
    /// 用这个把起点纠正回课表里真正的上课时刻。
    /// 课表没加载 / 当前不在上课时段时返回 null，调用方再退回 CI 事件给过的开始时间。
    /// </summary>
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

    /// <summary>
    /// 直接从 ClassIsland 的课程服务取「当前这节课」的开始时间。
    /// 不依赖插件自己解析的 Profile JSON：大屏在上课中途才打开、或者课表文件结构变化导致
    /// 自解析失败时，这条路径仍然拿得到准确的开始时刻，保护期就不会从打开大屏那一刻重算。
    /// </summary>
    private DateTime? LookupCiClassStart()
    {
        try
        {
            var lessons = _serviceProvider.GetService<ILessonsService>();
            if (lessons is null) return null;
            if (lessons.CurrentState != ClassIsland.Shared.Enums.TimeState.OnClass) return null;

            var item = lessons.CurrentTimeLayoutItem;
            if (item is null || item.TimeType != 0 || item.StartTime <= TimeSpan.Zero) return null;

            // 课表里的时间点用「虚拟时间轴」表示，偏移由 CI 统一处理；
            // 这里要和 NowVirtual 对比，所以两侧都不动偏移，偏移量自然抵消。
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
                    // 起点优先级：课表里按科目匹配 → 课表里当前的课 → CI 当前时间点。
                    // 全都拿不到就留 default（保护期按「没有依据就不保护」处理），绝不退回 NowVirtual，
                    // 否则等于从「打开大屏」那一刻开始算，正是用户反馈的 bug。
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
    /// <summary>科目 Id（CI 课表 Subjects 字典的键），用于区分同名不同绑定的课。</summary>
    public string? SubjectId { get; set; }
}
