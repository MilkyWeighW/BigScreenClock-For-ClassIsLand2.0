using Microsoft.Extensions.Hosting;

namespace LargeScreenClockRevived.Services;

public class ServiceProviderCapture : IHostedService
{
    public ServiceProviderCapture(IServiceProvider serviceProvider)
    {
        Plugin.ServiceProvider = serviceProvider;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
