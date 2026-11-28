using System.Diagnostics;
using System.Windows;
using Ciranda.App.Infrastructure;
using Ciranda.App.Localization;
using Ciranda.App.Services;
using Ciranda.App.Tray;
using Ciranda.App.Wheel;
using Ciranda.Core.Jobs;
using Ciranda.Engines;
using Ciranda.Interop.Display;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Appearance;

namespace Ciranda.App;

/// <summary>Wires the long-lived features together once the host has started.</summary>
public sealed class AppShell
{
    private readonly TrayIconService _tray;
    private readonly EngineLocator _engines;
    private readonly WheelController _wheel;
    private readonly AutomationChannel _automation;
    private readonly SettingsService _settings;
    private readonly JobQueue _jobs;
    private readonly ILogger<AppShell> _logger;

    public AppShell(TrayIconService tray, EngineLocator engines, WheelController wheel, AutomationChannel automation,
        SettingsService settings, JobQueue jobs, ILogger<AppShell> logger)
    {
        _tray = tray;
        _engines = engines;
        _wheel = wheel;
        _automation = automation;
        _settings = settings;
        _jobs = jobs;
        _logger = logger;
    }

    public void Start(string[] args)
    {
        if (args.Contains("--automation"))
        {
            _automation.Enable();
        }

        ApplicationThemeManager.ApplySystemTheme();
        _wheel.Start();
        _tray.ExitRequested += Exit;
        _tray.Show();
        _ = _engines.WarmUpAsync();
        _logger.LogInformation("Shell started with args {Args}", string.Join(" ", args));
        _automation.Publish("ready");
        HandleCommandLine(args);
        _ = WarnIfElevatedAsync();
    }

    /// <summary>Handles a command line from this launch or forwarded by a second instance.</summary>
    public void HandleCommandLine(string[] args)
    {
        _logger.LogInformation("Command line: {Args}", string.Join(" ", args));
        if (args.Contains("--automation"))
        {
            _automation.Enable();
        }
    }

    /// <summary>UIPI blocks drags from a normal Explorer into an elevated process: offer to restart unelevated.</summary>
    private async Task WarnIfElevatedAsync()
    {
        if (!ScreenInfo.IsProcessElevated() || !_settings.Current.General.WarnWhenElevated)
        {
            return;
        }

        _logger.LogWarning("Running elevated: drags from Explorer will be blocked by UIPI");
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = UiText.Get("Elevated_Title"),
            Content = UiText.Get("Elevated_Body"),
            PrimaryButtonText = UiText.Get("Elevated_Restart"),
            CloseButtonText = UiText.Get("Elevated_Continue"),
            Topmost = true,
        };
        if (await box.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary)
        {
            // Explorer runs unelevated, so asking it to launch us drops the elevation.
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { AppPaths.ExecutablePath }, UseShellExecute = false });
            Exit();
        }
    }

    private void Exit()
    {
        _jobs.CancelAll();
        _wheel.Dispose();
        _tray.Dispose();
        Application.Current.Shutdown(0);
    }
}
