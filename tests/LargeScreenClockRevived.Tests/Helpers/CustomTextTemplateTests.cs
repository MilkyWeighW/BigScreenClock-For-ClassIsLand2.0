using LargeScreenClockRevived.Helpers;
using Xunit;

namespace LargeScreenClockRevived.Tests.Helpers;

public sealed class CustomTextTemplateTests
{
    private static readonly DateTime Now = new(2026, 9, 1, 8, 15, 30);

    [Fact]
    public void RendersHitokotoTextAndSourceSeparately()
    {
        var text = CustomTextTemplate.Render(
            "{hitokoto}\n—— {hitokoto_from}",
            Now,
            null,
            null,
            null,
            null,
            "学而时习之",
            "论语");

        Assert.Equal("学而时习之\n—— 论语", text);
    }

    [Fact]
    public void MissingHitokotoRendersEmptyInsteadOfLiteralToken()
    {
        var text = CustomTextTemplate.Render("{hitokoto}|{hitokoto_from}", Now, null, null, null, null);

        Assert.Equal("|", text);
    }

    [Fact]
    public void ExistingVariablesStillWork()
    {
        var text = CustomTextTemplate.Render(
            "{date} {time} {weekday} {course} {next}",
            Now,
            "物理",
            "高三1班",
            "英语",
            "");

        Assert.Equal("2026年9月1日 08:15:30 星期二 高三1班 英语", text);
    }
}
