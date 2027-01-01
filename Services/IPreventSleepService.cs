namespace LargeScreenClockRevived.Services;

public interface IPreventSleepService : IDisposable
{
    void Start();

    void Stop();
}
