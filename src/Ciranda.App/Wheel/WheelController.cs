using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Ciranda.App.Infrastructure;
using Ciranda.App.Services;
using Ciranda.Core.Catalog;
using Ciranda.Core.Engines;
using Ciranda.Core.Settings;
using Ciranda.Core.Wheel;
using Ciranda.Interop.Display;
using Ciranda.Interop.Drop;
using Ciranda.Interop.Input;
using Microsoft.Extensions.Logging;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace Ciranda.App.Wheel;

/// <summary>
/// Orchestrates the drag interaction:
/// tap while armed → probe (catcher shown, 0-px nudge) → DragEnter with files → wheel shown →
/// selection by angle every frame → Drop → slice executed. Everything here runs on the UI thread.
/// </summary>
public sealed class WheelController : IDropCatcherSink, IDisposable
{
    private enum Phase
    {
        Idle,
        Probing,
        Open,
    }

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan WiggleAfter = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan DropGrace = TimeSpan.FromMilliseconds(700);

    private readonly LowLevelInputHook _hook;
    private readonly SettingsService _settings;
    private readonly IEngineAvailability _engines;
    private readonly SliceExecutor _executor;
    private readonly AutomationChannel _automation;
    private readonly ILogger<WheelController> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly DispatcherTimer _probeTimer;
    private readonly DispatcherTimer _wiggleTimer;
    private readonly DispatcherTimer _dropGraceTimer;
    private readonly Stopwatch _tapClock = new();
    private Dispatcher? _dispatcher;
    private DropCatcher? _catcher;
    private WheelWindow? _window;
    private Phase _phase = Phase.Idle;
    private WheelKind _requested;
    private (int X, int Y) _tapPoint;
    private IReadOnlyList<ClassifiedItem> _items = [];
    private WheelModel? _model;
    private int _selected = -1;
    private bool _rendering;
    private int _closeGeneration;
    private readonly SliceGate _gate;
    private bool _focus;
    private IReadOnlyList<string> _focusPaths = [];
    private (int X, int Y) _lastCursor;

    public WheelController(LowLevelInputHook hook, SettingsService settings, IEngineAvailability engines, SliceExecutor executor,
        SliceSupport support, AutomationChannel automation, ILoggerFactory loggerFactory)
    {
        _hook = hook;
        _settings = settings;
        _engines = engines;
        _executor = executor;
        _gate = support.Gate;
        _automation = automation;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<WheelController>();
        _probeTimer = new DispatcherTimer(DispatcherPriority.Send) { Interval = ProbeTimeout };
        _probeTimer.Tick += (_, _) => OnProbeTimeout();
        _wiggleTimer = new DispatcherTimer(DispatcherPriority.Send) { Interval = WiggleAfter };
        _wiggleTimer.Tick += (_, _) =>
        {
            _wiggleTimer.Stop();
            if (_phase == Phase.Probing)
            {
                InputInjector.WiggleMouse();
            }
        };
        _dropGraceTimer = new DispatcherTimer(DispatcherPriority.Send) { Interval = DropGrace };
        _dropGraceTimer.Tick += (_, _) =>
        {
            _dropGraceTimer.Stop();
            if (_phase == Phase.Open)
            {
                _logger.LogWarning("Button released but no Drop/DragLeave arrived; closing the wheel");
                Close(confirmed: false, "no-drop");
            }
        };
    }

    /// <summary>Raised after the wheel is shown (for the frame-time overlay and tests).</summary>
    public event Action<WheelModel>? WheelShown;

    public bool IsOpen => _phase == Phase.Open;

    /// <summary>
    /// Opens the wheel without a drag (global shortcut, tray "Abrir arquivo…", Explorer context menu). The wheel
    /// then takes the keyboard: arrows choose, Enter/Space or 1–9 confirm, Tab or the wheel keys switch, Esc or a
    /// click outside closes. Returns false when nothing applies to these items.
    /// </summary>
    public bool OpenFocused(IReadOnlyList<string> paths, WheelKind kind, (int X, int Y)? center = null)
    {
        if (_phase != Phase.Idle || paths.Count == 0 || _window is null)
        {
            return false;
        }

        _items = paths.Select(p => FileClassifier.Classify(p, Directory.Exists(p))).ToList();
        var model = WheelBuilder.Build(kind, _items, _engines, _gate);
        if (model.IsEmpty)
        {
            return false;
        }

        _focus = true;
        _focusPaths = paths;
        _tapClock.Restart();
        _tapPoint = center ?? ScreenInfo.CursorPosition();
        _lastCursor = ScreenInfo.CursorPosition();
        _hook.FocusMode = true;
        ShowWheel(model);
        return true;
    }

