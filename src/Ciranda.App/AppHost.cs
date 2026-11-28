using Ciranda.App.Services;
using Ciranda.App.Tray;
using Ciranda.Core.Engines;
using Ciranda.Core.Settings;
using Ciranda.Engines;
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
        builder.Services.AddSerilog(Log.Logger, dispose: false);

        builder.Services.AddSingleton(sp => new SettingsStore(SettingsStore.DefaultPath, sp.GetRequiredService<ILogger<SettingsStore>>()));
        builder.Services.AddSingleton<SettingsService>();
        builder.Services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsService>();
            return new EngineLocator(() => settings.Current.Engines, sp.GetRequiredService<ILogger<EngineLocator>>());
        });
        builder.Services.AddSingleton<IEngineAvailability>(sp => sp.GetRequiredService<EngineLocator>());

        builder.Services.AddSingleton<TrayIconService>();
        builder.Services.AddSingleton<AppShell>();
        return builder.Build();
    }
}
