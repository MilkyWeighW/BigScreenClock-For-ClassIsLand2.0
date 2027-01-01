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
    private static bool _processExitHooked;

    public static void SaveSettings()
        => RequestSettingsSave(_settingsPersistence);

    private static void RequestSettingsSave(SettingsPersistence? persistence)
    {
        if (persistence is null) return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => RequestSettingsSaveOnUiThread(persistence));
            return;
        }

        RequestSettingsSaveOnUiThread(persistence);
    }

    private static void RequestSettingsSaveOnUiThread(SettingsPersistence persistence)
    {
        try
        {
            persistence.RequestSave();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Plugin] 请求保存设置失败：{ex}");
        }
    }

    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        ConfigFolder = PluginConfigFolder;

        var settingsPath = Path.Combine(ConfigFolder, "Settings.json");

        Settings = SettingsStore.LoadSync(settingsPath) ?? new PluginSettings();

        Settings.AdjustingLayout = false;

        Settings.EnsureComponentLayouts();

        Settings.EnsureBackdropLayers();

        Settings.MigrateClockSplit();

        Settings.MigrateStickerFontDefaults();

        Settings.MigrateLegacyComponentVisibility();

        Settings.MigrateOverlappingComponentDefaults();

        if (File.Exists(settingsPath) && !string.IsNullOrWhiteSpace(Settings.BackgroundImageFile))
            Settings.BackgroundKind = (int)BackgroundKind.CustomImage;

        Settings.MigrateBackgroundDimDefault();

        WallpaperCacheService.CleanupCache();

        WallpaperService.EnsureStartupRefresh();

        if (File.Exists(settingsPath))
            ClockThemeApplier.MigrateLegacySettings(Settings);

        if (Settings is { } loadedSettings)
        {
            try { PresetStore.TrimInflatedPresets(loadedSettings); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Plugin] 清理预设失败：{ex}");
            }
        }

        var settingsPersistence = new SettingsPersistence(settingsPath, Settings);
        _settingsPersistence = settingsPersistence;
        Settings.PropertyChanged += (_, _) => RequestSettingsSave(settingsPersistence);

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
