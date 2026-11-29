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
    private readonly JobLauncher _launcher;
    private readonly Settings.SystemIntegration _system = new();
    private readonly List<string> _pendingOpen = [];
    private readonly System.Windows.Threading.DispatcherTimer _openTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private Settings.SettingsWindow? _settingsWindow;
    private FirstRun.TutorialWindow? _tutorial;
    private int _globalHotkeyId = -1;
    private string? _registeredGesture;
    private string? _gestureOverride;


    public AppShell(TrayIconService tray, EngineLocator engines, WheelController wheel, AutomationChannel automation,
        SettingsService settings, JobQueue jobs, Hud.HudService hud, Hud.ToastService toasts,
        Ciranda.Interop.Input.GlobalHotkeys hotkeys, Actions.ShelfService shelf, JobLauncher launcher, ILogger<AppShell> logger)
    {
        _launcher = launcher;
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

        Settings.SystemIntegration.ApplyTheme(_settings.Current.General.Theme);
        _system.RestartRequested = Restart;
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
        _tray.Add(new TrayMenuItem(UiText.Get("Tray_OpenFile"), OpenFileFromTray));
        _tray.Add(new TrayMenuItem(UiText.Get("Tray_Pause"), () => _settings.Update(s => s.Hotkeys.Paused = !s.Hotkeys.Paused), IsCheckable: true, IsChecked: () => _settings.Current.Hotkeys.Paused));
        _tray.Add(new TrayMenuItem(UiText.Get("Tray_Shelf"), _shelf.Toggle));
        _tray.Add(new TrayMenuItem(UiText.Get("Tray_Settings"), () => ShowSettings()));
        _tray.IconClicked += () => ShowSettings();
        _tray.ExitRequested += Exit;
        _openTimer.Tick += (_, _) => OpenPending();
        int gestureArg = Array.IndexOf(args, "--global-hotkey");
        if (gestureArg >= 0 && gestureArg + 1 < args.Length)
        {
            _gestureOverride = args[gestureArg + 1]; // automation: a gesture free on the test machine, not saved
        }

        RegisterGlobalHotkey();
        _settings.Changed += _ => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            RegisterGlobalHotkey();
            _tray.SetTooltip(UiText.Get(_settings.Current.Hotkeys.Paused ? "Tray_TooltipPaused" : "Tray_Tooltip"));
        });
        _tray.Show();
        _ = _engines.WarmUpAsync();
        _logger.LogInformation("Shell started with args {Args}", string.Join(" ", args));
        _automation.Publish("ready");
        HandleCommandLine(args);
        _ = WarnIfElevatedAsync();
        if (!_settings.Current.General.FirstRunCompleted && !args.Contains("--automation") && !args.Contains("--startup") && perf < 0)
        {
            _ = ShowTutorialSoonAsync();
        }
    }

    private async Task ShowTutorialSoonAsync()
    {
        await Task.Delay(1200);
        ShowTutorial();
    }

    /// <summary>Handles a command line from this launch or forwarded by a second instance.</summary>
    public void HandleCommandLine(string[] args)
    {
        _logger.LogInformation("Command line: {Args}", string.Join(" ", args));
        if (args.Contains("--automation"))
        {
            _automation.Enable();
        }

        if (args.Contains("--settings"))
        {
            ShowSettings();
        }

        // "Abrir na Ciranda": Explorer may launch once per selected item; gather what arrives together.
        int open = Array.IndexOf(args, "--open");
        if (open >= 0)
        {
            _pendingOpen.AddRange(args.Skip(open + 1).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).Where(p => File.Exists(p) || Directory.Exists(p)));
            _openTimer.Stop();
            _openTimer.Start();
        }
    }

    private void OpenPending()
    {
        _openTimer.Stop();
        var paths = _pendingOpen.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _pendingOpen.Clear();
        if (paths.Count > 0 && !_wheel.OpenFocused(paths, Core.Catalog.WheelKind.Convert))
        {
            Actions.CursorToast.Show(UiText.Get("Hotkey_NothingToDo"));
        }
    }

    /// <summary>Global shortcut (Ctrl+Alt+Espaço by default): the wheel for the Explorer or desktop selection.</summary>
    private void OnGlobalHotkey()
    {
        if (_settings.Current.Hotkeys.Paused)
        {
            return;
        }

        var paths = Settings.ExplorerSelection.FromForegroundWindow();
        _logger.LogInformation("Global shortcut with {Count} selected item(s)", paths.Count);
        _automation.Publish("global-hotkey", new { Count = paths.Count });
        if (paths.Count == 0)
        {
            Actions.CursorToast.Show(UiText.Get("Hotkey_NoSelection"));
        }
        else if (!_wheel.OpenFocused(paths, Core.Catalog.WheelKind.Convert))
        {
            Actions.CursorToast.Show(UiText.Get("Hotkey_NothingToDo"));
        }
    }

    private void RegisterGlobalHotkey()
    {
        string gesture = _gestureOverride ?? _settings.Current.Hotkeys.GlobalHotkey;
        if (gesture == _registeredGesture && _globalHotkeyId >= 0)
        {
            return;
        }

        if (_globalHotkeyId >= 0)
        {
            _hotkeys.Unregister(_globalHotkeyId);
            _globalHotkeyId = -1;
        }

        _registeredGesture = gesture;
        _globalHotkeyId = _hotkeys.Register(gesture, OnGlobalHotkey);
        if (_globalHotkeyId < 0)
        {
            _logger.LogWarning("The global shortcut {Gesture} is taken by another app", gesture);
            if (_gestureOverride is null && !string.Equals(_settings.Current.Hotkeys.TakenWarningShownFor, gesture, StringComparison.OrdinalIgnoreCase))
            {
                _toasts.ShowInfo(UiText.Get("Hotkey_TakenTitle"), UiText.Format("Hotkey_TakenBody", gesture));
                _settings.Update(s => s.Hotkeys.TakenWarningShownFor = gesture);
            }
        }
    }

    /// <summary>Why a gesture cannot be the global shortcut, or null when it can.</summary>
    private string? ValidateGlobalHotkey(string gesture)
    {
        if (!Ciranda.Interop.Input.GlobalHotkeys.TryParse(gesture, out _, out _))
        {
            return UiText.Get("Settings_ShortcutInvalid");
        }

        if (string.Equals(gesture, _registeredGesture, StringComparison.OrdinalIgnoreCase) && _globalHotkeyId >= 0)
        {
            return null;
        }

        int probe = _hotkeys.Register(gesture, () => { });
        if (probe < 0)
        {
            return UiText.Format("Settings_ShortcutTaken", gesture);
        }

        _hotkeys.Unregister(probe);
        return null;
    }

    private void OpenFileFromTray()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = UiText.Get("Tray_OpenFileTitle") };
        if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0)
        {
            return;
        }

        // Centred on the monitor under the cursor, as the spec asks for this entry.
        var (x, y) = ScreenInfo.CursorPosition();
        var work = ScreenInfo.MonitorAt(x, y).WorkArea;
        if (!_wheel.OpenFocused(dialog.FileNames, Core.Catalog.WheelKind.Convert, ((work.Left + work.Right) / 2, (work.Top + work.Bottom) / 2)))
        {
            Actions.CursorToast.Show(UiText.Get("Hotkey_NothingToDo"));
        }
    }

    public void ShowSettings(Type? page = null)
    {
        if (_settingsWindow is null)
        {
            var context = new Settings.SettingsContext(_settings, _engines, _system, ShowTutorial, ValidateGlobalHotkey);
            _settingsWindow = new Settings.SettingsWindow(context);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        _automation.Publish("settings-shown", new { Title = _settingsWindow.Title });

        if (_settingsWindow.WindowState == WindowState.Minimized)
        {
            _settingsWindow.WindowState = WindowState.Normal;
        }

        _settingsWindow.Activate();
        if (page is not null)
        {
            _settingsWindow.ShowPage(page);
        }
    }

    private void ShowTutorial()
    {
        if (_tutorial is null)
        {
            _tutorial = new FirstRun.TutorialWindow(_wheel, _launcher, _settings);
            _tutorial.Closed += (_, _) => _tutorial = null;
            _tutorial.Show();
        }

        _tutorial.Activate();
    }

    /// <summary>Starts a new instance that waits for this one to exit (single instance), then exits.</summary>
    private void Restart()
    {
        Process.Start(new ProcessStartInfo(AppPaths.ExecutablePath) { ArgumentList = { "--wait-pid", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), "--settings" }, UseShellExecute = false })?.Dispose();
        Exit();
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
