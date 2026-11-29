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
    private readonly Hud.HudService _hud;
    private readonly Hud.ToastService _toasts;
    private readonly Ciranda.Interop.Input.GlobalHotkeys _hotkeys;
    private readonly ILogger<AppShell> _logger;
    private readonly Actions.ShelfService _shelf;

    public AppShell(TrayIconService tray, EngineLocator engines, WheelController wheel, AutomationChannel automation,
        SettingsService settings, JobQueue jobs, Hud.HudService hud, Hud.ToastService toasts,
        Ciranda.Interop.Input.GlobalHotkeys hotkeys, Actions.ShelfService shelf, ILogger<AppShell> logger)
    {
        _tray = tray;
        _shelf = shelf;
        _engines = engines;
        _wheel = wheel;
        _automation = automation;
        _settings = settings;
        _jobs = jobs;
        _hud = hud;
        _toasts = toasts;
        _hotkeys = hotkeys;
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
        _hud.Start();
        _toasts.Register();
        if (_hotkeys.Register("Ctrl+Shift+F12", _wheel.ToggleFrameStats) < 0)
        {
            _logger.LogWarning("Ctrl+Shift+F12 is taken by another app; the frame-time overlay can still be enabled with --frame-stats");
        }

        if (args.Contains("--frame-stats"))
        {
            _wheel.ToggleFrameStats();
        }

        int perf = Array.IndexOf(args, "--perf-test");
        if (perf >= 0)
        {
            string output = perf + 1 < args.Length ? args[perf + 1] : Path.Combine(AppPaths.LocalData, "perf.json");
            _ = RunPerfTestAsync(output);
        }
        _tray.Add(new TrayMenuItem(Localization.UiText.Get("Tray_Shelf"), _shelf.Toggle));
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

    private async Task RunPerfTestAsync(string output)
    {
        await Task.Delay(1500); // let startup settle
        var results = await _wheel.RunPerfTestAsync();
        var lines = results.Select(r => System.Text.Json.JsonSerializer.Serialize(new
        {
            r.Variant,
            r.Summary.Frames,
            Fps = Math.Round(r.Summary.AverageFps, 1),
            AvgMs = Math.Round(r.Summary.AverageMs, 2),
            P95Ms = Math.Round(r.Summary.P95Ms, 2),
            MaxMs = Math.Round(r.Summary.MaxMs, 2),
            HandlerMs = Math.Round(r.Summary.AverageHandlerMs, 3),
            RenderTier = System.Windows.Media.RenderCapability.Tier >> 16,
        }));
        File.WriteAllLines(output, lines);
        Exit();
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
