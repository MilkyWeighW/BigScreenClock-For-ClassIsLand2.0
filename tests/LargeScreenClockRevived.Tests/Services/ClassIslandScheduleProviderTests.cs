using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class ClassIslandScheduleProviderTests
{
    private const string LayoutId = "11111111-1111-1111-1111-111111111111";
    private const string MathId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    private const string ChineseId = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb";
    private const string PhysicsId = "cccccccc-cccc-cccc-cccc-cccccccccccc";
    private static readonly DateTime Monday = new(2025, 1, 6, 0, 0, 0, DateTimeKind.Local);

    [Fact]
    public async Task ReadTodayParsesDictionaryLayoutAndSettingsOffset()
    {
        const string settings = """
            { "SelectedProfile": "class-a.json", "TimeOffsetSeconds": 30.4 }
            """;
        const string profile = """
            {
              "TimeLayouts": {
                "11111111-1111-1111-1111-111111111111": {
                  "Layouts": [
                    { "StartTime": "08:00:00", "EndTime": "08:45:00", "TimeType": 0 },
                    { "StartTime": "08:45:00", "EndTime": "09:00:00", "TimeType": 1 },
                    {
                      "StartTime": "09:00:00",
                      "EndTime": "09:45:00",
                      "TimeType": 0,
                      "DefaultClassId": "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
                    }
                  ]
                }
              },
              "ClassPlans": {
                "monday": {
                  "IsEnabled": true,
                  "TimeLayoutId": "11111111-1111-1111-1111-111111111111",
                  "TimeRule": { "WeekDay": 1 },
                  "Classes": [ { "SubjectId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa" } ]
                }
              },
              "Subjects": {
                "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa": { "Name": "数学" },
                "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb": { "Name": "语文" }
              }
            }
            """;
        var settingsProvider = new StubSettingsProvider(settings, profile);
        var provider = new ClassIslandScheduleProvider(new EmptyServiceProvider(), settingsProvider);

        var snapshot = await provider.ReadTodayAsync(Monday);

        Assert.NotNull(snapshot);
        Assert.Equal("class-a.json", settingsProvider.LastSelectedProfile);
        Assert.Equal(30, snapshot!.OffsetSeconds);
        Assert.Equal(3, snapshot.Slots.Count);
        Assert.Equal(TimeSpan.FromHours(8), snapshot.Slots[0].Start);
        Assert.Equal("数学", snapshot.Slots[0].SubjectName);
        Assert.Equal(MathId, snapshot.Slots[0].SubjectId);
        Assert.False(snapshot.Slots[1].IsClass);
        Assert.Equal("语文", snapshot.Slots[2].SubjectName);
        Assert.Equal(ChineseId, snapshot.Slots[2].SubjectId);
    }

    [Fact]
    public async Task ReadTodayParsesInlineItemsAndSecondValues()
    {
        const string settings = "{}";
        const string profile = """
            {
              "TimeLayouts": {},
              "ClassPlans": [
                {
                  "IsEnabled": true,
                  "IsActivated": true,
                  "TimeLayout": {
                    "Items": [
                      {
                        "StartSecond": 28800,
                        "EndSecond": "31500",
                        "TimeType": 0,
                        "DefaultClassId": "cccccccc-cccc-cccc-cccc-cccccccccccc"
                      }
                    ]
                  }
                }
              ],
              "Subjects": [
                { "Id": "cccccccc-cccc-cccc-cccc-cccccccccccc", "Name": "物理" }
              ]
            }
            """;
        var provider = new ClassIslandScheduleProvider(
            new EmptyServiceProvider(),
            new StubSettingsProvider(settings, profile));

        var snapshot = await provider.ReadTodayAsync(Monday);

        var slot = Assert.Single(snapshot!.Slots);
        Assert.Equal(TimeSpan.FromHours(8), slot.Start);
        Assert.Equal(TimeSpan.FromHours(8.75), slot.End);
        Assert.Equal("物理", slot.SubjectName);
        Assert.Equal(PhysicsId, slot.SubjectId);
        Assert.Equal(0, snapshot.OffsetSeconds);
    }

    [Fact]
    public async Task CorruptSettingsStillAllowsProfileFallback()
    {
        const string profile = """
            {
              "TimeLayouts": {
                "11111111-1111-1111-1111-111111111111": {
                  "Layouts": [
                    {
                      "StartTime": "08:00:00",
                      "EndTime": "08:45:00",
                      "TimeType": 0,
                      "DefaultClassId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
                    }
                  ]
                }
              },
              "ClassPlans": {
                "monday": {
                  "TimeRule": { "WeekDay": 1 },
                  "TimeLayoutId": "11111111-1111-1111-1111-111111111111"
                }
              },
              "Subjects": {
                "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa": { "Name": "数学" }
              }
            }
            """;
        var provider = new ClassIslandScheduleProvider(
            new EmptyServiceProvider(),
            new StubSettingsProvider("{", profile));

        var snapshot = await provider.ReadTodayAsync(Monday);

        Assert.NotNull(snapshot);
        Assert.Equal("数学", Assert.Single(snapshot!.Slots).SubjectName);
        Assert.Equal(0, snapshot.OffsetSeconds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"TimeLayouts\":{},\"ClassPlans\":{}}")]
    public async Task ReadTodayReturnsNullForEmptyOrCorruptSchedule(string profile)
    {
        var provider = new ClassIslandScheduleProvider(
            new EmptyServiceProvider(),
            new StubSettingsProvider("{}", profile));

        Assert.Null(await provider.ReadTodayAsync(Monday));
    }

    [Fact]
    public async Task ReadTodayHonorsCancellation()
    {
        var provider = new ClassIslandScheduleProvider(
            new EmptyServiceProvider(),
            new StubSettingsProvider("{}", "{}"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.ReadTodayAsync(Monday, cts.Token));
    }

    [Fact]
    public async Task ReadWeekReturnsRemainingDaysAndFiltersHiddenClasses()
    {
        const string profile = """
            {
              "TimeLayouts": {
                "11111111-1111-1111-1111-111111111111": {
                  "Layouts": [
                    {
                      "StartTime": "08:00:00",
                      "EndTime": "08:45:00",
                      "TimeType": 0,
                      "DefaultClassId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
                    },
                    {
                      "StartTime": "08:45:00",
                      "EndTime": "09:00:00",
                      "TimeType": 0,
                      "IsHideDefault": true,
                      "DefaultClassId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
                    },
                    {
                      "StartTime": "09:00:00",
                      "EndTime": "09:45:00",
                      "TimeType": 0,
                      "DefaultClassId": "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
                    }
                  ]
                }
              },
              "ClassPlans": {
                "tuesday": {
                  "TimeLayoutId": "11111111-1111-1111-1111-111111111111",
                  "TimeRule": { "WeekDay": 2 }
                },
                "wednesday": {
                  "TimeLayoutId": "11111111-1111-1111-1111-111111111111",
                  "TimeRule": { "WeekDay": 3 }
                }
              },
              "Subjects": {
                "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa": { "Name": "数学" },
                "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb": { "Name": "语文" }
              }
            }
            """;
        var provider = new ClassIslandScheduleProvider(
            new EmptyServiceProvider(),
            new StubSettingsProvider("{}", profile));

        var days = await provider.ReadWeekAsync(Monday);

        Assert.Equal(2, days.Count);
        Assert.Equal(Monday.AddDays(1), days[0].Date);
        Assert.Equal(Monday.AddDays(2), days[1].Date);
        Assert.Equal(new[] { 1, 3 }, days[0].Courses.Select(c => c.Period));
        Assert.Equal(new[] { "数学", "语文" }, days[0].Courses.Select(c => c.SubjectName));
        Assert.Equal(TimeSpan.FromHours(9), days[0].Courses[1].Start);
    }

    [Fact]
    public async Task ReadWeekOnSundayReadsFollowingDaysAcrossWeek()
    {
        var settingsProvider = new StubSettingsProvider(null, null);
        var provider = new ClassIslandScheduleProvider(new EmptyServiceProvider(), settingsProvider);

        var days = await provider.ReadWeekAsync(Monday.AddDays(6), 7);

        Assert.Empty(days);
        Assert.Equal(1, settingsProvider.RawCalls);
        Assert.Equal(1, settingsProvider.ProfileCalls);
    }

    [Fact]
    public async Task ReadWeekHonorsCancellation()
    {
        var provider = new ClassIslandScheduleProvider(
            new EmptyServiceProvider(),
            new StubSettingsProvider("{}", "{}"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.ReadWeekAsync(Monday, cancellationToken: cts.Token));
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class StubSettingsProvider : ICiSettingsProvider
    {
        private readonly string? _settingsJson;
        private readonly string? _profileJson;

        public StubSettingsProvider(string? settingsJson, string? profileJson)
        {
            _settingsJson = settingsJson;
            _profileJson = profileJson;
        }

        public int RawCalls { get; private set; }
        public int ProfileCalls { get; private set; }
        public string? LastSelectedProfile { get; private set; }

        public Task<string?> ReadRawSettingsJsonAsync(CancellationToken cancellationToken = default)
        {
            RawCalls++;
            return Task.FromResult(_settingsJson);
        }

        public Task<string?> ReadProfileJsonAsync(string? selectedProfile, CancellationToken cancellationToken = default)
        {
            ProfileCalls++;
            LastSelectedProfile = selectedProfile;
            return Task.FromResult(_profileJson);
        }

        public Task<string?> ReadMainWindowFontAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);
    }
}
