using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Models.Theming;

namespace LargeScreenClockRevived.Services;

public sealed class ClockEnvironmentService : IDisposable
{
    private readonly IServiceProvider _serviceProvider;
    private IThemeService? _themeService;
    private bool _themeHooked;
    private bool _resourcesHooked;
    private bool _disposed;

    public ClockEnvironmentService(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public event EventHandler? ThemeUpdated;

    public event EventHandler? ResourcesChanged;

    public void EnsureSubscribed()
    {
        if (_disposed) return;

        if (!_themeHooked)
        {
            try
            {
                _themeService ??= _serviceProvider.GetService(typeof(IThemeService)) as IThemeService;
                if (_themeService is not null)
                {
                    _themeService.ThemeUpdated += OnThemeUpdated;
                    _themeHooked = true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ClockEnvironmentService] 订阅 ClassIsland 主题失败：{ex.Message}");
            }
        }

        if (!_resourcesHooked && Application.Current is { } app)
        {
            try
            {
                app.ResourcesChanged += OnResourcesChanged;
                _resourcesHooked = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ClockEnvironmentService] 订阅应用资源失败：{ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_themeHooked && _themeService is not null)
            _themeService.ThemeUpdated -= OnThemeUpdated;
        if (_resourcesHooked && Application.Current is { } app)
            app.ResourcesChanged -= OnResourcesChanged;

        _themeHooked = false;
        _resourcesHooked = false;
    }

    private void OnThemeUpdated(object? sender, ThemeUpdatedEventArgs e)
        => ThemeUpdated?.Invoke(this, EventArgs.Empty);

    private void OnResourcesChanged(object? sender, ResourcesChangedEventArgs e)
        => ResourcesChanged?.Invoke(this, EventArgs.Empty);
}
