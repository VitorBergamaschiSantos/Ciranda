using System.Windows;
using Ciranda.App.Infrastructure;
using Ciranda.App.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace Ciranda.App;

public partial class App : Application
{
    private readonly SingleInstance _instance;
    private readonly string[] _args;
    private IHost? _host;

    public App(SingleInstance instance, string[] args)
    {
        _instance = instance;
        _args = args;
        GlobalExceptionHandler.Install(this);
    }

    /// <summary>The DI container (available after startup).</summary>
    public static IServiceProvider Services => ((App)Current)._host?.Services
        ?? throw new InvalidOperationException("The host has not started yet.");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        int preview = Array.IndexOf(_args, "--render-preview");
        if (preview >= 0)
        {
            Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Light);
            Wheel.WheelPreview.RenderAll(preview + 1 < _args.Length ? _args[preview + 1] : Path.Combine(AppPaths.LocalData, "preview"));
            Shutdown(0);
            return;
        }

        // WPF makes the first window created Application.MainWindow, and WPF-UI's theme manager paints the
        // theme background onto MainWindow. That first window used to be the transparent wheel overlay, which
        // then showed an opaque grey square around the wheel. A window that is never shown takes the role.
        MainWindow = new Window { Title = "Ciranda", ShowInTaskbar = false, ShowActivated = false };

        try
        {
            _host = AppHost.Build();
            await _host.StartAsync();
            var shell = _host.Services.GetRequiredService<AppShell>();
            shell.Start(_args);
            _instance.StartServer(args => Dispatcher.BeginInvoke(() => shell.HandleCommandLine(args)));
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Startup failed");
            await GlobalExceptionHandler.ShowFriendlyDialogAsync(ex.ToString());
            Shutdown(2);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Information("Ciranda exiting with code {Code}", e.ApplicationExitCode);
        if (_host is not null)
        {
            try
            {
                _host.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Host did not stop cleanly");
            }

            _host.Dispose();
        }

        base.OnExit(e);
    }
}