    /// <summary>Creates the catcher and the hidden wheel window and starts listening. Call on the UI thread.</summary>
    public void Start()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _catcher = new DropCatcher(this, _loggerFactory.CreateLogger<DropCatcher>());
        _window = new WheelWindow();
        // Render a representative wheel once while invisible so the first real tap is not paying for JIT and first layout.
        var warmModel = WheelBuilder.Build(WheelKind.Convert, [FileClassifier.Classify("foto.jpg", false)], new AllEnginesAvailable());
        var warmMetrics = WheelMetrics.For(_settings.Current.Appearance.WheelSize);
        var warmTools = WheelBuilder.Build(WheelKind.Tools, [FileClassifier.Classify("clip.mp4", false)], new AllEnginesAvailable());
        _window.View.Open(warmModel, warmMetrics, CurrentPalette(), null, animate: true);
        _window.View.Select(0);
        _window.View.Settle();
        _window.Prewarm(_catcher.Handle);
        // JIT every animation path once (switch, confirm, cancel) so the first real wheel is as fast as the rest.
        _window.View.Open(warmModel, warmMetrics, CurrentPalette(), null, animate: true);
        _window.View.Select(1);
        _window.View.SwitchTo(warmTools);
        _window.View.Select(2);
        _window.View.Settle();
        _window.View.Confirm(() => { });
        _window.View.Settle();
        _window.View.Open(warmModel, warmMetrics, CurrentPalette(), null, animate: false);
        _window.View.Cancel(() => { });
        _window.View.Settle();
        _window.View.Stop();
        _ = _window.SliceAt(0, 0, warmModel.Slices.Count);
        _logger.LogInformation("WPF render tier {Tier} (2 = full hardware acceleration)", RenderCapability.Tier >> 16);
        ApplySettings();
        _settings.Changed += _ => ApplySettings();
        _hook.Event += e => _dispatcher.BeginInvoke(DispatcherPriority.Send, () => OnHookEvent(e));
        _hook.Start();
    }

    private void ApplySettings()
    {
        var hk = _settings.Current.Hotkeys;
        _hook.Configure(new HotkeyMap(hk.ConvertKey, hk.ToolsKey, hk.ActionsKey), hk.TapTimeoutMs);
        _hook.Paused = hk.Paused;
    }

    // ------------------------------------------------------------------ hook events
    private void OnHookEvent(HookEvent e)
    {
        _logger.LogDebug("Hook {Kind} {Wheel} at {X},{Y} (phase {Phase}, armed {Armed})", e.Kind, e.Wheel, e.X, e.Y, _phase, _hook.IsArmed);
        switch (e.Kind)
        {
            case HookEventKind.Tap when _phase == Phase.Idle && _hook.IsArmed:
                BeginProbe(e.Wheel);
                break;
            case HookEventKind.Tap when _phase == Phase.Probing:
                _requested = e.Wheel;
                break;
            case HookEventKind.Tap when _phase == Phase.Open:
                SwitchWheel(e.Wheel);
                break;
            case HookEventKind.Disarmed when _phase == Phase.Probing:
                EndProbe("released");
                break;
            case HookEventKind.Disarmed when _phase == Phase.Open:
                _dropGraceTimer.Start();
                break;
            case HookEventKind.Escape when _phase == Phase.Open:
                Close(confirmed: false, "escape");
                break;
            case HookEventKind.Navigate when _focus && _phase == Phase.Open:
                MoveSelection(e.X);
                break;
            case HookEventKind.Confirm when _focus && _phase == Phase.Open:
                ConfirmFocused(_selected);
                break;
            case HookEventKind.Pick when _focus && _phase == Phase.Open:
                if (e.X - 1 < _model!.Slices.Count)
                {
                    SelectIndex(e.X - 1);
                    ConfirmFocused(e.X - 1);
                }

                break;
            case HookEventKind.Cycle when _focus && _phase == Phase.Open:
                var kinds = new[] { WheelKind.Convert, WheelKind.Tools, WheelKind.Actions };
                for (int step = 1; step < kinds.Length; step++)
                {
                    var next = kinds[(Array.IndexOf(kinds, _model!.Kind) + (step * e.X) + (kinds.Length * 2)) % kinds.Length];
                    if (!WheelBuilder.Build(next, _items, _engines, _gate).IsEmpty)
                    {
                        SwitchWheel(next);
                        break;
                    }
                }

                break;
            case HookEventKind.Click when _focus && _phase == Phase.Open:
                OnFocusedClick(e.X, e.Y);
                break;
        }
    }

    // ------------------------------------------------------------------ focus mode
    private void SelectIndex(int index)
    {
        if (_model is null || index == _selected)
        {
            return;
        }

        _selected = index;
        _window!.View.Select(index);
        _automation.Publish("selection", new { Index = index, Id = index >= 0 ? _model.Slices[index].Id : null });
    }

    /// <summary>Arrows walk the slices clockwise (Right/Down) or counter-clockwise (Left/Up).</summary>
    private void MoveSelection(int direction)
    {
        int n = _model!.Slices.Count;
        int index = _selected < 0 ? (direction > 0 ? 0 : n - 1) : (((_selected + direction) % n) + n) % n;
        SelectIndex(index);
    }

    private void ConfirmFocused(int index)
    {
        if (_model is not { } model || index < 0 || index >= model.Slices.Count)
        {
            return;
        }

        var slice = model.Slices[index];
        if (!slice.Enabled)
        {
            // "Como instalar": a disabled slice opens the installation page of what it is missing.
            if (slice.MissingEngines.Select(EngineInfo.InstallUrl).FirstOrDefault(u => u is not null) is { } url)
            {
                Close(confirmed: false, "install-help");
                Settings.SystemIntegration.OpenUrl(url);
            }

            return;
        }

        var paths = _focusPaths;
        _automation.Publish("drop", new { Id = slice.Id, Index = index, Paths = paths });
        Close(confirmed: true, "enter");
        var choice = new WheelChoice(slice, model, paths, FromVirtualSource: false);
        _dispatcher!.BeginInvoke(DispatcherPriority.Normal, () => _executor.Execute(choice));
    }

    private void OnFocusedClick(int x, int y)
    {
        var bounds = _window!.BoundsPx;
        bool inside = x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom;
        int index = inside ? _window.SliceAt(x, y, _model!.Slices.Count) : -1;
        if (index >= 0)
        {
            SelectIndex(index);
            ConfirmFocused(index);
        }
        else
        {
            Close(confirmed: false, inside ? "dead-zone" : "click-outside");
        }
    }

    private void BeginProbe(WheelKind kind)
    {
        _tapClock.Restart();
        _requested = kind;
        _tapPoint = ScreenInfo.CursorPosition();
        _phase = Phase.Probing;
        _catcher!.Show();
        InputInjector.NudgeMouse();
        _probeTimer.Start();
        _wiggleTimer.Start();
        _automation.Publish("probe", new { Kind = kind.ToString(), X = _tapPoint.X, Y = _tapPoint.Y });
    }

    private void OnProbeTimeout()
    {
        _probeTimer.Stop();
        if (_phase == Phase.Probing)
        {
            EndProbe("timeout");
        }
    }

    private void EndProbe(string reason)
    {
        _probeTimer.Stop();
        _wiggleTimer.Stop();
        _catcher?.Hide();
        _phase = Phase.Idle;
        _logger.LogDebug("Probe ended without a file drag ({Reason})", reason);
        _automation.Publish("probe-ended", new { Reason = reason });
    }

    // ------------------------------------------------------------------ drop target
    public bool OnDragEnter(DropPayload payload, ComDataObject data, int x, int y)
    {
        if (_phase == Phase.Open)
        {
            return true;
        }

        if (_phase != Phase.Probing)
        {
            return false;
        }

        _probeTimer.Stop();
        _wiggleTimer.Stop();
        if (!payload.HasFiles)
        {
            EndProbe("no-files");
            return false;
        }

        _items = payload.Entries.Select(e => FileClassifier.Classify(e.Name, e.IsDirectory)).ToList();
        var model = WheelBuilder.Build(_requested, _items, _engines, _gate);
        if (model.IsEmpty)
        {
            EndProbe("empty-wheel");
            return false;
        }

        ShowWheel(model);
        return true;
    }

    public DropEffect OnDragOver(int x, int y, DropEffect allowed)
    {
        if (_phase != Phase.Open || _model is null)
        {
            return DropEffect.None;
        }

        int index = _window!.SliceAt(x, y, _model.Slices.Count);
        return index >= 0 && _model.Slices[index].Enabled ? DropEffect.Copy : DropEffect.None;
    }

    public void OnDragLeave()
    {
        if (_phase == Phase.Open)
        {
            // OLE calls DragLeave instead of Drop when the last DragOver answered None (dead zone or disabled slice).
            var (cx, cy) = ScreenInfo.CursorPosition();
            int index = _model is null ? -1 : _window!.SliceAt(cx, cy, _model.Slices.Count);
            string reason = _hook.IsArmed ? "drag-leave" : index < 0 ? "dead-zone" : _model!.Slices[index].Enabled ? "drag-leave" : "disabled-slice";
            Close(confirmed: false, reason);
        }
        else if (_phase == Phase.Probing)
        {
            EndProbe("drag-leave");
        }
    }

    public DropEffect OnDrop(DropPayload payload, ComDataObject data, int x, int y, DropEffect allowed)
    {
        _dropGraceTimer.Stop();
        if (_phase != Phase.Open || _model is null)
        {
            return DropEffect.None;
        }

        int index = _window!.SliceAt(x, y, _model.Slices.Count);
        var model = _model;
        if (index < 0 || !model.Slices[index].Enabled)
        {
            Close(confirmed: false, index < 0 ? "dead-zone" : "disabled-slice");
            return DropEffect.None;
        }

        var slice = model.Slices[index];
        IReadOnlyList<string> paths;
        try
        {
            paths = payload.IsVirtual
                ? payload.Materialize(data, Path.Combine(AppPaths.Incoming, Guid.NewGuid().ToString("N")[..8]))
                : payload.Paths;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the dropped virtual files");
            Close(confirmed: false, "virtual-read-failed");
            _ = GlobalExceptionHandler.ShowFriendlyDialogAsync(ex.ToString());
            return DropEffect.None;
        }

        _automation.Publish("drop", new { Id = slice.Id, Index = index, Paths = paths });
        Close(confirmed: true, "drop");
        var choice = new WheelChoice(slice, model, paths, payload.IsVirtual);
        // Leave the OLE call quickly; run the slice right after.
        _dispatcher!.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            try
            {
                _executor.Execute(choice);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Slice {Slice} failed to start", slice.Id);
                _ = GlobalExceptionHandler.ShowFriendlyDialogAsync(ex.ToString());
            }
        });
        return DropEffect.Copy;
    }

    // ------------------------------------------------------------------ wheel
    private void ShowWheel(WheelModel model)
    {
        _model = model;
        _selected = -1;
        _phase = Phase.Open;
        _hook.WheelOpen = true;
        _closeGeneration++;
        var metrics = WheelMetrics.For(_settings.Current.Appearance.WheelSize);
        _window!.Place(_tapPoint, metrics, clickThrough: !_focus);
        var palette = CurrentPalette();
        var backdrop = CaptureBackdrop(palette.Style, _window.BoundsPx);
        _window.View.Open(model, metrics, palette, backdrop, AnimationsEnabled());
        _window.Show();
        StartRendering();
        long elapsed = _tapClock.ElapsedMilliseconds;
        _logger.LogInformation("Wheel {Kind} shown {Elapsed} ms after tap with {Count} slices: {Slices}", model.Kind, elapsed, model.Slices.Count,
            string.Join(",", model.Slices.Select(s => s.Id)));
        _automation.Publish("wheel-shown", new
        {
            Kind = model.Kind.ToString(),
            Slices = model.Slices.Select(s => s.Id).ToArray(),
            Enabled = model.Slices.Select(s => s.Enabled).ToArray(),
            CenterX = _window.CenterPx.X,
            CenterY = _window.CenterPx.Y,
            InnerRadius = metrics.DeadZoneRadius * _window.PixelScale,
            OuterRadius = metrics.SliceOuterRadius * _window.PixelScale,
            ElapsedMs = elapsed,
        });
        WheelShown?.Invoke(model);
    }

    private void SwitchWheel(WheelKind kind)
    {
        if (_model is null || _model.Kind == kind)
        {
            return;
        }

        var model = WheelBuilder.Build(kind, _items, _engines, _gate);
        if (model.IsEmpty || model.Kind == _model.Kind)
        {
            return;
        }

        _model = model;
        _selected = -1;
        _window!.View.SwitchTo(model);
        _automation.Publish("wheel-switched", new { Kind = model.Kind.ToString(), Slices = model.Slices.Select(s => s.Id).ToArray() });
    }

    private void Close(bool confirmed, string reason)
    {
        _dropGraceTimer.Stop();
        StopRendering();
        _phase = Phase.Idle;
        _hook.WheelOpen = false;
        _hook.FocusMode = false;
        _focus = false;
        _catcher?.Hide();
        _model = null;
        if (!confirmed)
        {
            _automation.Publish("cancel", new { Reason = reason });
        }

        if (_window is { } window)
        {
            // The window stays up while the exit animation plays; a wheel opened meanwhile bumps the generation.
            int generation = ++_closeGeneration;
            void Hide()
            {
                if (generation == _closeGeneration && _phase != Phase.Open)
                {
                    window.Hide();
                    var s = window.View.Stats.Session();
                    _logger.LogInformation("Wheel frames: {Frames} at {Fps:F0} fps avg (avg {Avg:F1} ms, p95 {P95:F1} ms, max {Max:F1} ms, handler {Handler:F2} ms)",
                        s.Frames, s.AverageFps, s.AverageMs, s.P95Ms, s.MaxMs, s.AverageHandlerMs);
                    _automation.Publish("frames", new { s.Frames, s.AverageFps, s.AverageMs, s.P95Ms, s.MaxMs, s.AverageHandlerMs });
                }
            }

            if (confirmed)
            {
                window.View.Confirm(Hide);
            }
            else
            {
                window.View.Cancel(Hide);
            }
        }

        _logger.LogDebug("Wheel closed ({Reason})", reason);
    }

    /// <summary>
    /// <c>--perf-test</c>: shows the real wheel at the cursor for each style × theme, changes the selection
    /// every 90 ms, switches wheels and confirms, and returns the frame statistics (docs/perf.md).
    /// </summary>
    public async Task<IReadOnlyList<(string Variant, SessionSummary Summary)>> RunPerfTestAsync()
    {
        var results = new List<(string, SessionSummary)>();
        var convert = WheelBuilder.Build(WheelKind.Convert, [FileClassifier.Classify("foto.jpg", false)], new AllEnginesAvailable());
        var tools = WheelBuilder.Build(WheelKind.Tools, [FileClassifier.Classify("clip.mp4", false)], new AllEnginesAvailable());
        var metrics = WheelMetrics.For(_settings.Current.Appearance.WheelSize);
        var position = ScreenInfo.CursorPosition();
        foreach (var style in Enum.GetValues<WheelStyle>())
        {
            foreach (bool dark in new[] { false, true })
            {
                var window = _window!;
                window.Place(position, metrics, clickThrough: true);
                var palette = WheelPalette.For(style, dark, AccentColor());
                var backdrop = CaptureBackdrop(style, window.BoundsPx);
                window.View.Open(convert, metrics, palette, backdrop, animate: true);
                window.Show();
                await Task.Delay(350);
                window.View.Stats.ResetSession();
                for (int i = 0; i < 24; i++)
                {
                    window.View.Select(i % convert.Slices.Count);
                    await Task.Delay(90);
                }

                window.View.SwitchTo(tools);
                for (int i = 0; i < 18; i++)
                {
                    window.View.Select((i * 2) % tools.Slices.Count);
                    await Task.Delay(90);
                }

                var closed = new TaskCompletionSource();
                window.View.Confirm(() => closed.TrySetResult());
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
                window.Hide();
                var summary = window.View.Stats.Session();
                string variant = $"{style}/{(dark ? "dark" : "light")}";
                _logger.LogInformation("Perf {Variant}: {Frames} frames, {Fps:F1} fps avg, avg {Avg:F2} ms, p95 {P95:F2} ms, max {Max:F2} ms, handler {Handler:F3} ms",
                    variant, summary.Frames, summary.AverageFps, summary.AverageMs, summary.P95Ms, summary.MaxMs, summary.AverageHandlerMs);
                results.Add((variant, summary));
                await Task.Delay(200);
            }
        }

        return results;
    }

    /// <summary>Ctrl+Shift+F12: frame-time overlay on the wheel.</summary>
    public void ToggleFrameStats()
    {
        if (_window is not null)
        {
            _window.View.ShowStats = !_window.View.ShowStats;
            _logger.LogInformation("Frame-time overlay {State}", _window.View.ShowStats ? "on" : "off");
        }
    }

    private WheelPalette CurrentPalette()
    {
        var appearance = _settings.Current.Appearance;
        return WheelPalette.For(appearance.WheelStyle, WheelPalette.IsDark(_settings.Current.General.Theme), AccentColor()) with
        {
            FormatColors = appearance.FormatColors,
        };
    }

    /// <summary>The screen behind the wheel (before it is shown): blurred for frosted glass, sharp for liquid glass.</summary>
    private static System.Windows.Media.Imaging.BitmapSource? CaptureBackdrop(WheelStyle style, PixelRect bounds) => style switch
    {
        WheelStyle.Glass => BackdropCapture.Capture(bounds),
        WheelStyle.Liquid => BackdropCapture.CaptureSharp(bounds),
        _ => null,
    };

    private bool AnimationsEnabled() => _settings.Current.Appearance.Animations switch
    {
        AnimationPreference.Full => true,
        AnimationPreference.Reduced => false,
        _ => ScreenInfo.AnimationsEnabled(),
    };

    private void StartRendering()
    {
        if (!_rendering)
        {
            _rendering = true;
            CompositionTarget.Rendering += OnFrame;
        }
    }

    private void StopRendering()
    {
        if (_rendering)
        {
            _rendering = false;
            CompositionTarget.Rendering -= OnFrame;
        }
    }

    /// <summary>Per frame: selection follows the cursor angle (works even outside the outer radius).</summary>
    private void OnFrame(object? sender, EventArgs e)
    {
        if (_phase != Phase.Open || _model is null)
        {
            return;
        }

        var (x, y) = ScreenInfo.CursorPosition();
        if (_focus)
        {
            // Keyboard selection stays until the mouse actually moves.
            if ((x, y) == _lastCursor)
            {
                return;
            }

            _lastCursor = (x, y);
        }

        int index = _window!.SliceAt(x, y, _model.Slices.Count);
        if (index != _selected)
        {
            _selected = index;
            _window.View.Select(index);
            _automation.Publish("selection", new { Index = index, Id = index >= 0 ? _model.Slices[index].Id : null });
        }
    }

    private Color AccentColor()
    {
        string? custom = _settings.Current.Appearance.AccentColor;
        if (custom is not null && ColorConverter.ConvertFromString(custom) is Color c)
        {
            return c;
        }

        return Wpf.Ui.Appearance.ApplicationAccentColorManager.GetColorizationColor();
    }

    public void Dispose()
    {
        StopRendering();
        _hook.Dispose();
        _catcher?.Dispose();
        _window?.Close();
    }
}

/// <summary>Used only to pre-render the wheel at startup without triggering engine probes on the UI thread.</summary>
internal sealed class AllEnginesAvailable : IEngineAvailability
{
    public EngineStatus GetStatus(EngineId id) => new(id, EngineState.BuiltIn);
}
