namespace LargeScreenClockRevived.Settings;

public sealed partial class SettingsPageViewModel
{
    private void BeginLayoutAdjust() => Preview.BeginLayoutAdjust();

    public void EndLayoutPointerAdjust()
    {
        Preview.EndLayoutPointerDrag();
        Preview.FlushPending();
    }

    public void BeginLayoutPointerAdjust() => Preview.BeginLayoutPointerDrag();
}
