using System.Threading.Tasks;
using ClassIsland.Core.Abstractions.Automation;
using ClassIsland.Core.Attributes;

namespace LargeScreenClockRevived.Services;

[ActionInfo("com.largescreenclockrevived.openclock", "打开时钟", "\uE8D1", true, "大屏时钟")]
public sealed class OpenClockAction : ActionBase
{
    private readonly ClockSessionController _controller;

    public OpenClockAction(ClockSessionController controller) => _controller = controller;

    protected override Task OnInvoke()
    {
        var task = base.OnInvoke();
        _controller.Show();
        return task;
    }
}

[ActionInfo("com.largescreenclockrevived.closeclock", "关闭时钟", "\uE8E6", true, "大屏时钟")]
public sealed class CloseClockAction : ActionBase
{
    private readonly ClockSessionController _controller;

    public CloseClockAction(ClockSessionController controller) => _controller = controller;

    protected override Task OnInvoke()
    {
        var task = base.OnInvoke();
        _controller.Hide();
        return task;
    }
}
