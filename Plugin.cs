using ClassIsland.Core;
using ClassIsland.Core.Abstractions;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Extensions.Registry;
using ClassIsland.Shared.Helpers;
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
    public static IServiceProvider? ServiceProvider { get; set; }
    public static string? ConfigFolder { get; private set; }

    private static readonly System.Timers.Timer SettingsSaveDebouncer =
            new(1000) { AutoReset = false };

    private static bool _saveDebouncerHooked;
    private static bool _processExitHooked;

    public static void SaveSettings()
    {
        if (Settings == null || ConfigFolder == null) return;
        var path = Path.Combine(ConfigFolder, "Settings.json");

        _ = SettingsStore.SaveAsync(path, Settings);
    }

    private static void FlushSettingsNow()
    {
        try
        {
            if (Settings is null || ConfigFolder is null) return;
            SettingsStore.SaveNow(Path.Combine(ConfigFolder, "Settings.json"), Settings);
        }
        catch
        {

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
            try { PresetStore.TrimInflatedPresets(loadedSettings); } catch { }
        }

        if (!_saveDebouncerHooked)
        {
            _saveDebouncerHooked = true;
            SettingsSaveDebouncer.Elapsed += (_, _) =>
            {
                try { SaveSettings(); } catch { }
            };
        }

        Settings.PropertyChanged += (_, _) =>
        {
            SettingsSaveDebouncer.Stop();
            SettingsSaveDebouncer.Start();
        };

        if (!_processExitHooked)
        {
            _processExitHooked = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => FlushSettingsNow();
        }

        services.AddSingleton(Settings);

        services.AddSingleton<DecibelMeterService>();
        services.AddSingleton<CameraActivityService>();
        services.AddSingleton<FullScreenClockViewModel>();

        services.AddSingleton<AutoTriggerService>();

        services.AddHostedService<ServiceProviderCapture>();
        services.AddHostedService(sp => sp.GetRequiredService<AutoTriggerService>());
        services.AddHostedService<TrayMenuService>();

        services.AddSettingsPage<LargeScreenClockRevived.Settings.SettingsPage>();
    }
}
