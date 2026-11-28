using Serilog;
using Serilog.Events;

namespace Ciranda.App.Infrastructure;

public static class Logging
{
    /// <summary>File logs in %LOCALAPPDATA%\Ciranda\logs, one file per day, 14 days kept.</summary>
    public static void Configure()
    {
        Directory.CreateDirectory(AppPaths.Logs);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(AppPaths.Logs, "ciranda-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: 20 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] ({ThreadId}) {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .Enrich.With(new ThreadIdEnricher())
            .CreateLogger();
        Log.Information("Ciranda {Version} starting on {Os} ({Arch}), .NET {Runtime}",
            typeof(Logging).Assembly.GetName().Version, Environment.OSVersion, System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture, Environment.Version);
    }

    private sealed class ThreadIdEnricher : Serilog.Core.ILogEventEnricher
    {
        public void Enrich(LogEvent logEvent, Serilog.Core.ILogEventPropertyFactory propertyFactory) =>
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("ThreadId", Environment.CurrentManagedThreadId));
    }
}
