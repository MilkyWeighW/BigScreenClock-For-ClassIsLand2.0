using ClassIsland.Core;
using ClassIsland.Core.Abstractions;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Extensions.Registry;
using ClassIsland.Shared.Helpers;
using Avalonia.Threading;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using LargeScreenClockRevived.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace LargeScreenClockRevived;

[PluginEntrance]
public class Plugin : PluginBase
{
    public static PluginSettings? Settings { get; private set; }
    public static string? ConfigFolder { get; private set; }

    private static SettingsPersistence? _settingsPersistence;
    private static SettingsService? _settingsService;
    private static bool _processExitHooked;

    public static void SaveSettings()
    {
        var service = _settingsService;
        if (service is null) return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() =>
            {
                try { service.RequestSave(); }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Plugin] 请求保存设置失败：{ex}");
                }
            });
            return;
        }

        try { service.RequestSave(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Plugin] 请求保存设置失败：{ex}");
        }
    }

    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        ConfigFolder = PluginConfigFolder;

        var settingsPath = Path.Combine(ConfigFolder, "Settings.json");
        var loadOutcome = SettingsService.Load(settingsPath);
        Settings = loadOutcome.Settings;
        Settings.AdjustingLayout = false;

        var settingsPersistence = new SettingsPersistence(settingsPath, Settings);
        _settingsPersistence = settingsPersistence;
        var settingsService = new SettingsService(settingsPath, Settings, settingsPersistence);
        _settingsService = settingsService;
        if (loadOutcome.WasMigrated || loadOutcome.WasRecovered)
            settingsService.RequestSave();

        if (!_processExitHooked)
        {
            _processExitHooked = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try { _settingsPersistence?.FlushForExit(); }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Plugin] 退出前保存设置失败：{ex}");
                }
            };
        }

        services.AddSingleton(Settings);
        services.AddSingleton(settingsPersistence);
        services.AddSingleton(settingsService);
        services.AddSingleton<PresetService>();
        services.AddHostedService<SettingsPersistence>(provider =>
            provider.GetRequiredService<SettingsPersistence>());

        services.AddSingleton<IClockProvider>(provider => new ClassIslandClockProvider(provider));
        services.AddSingleton<ICiSettingsProvider>(_ => new CiSettingsProvider(ConfigFolder));
        services.AddSingleton<IScheduleProvider, ClassIslandScheduleProvider>();
        services.AddSingleton<IWeatherProvider, ClassIslandWeatherProvider>();

        services.AddSingleton<DecibelMeterService>();
        services.AddSingleton<CameraActivityService>();
        services.AddSingleton<EarthquakeReader>();
        services.AddSingleton<ClockEnvironmentService>();
        services.AddSingleton<CiComponentsService>();
        services.AddSingleton<IPreventSleepService, PreventSleepService>();
        services.AddSingleton<IWallpaperSource, WindowsWallpaperSource>();
        services.AddSingleton<IScreenCaptureAdapter, WindowsScreenCaptureAdapter>();
        services.AddSingleton<IBackgroundCompositor, BackgroundCompositor>();
        services.AddSingleton(provider => new BackgroundCoordinator(
            provider.GetRequiredService<PluginSettings>(),
            provider.GetRequiredService<IWallpaperSource>(),
            provider.GetRequiredService<IScreenCaptureAdapter>(),
            provider.GetRequiredService<IBackgroundCompositor>()));
        services.AddHostedService(provider => provider.GetRequiredService<BackgroundCoordinator>());
        services.AddSingleton<ClockViewModelFactory>();
        services.AddSingleton(provider => provider.GetRequiredService<ClockViewModelFactory>().Create());
        services.AddSingleton<ClockSessionController>();
        services.AddHostedService(provider => provider.GetRequiredService<ClockSessionController>());

        services.AddHostedService<TrayMenuService>();

        services.AddAction<OpenClockAction>();
        services.AddAction<CloseClockAction>();

        services.AddSettingsPage<LargeScreenClockRevived.Settings.SettingsPage>();
    }
}
