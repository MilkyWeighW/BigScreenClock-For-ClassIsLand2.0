using System.Threading.Tasks;
using ClassIsland.Core.Abstractions.Automation;
using ClassIsland.Core.Attributes;
using LargeScreenClockRevived.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace LargeScreenClockRevived.Services;

[ActionInfo("com.largescreenclockrevived.openclock", "打开时钟", "\uE8D1", true, "大屏时钟")]
public sealed class OpenClockAction : ActionBase
{
    protected override Task OnInvoke()
    {
        var task = base.OnInvoke();
        Plugin.ServiceProvider?.GetRequiredService<FullScreenClockViewModel>().Show();
        return task;
    }
}

[ActionInfo("com.largescreenclockrevived.closeclock", "关闭时钟", "\uE8E6", true, "大屏时钟")]
public sealed class CloseClockAction : ActionBase
{
    protected override Task OnInvoke()
    {
        var task = base.OnInvoke();
        Plugin.ServiceProvider?.GetRequiredService<FullScreenClockViewModel>().Hide();
        return task;
    }
}
