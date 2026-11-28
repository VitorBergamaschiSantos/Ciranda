using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Ciranda.App.Infrastructure;
using Ciranda.App.Services;
using Ciranda.Core.Catalog;
using Ciranda.Core.Engines;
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

    public WheelController(LowLevelInputHook hook, SettingsService settings, IEngineAvailability engines, SliceExecutor executor,
        AutomationChannel automation, ILoggerFactory loggerFactory)
    {
        _hook = hook;
        _settings = settings;
        _engines = engines;
        _executor = executor;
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

    /// <summary>Creates the catcher and the hidden wheel window and starts listening. Call on the UI thread.</summary>
    public void Start()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _catcher = new DropCatcher(this, _loggerFactory.CreateLogger<DropCatcher>());
        _window = new WheelWindow();
        // Render a representative wheel once while invisible so the first real tap is not paying for JIT and first layout.
        var warmModel = WheelBuilder.Build(WheelKind.Convert, [FileClassifier.Classify("foto.jpg", false)], new AllEnginesAvailable());
        _window.View.SetModel(warmModel, WheelMetrics.For(_settings.Current.Appearance.WheelSize));
        _window.View.SetSelection(0);
        _window.Prewarm(_catcher.Handle);
        _ = _window.SliceAt(0, 0, warmModel.Slices.Count);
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
        var model = WheelBuilder.Build(_requested, _items, _engines);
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
        var metrics = WheelMetrics.For(_settings.Current.Appearance.WheelSize);
        _window!.Place(_tapPoint, metrics, clickThrough: true);
        _window.View.Accent = AccentColor();
        _window.View.SetModel(model, metrics);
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

        var model = WheelBuilder.Build(kind, _items, _engines);
        if (model.IsEmpty || model.Kind == _model.Kind)
        {
            return;
        }

        _model = model;
        _selected = -1;
        _window!.View.SetModel(model, _window.Metrics);
        _automation.Publish("wheel-switched", new { Kind = model.Kind.ToString(), Slices = model.Slices.Select(s => s.Id).ToArray() });
    }

    private void Close(bool confirmed, string reason)
    {
        _dropGraceTimer.Stop();
        StopRendering();
        _phase = Phase.Idle;
        _hook.WheelOpen = false;
        _window?.Hide();
        _catcher?.Hide();
        _model = null;
        if (!confirmed)
        {
            _automation.Publish("cancel", new { Reason = reason });
        }

        _logger.LogDebug("Wheel closed ({Reason})", reason);
    }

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
        int index = _window!.SliceAt(x, y, _model.Slices.Count);
        if (index != _selected)
        {
            _selected = index;
            _window.View.SetSelection(index);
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
