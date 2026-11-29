using Ciranda.App.Infrastructure;
using Ciranda.App.Services;
using Ciranda.App.Tray;
using Ciranda.App.Wheel;
using Ciranda.Core.Engines;
using Ciranda.Core.Jobs;
using Ciranda.Core.Settings;
using Ciranda.Engines;
using Ciranda.Engines.Conversion;
using Ciranda.Interop.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace Ciranda.App;

/// <summary>Composition root.</summary>
public static class AppHost
{
    public static IHost Build()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = AppContext.BaseDirectory,
            DisableDefaults = true,
        });
        var services = builder.Services;
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        services.AddSerilog(Log.Logger, dispose: false);

        // Settings and engines
        services.AddSingleton(sp => new SettingsStore(SettingsStore.DefaultPath, sp.GetRequiredService<ILogger<SettingsStore>>()));
        services.AddSingleton<SettingsService>();
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsService>();
            return new EngineLocator(() => settings.Current.Engines, sp.GetRequiredService<ILogger<EngineLocator>>());
        });
        services.AddSingleton<IEngineAvailability>(sp => sp.GetRequiredService<EngineLocator>());

        // Conversion pipeline
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsService>();
            return new EngineSet(sp.GetRequiredService<EngineLocator>(), () => settings.Current);
        });
        services.AddSingleton(sp => sp.GetRequiredService<EngineSet>().Ffmpeg);
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsService>();
            var engines = sp.GetRequiredService<EngineSet>();
            return new ConversionExecutor(engines.Converters, engines.Tools, sp.GetRequiredService<IEngineAvailability>(),
                () => settings.Current, sp.GetRequiredService<ILogger<ConversionExecutor>>());
        });
        services.AddSingleton(sp => new JobQueue(sp.GetRequiredService<ConversionExecutor>(),
            sp.GetRequiredService<SettingsService>().Current.Performance.MaxParallelJobs, sp.GetRequiredService<ILogger<JobQueue>>()));

        // Interaction
        services.AddSingleton<AutomationChannel>();
        services.AddSingleton<LowLevelInputHook>();
        services.AddSingleton<JobLauncher>();
        services.AddSingleton(_ => Tools.ToolEditors.CreateRegistry());
        services.AddSingleton<ISliceHandler, Tools.ToolWindowHandler>();
        services.AddSingleton<Actions.ShelfService>();
        services.AddSingleton<ISliceHandler, Actions.FileActionsHandler>();
        services.AddSingleton<SliceExecutor>();
        services.AddSingleton<SliceSupport>();
        services.AddSingleton<WheelController>();

        // Feedback
        services.AddSingleton<Hud.ToastService>();
        services.AddSingleton<Hud.HudService>();

        // Shell
        services.AddSingleton<GlobalHotkeys>();
        services.AddSingleton<TrayIconService>();
        services.AddSingleton<AppShell>();
        return builder.Build();
    }
}
