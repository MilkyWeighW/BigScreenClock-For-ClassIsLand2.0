namespace LargeScreenClockRevived.Services;

public interface IClockProvider
{
    DateTime GetNow(CancellationToken cancellationToken = default);

    void Invalidate();
}
