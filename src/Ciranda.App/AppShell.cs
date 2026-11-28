using System.Windows;
using Ciranda.App.Tray;
using Ciranda.Engines;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Appearance;

namespace Ciranda.App;

/// <summary>Wires the long-lived features together once the host has started.</summary>
public sealed class AppShell
{
    private readonly TrayIconService _tray;
    private readonly EngineLocator _engines;
    private readonly ILogger<AppShell> _logger;

    public AppShell(TrayIconService tray, EngineLocator engines, ILogger<AppShell> logger)
    {
        _tray = tray;
        _engines = engines;
        _logger = logger;
    }

    public void Start(string[] args)
    {
        ApplicationThemeManager.ApplySystemTheme();
        _tray.ExitRequested += Exit;
        _tray.Show();
        _ = _engines.WarmUpAsync();
        _logger.LogInformation("Shell started with args {Args}", string.Join(" ", args));
        HandleCommandLine(args);
    }

    /// <summary>Handles a command line from this launch or forwarded by a second instance.</summary>
    public void HandleCommandLine(string[] args)
    {
        _logger.LogInformation("Command line: {Args}", string.Join(" ", args));
    }

    private void Exit()
    {
        _tray.Dispose();
        Application.Current.Shutdown(0);
    }
}
