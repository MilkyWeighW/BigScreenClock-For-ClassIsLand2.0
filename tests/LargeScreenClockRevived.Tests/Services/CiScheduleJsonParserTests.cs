using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class CiScheduleJsonParserTests
{
    private static readonly DateTime Monday = new(2026, 9, 7);

    private const string Profile = """
        {
          "TimeLayouts": {
            "layout": {
              "Layouts": [
                { "StartTime": "08:00:00", "EndTime": "08:45:00", "TimeType": 0, "DefaultClassId": "chinese" },
                { "StartTime": "08:45:00", "EndTime": "09:00:00", "TimeType": 2 },
                { "StartTime": "09:00:00", "EndTime": "09:45:00", "TimeType": 0, "DefaultClassId": "math" }
              ]
            }
          },
          "ClassPlans": {
            "tuesday": {
              "TimeLayoutId": "layout",
              "TimeRule": { "WeekDay": 2 }
            }
          },
          "Subjects": {
            "chinese": { "Name": "语" },
            "math": { "Name": "数" }
          }
        }
        """;

    [Fact]
    public void ParseWeekMarksDividerBoundaries()
    {
        var days = CiScheduleJsonParser.ParseWeek(Profile, Monday, 7);

        var day = Assert.Single(days);
        Assert.Equal(new[] { "语", "数" }, day.Courses.Select(c => c.SubjectName));
        Assert.False(day.Courses[0].BreakBefore);
        Assert.True(day.Courses[1].BreakBefore);
    }

    [Fact]
    public void ParseWeekHonorsRequestedDayCountIncludingNextWeek()
    {
        var oneWeek = CiScheduleJsonParser.ParseWeek(Profile, Monday, 7);
        var nineDays = CiScheduleJsonParser.ParseWeek(Profile, Monday, 9);

        Assert.Single(oneWeek);
        Assert.Equal(2, nineDays.Count);
        Assert.Equal(Monday.AddDays(1), nineDays[0].Date);
        Assert.Equal(Monday.AddDays(8), nineDays[1].Date);
    }
}
