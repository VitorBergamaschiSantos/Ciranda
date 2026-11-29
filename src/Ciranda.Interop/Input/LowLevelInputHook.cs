using Ciranda.Core.Catalog;
using Microsoft.Extensions.Logging;
using static Ciranda.Interop.Native.NativeMethods;

namespace Ciranda.Interop.Input;

public enum HookEventKind
{
    /// <summary>Left button held and moved past SM_CXDRAG/SM_CYDRAG: a drag is probably in progress.</summary>
    Armed,

    /// <summary>Left button released.</summary>
    Disarmed,

    /// <summary>A configured key was tapped while armed. <see cref="HookEvent.Wheel"/> says which wheel.</summary>
    Tap,

    /// <summary>Esc was pressed while the wheel is open (the key is NOT swallowed, so the drag source cancels too).</summary>
    Escape,

    /// <summary>Focus mode: an arrow key. <see cref="HookEvent.X"/> is +1 (Right/Down) or −1 (Left/Up).</summary>
    Navigate,

    /// <summary>Focus mode: Enter or Space.</summary>
    Confirm,

    /// <summary>Focus mode: a digit 1–9 (<see cref="HookEvent.X"/> is the number).</summary>
    Pick,

    /// <summary>Focus mode: Tab (<see cref="HookEvent.X"/> is −1 with Shift held) cycles the wheels.</summary>
    Cycle,

    /// <summary>Focus mode: left button pressed at (X, Y).</summary>
    Click,
}

/// <summary>An input event in physical screen coordinates.</summary>
public readonly record struct HookEvent(HookEventKind Kind, WheelKind Wheel, int X, int Y);

/// <summary>
/// Global low-level keyboard and mouse hooks on a dedicated thread with its own message loop. The callbacks
/// only run a tiny state machine (≪ 1 ms) and post events to the loop, which raises <see cref="Event"/>.
/// A watchdog reinstalls the hooks if Windows silently removes them (LowLevelHooksTimeout).
/// </summary>
public sealed unsafe class LowLevelInputHook : IDisposable
{
    private const uint MsgRaise = WM_APP + 1;
    private const uint MsgReinstall = WM_APP + 2;
    private const uint MsgReinject = WM_APP + 3;
    private const uint MsgReconcile = WM_APP + 4;
    private const uint PendingTimerId = 0xC1A;

    private readonly ILogger<LowLevelInputHook> _logger;
    private readonly HookProc _keyboardProc;
    private readonly HookProc _mouseProc;
    private readonly ManualResetEventSlim _started = new();
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private Timer? _watchdog;
    private int _lastCallbackTick;
    private long _reinstallCount;

    // Configuration (written by the UI thread, read by the hook thread).
    private volatile HotkeyMap _map = HotkeyMap.Default;
    private volatile int _tapTimeoutMs = 400;
    private volatile bool _paused;
    private volatile bool _wheelOpen;
    private volatile bool _focusMode;

    // Hook-thread state.
    private bool _leftDown;
    private int _downX;
    private int _downY;
    private volatile bool _armed;
    private int _dragCx = 4;
    private int _dragCy = 4;
    private int _pendingVk;
    private uint _pendingSince;
    private WheelKind _pendingKind;
    private UIntPtr _pendingTimer;
    private (int Vk, bool Up)[] _reinject = [];

    public LowLevelInputHook(ILogger<LowLevelInputHook> logger)
    {
        _logger = logger;
        _keyboardProc = KeyboardCallback;
        _mouseProc = MouseCallback;
    }

    /// <summary>Raised on the hook thread (outside the hook callback). Marshal to the UI thread before touching UI.</summary>
    public event Action<HookEvent>? Event;

    public bool IsArmed => _armed;

    public bool IsRunning => _keyboardHook != IntPtr.Zero && _mouseHook != IntPtr.Zero;

    public long ReinstallCount => Interlocked.Read(ref _reinstallCount);

    /// <summary>When true, taps and armed state are ignored entirely (tray "Pausar atalhos").</summary>
    public bool Paused
    {
        get => _paused;
        set => _paused = value;
    }

    /// <summary>Set by the UI while the wheel is visible so Esc is reported.</summary>
    public bool WheelOpen
    {
        get => _wheelOpen;
        set => _wheelOpen = value;
    }

    /// <summary>
    /// The wheel was opened without a drag (global shortcut, "Abrir arquivo…", context menu): arrows, Enter,
    /// Space, Esc, Tab and 1–9 go to the wheel (and are swallowed), and the wheel keys switch wheels.
    /// </summary>
    public bool FocusMode
    {
        get => _focusMode;
        set => _focusMode = value;
    }

    public void Configure(HotkeyMap map, int tapTimeoutMs)
    {
        _map = map;
        _tapTimeoutMs = Math.Clamp(tapTimeoutMs, 100, 2000);
    }

    public void Start()
    {
        if (_thread is not null)
        {
            return;
        }

        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "Ciranda.InputHook",
            Priority = ThreadPriority.Highest,
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _started.Wait(TimeSpan.FromSeconds(5));
        _watchdog = new Timer(_ => CheckAlive(), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
    }

    private void ThreadMain()
    {
        _threadId = GetCurrentThreadId();
        Install();
        _started.Set();
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            switch (msg.message)
            {
                case MsgRaise:
                    RaiseFromMessage(msg.wParam, msg.lParam);
                    break;
                case MsgReinstall:
                    Uninstall();
                    Install();
                    Interlocked.Increment(ref _reinstallCount);
                    _logger.LogWarning("Low-level hooks were reinstalled by the watchdog");
                    break;
                case MsgReinject:
                    if (_reinject.Length > 0)
                    {
                        InputInjector.Keys(_reinject);
                        _reinject = [];
                    }

                    break;
                case MsgReconcile:
                    Reconcile((int)msg.wParam);
                    break;
                case WM_TIMER when msg.wParam == (IntPtr)(long)(ulong)_pendingTimer:
                    OnPendingTimer();
                    break;
                default:
                    TranslateMessage(in msg);
                    DispatchMessageW(in msg);
                    break;
            }
        }

        Uninstall();
    }

    private void Install()
    {
        _dragCx = Math.Max(1, GetSystemMetrics(SM_CXDRAG));
        _dragCy = Math.Max(1, GetSystemMetrics(SM_CYDRAG));
        IntPtr module = GetModuleHandleW(null);
        _keyboardHook = SetWindowsHookExW(WH_KEYBOARD_LL, _keyboardProc, module, 0);
        _mouseHook = SetWindowsHookExW(WH_MOUSE_LL, _mouseProc, module, 0);
        Volatile.Write(ref _lastCallbackTick, Environment.TickCount);
        if (_keyboardHook == IntPtr.Zero || _mouseHook == IntPtr.Zero)
        {
            _logger.LogError("SetWindowsHookEx failed (keyboard={Keyboard}, mouse={Mouse}, error={Error})",
                _keyboardHook, _mouseHook, System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
        }
        else
        {
            _logger.LogInformation("Low-level hooks installed (drag threshold {Cx}x{Cy})", _dragCx, _dragCy);
        }
    }

    private void Uninstall()
    {
        if (_keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }

        if (_mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }

    // ------------------------------------------------------------------ callbacks (must stay tiny)
    private IntPtr KeyboardCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            Volatile.Write(ref _lastCallbackTick, Environment.TickCount);
            var k = (KBDLLHOOKSTRUCT*)lParam;
            if (k->dwExtraInfo != InputInjector.Marker && !_paused && HandleKey((int)k->vkCode, (k->flags & LLKHF_UP) != 0, k->time))
            {
                return 1; // swallow
            }
        }

        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private IntPtr MouseCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            Volatile.Write(ref _lastCallbackTick, Environment.TickCount);
            var m = (MSLLHOOKSTRUCT*)lParam;
            if (m->dwExtraInfo != InputInjector.Marker)
            {
                HandleMouse((int)wParam, m->pt.X, m->pt.Y);
            }
        }

        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    /// <summary>Returns true to swallow the key event.</summary>
    private bool HandleKey(int vk, bool isUp, uint time)
    {
        if (_focusMode && FocusKey(vk, isUp))
        {
            return true;
        }

        if (!isUp)
        {
            if (vk == HotkeyKeys.VK_ESCAPE && _wheelOpen)
            {
                Post(HookEventKind.Escape, default, 0, 0);
                return false;
            }

            if (_pendingVk != 0)
            {
                if (vk == _pendingVk)
                {
                    // Auto-repeat while undecided: still a tap candidate until the timeout.
                    if (unchecked(time - _pendingSince) > (uint)_tapTimeoutMs)
                    {
                        ConvertPendingToHold();
                        return false;
                    }

                    return true;
                }

                // Another key in between: not a tap. Replay the swallowed modifier, then this key, in order.
                _reinject = [(_pendingVk, false), (vk, false)];
                ClearPending();
                PostThreadMessageW(_threadId, MsgReinject, IntPtr.Zero, IntPtr.Zero);
                return true;
            }

            if ((_armed || _focusMode) && _map.TryGet(vk, out var kind))
            {
                _pendingVk = vk;
                _pendingKind = kind;
                _pendingSince = time;
                _pendingTimer = SetTimer(IntPtr.Zero, PendingTimerId, (uint)_tapTimeoutMs + 15, IntPtr.Zero);
                return true;
            }

            return false;
        }

        if (_pendingVk != 0 && vk == _pendingVk)
        {
            bool isTap = unchecked(time - _pendingSince) <= (uint)_tapTimeoutMs;
            var kind = _pendingKind;
            ClearPending();
            if (isTap)
            {
                Post(HookEventKind.Tap, kind, 0, 0);
                PostThreadMessageW(_threadId, MsgReconcile, vk, IntPtr.Zero);
            }
            else
            {
                // Held past the timeout without the timer firing: give the system the full press.
                _reinject = [(vk, false), (vk, true)];
                PostThreadMessageW(_threadId, MsgReinject, IntPtr.Zero, IntPtr.Zero);
            }

            return true;
        }

        return false;
    }

    /// <summary>Focus mode keys; returns true when the key belongs to the wheel.</summary>
    private bool FocusKey(int vk, bool isUp)
    {
        const int VkTab = 0x09, VkReturn = 0x0D, VkSpace = 0x20, VkLeft = 0x25, VkUp = 0x26, VkRight = 0x27, VkDown = 0x28, Vk1 = 0x31, Vk9 = 0x39, VkNumpad1 = 0x61, VkNumpad9 = 0x69;
        bool mine = vk is VkTab or VkReturn or VkSpace or VkLeft or VkUp or VkRight or VkDown or HotkeyKeys.VK_ESCAPE
            or (>= Vk1 and <= Vk9) or (>= VkNumpad1 and <= VkNumpad9);
        if (!mine || isUp)
        {
            return mine;
        }

        switch (vk)
        {
            case VkLeft or VkUp:
                Post(HookEventKind.Navigate, default, -1, 0);
                break;
            case VkRight or VkDown:
                Post(HookEventKind.Navigate, default, 1, 0);
                break;
            case VkReturn or VkSpace:
                Post(HookEventKind.Confirm, default, 0, 0);
                break;
            case HotkeyKeys.VK_ESCAPE:
                Post(HookEventKind.Escape, default, 0, 0);
                break;
            case VkTab:
                Post(HookEventKind.Cycle, default, (GetAsyncKeyState(HotkeyKeys.VK_SHIFT) & 0x8000) != 0 ? -1 : 1, 0);
                break;
            case >= Vk1 and <= Vk9:
                Post(HookEventKind.Pick, default, vk - Vk1 + 1, 0);
                break;
            default:
                Post(HookEventKind.Pick, default, vk - VkNumpad1 + 1, 0);
                break;
        }

        return true;
    }

    private void HandleMouse(int message, int x, int y)
    {
        if (_focusMode && message == WM_LBUTTONDOWN)
        {
            Post(HookEventKind.Click, default, x, y);
        }

        switch (message)
        {
            case WM_LBUTTONDOWN:
                _leftDown = true;
                _downX = x;
                _downY = y;
                break;
            case WM_MOUSEMOVE:
                if (_leftDown && !_armed && !_paused && (Math.Abs(x - _downX) > _dragCx || Math.Abs(y - _downY) > _dragCy))
                {
                    _armed = true;
                    Post(HookEventKind.Armed, default, x, y);
                }

                break;
            case WM_LBUTTONUP:
                _leftDown = false;
                if (_pendingVk != 0)
                {
                    // Dropped while a modifier was still down: the user is holding it, let the system see it.
                    ConvertPendingToHold();
                }

                if (_armed)
                {
                    _armed = false;
                    Post(HookEventKind.Disarmed, default, x, y);
                }

                break;
        }
    }

    private void ConvertPendingToHold()
    {
        _reinject = [(_pendingVk, false)];
        ClearPending();
        PostThreadMessageW(_threadId, MsgReinject, IntPtr.Zero, IntPtr.Zero);
    }

    private void ClearPending()
    {
        _pendingVk = 0;
        if (_pendingTimer != UIntPtr.Zero)
        {
            KillTimer(IntPtr.Zero, _pendingTimer);
            _pendingTimer = UIntPtr.Zero;
        }
    }

    private void OnPendingTimer()
    {
        if (_pendingVk != 0 && unchecked((uint)Environment.TickCount - _pendingSince) >= (uint)_tapTimeoutMs)
        {
            ConvertPendingToHold();
        }
    }

    /// <summary>After a swallowed tap, make sure Windows does not believe the key is still down.</summary>
    private static void Reconcile(int vk)
    {
        int generic = HotkeyKeys.Generic(vk);
        if ((GetAsyncKeyState(vk) & 0x8000) != 0 || (GetAsyncKeyState(generic) & 0x8000) != 0)
        {
            InputInjector.KeyUp(vk);
        }
    }

    private void Post(HookEventKind kind, WheelKind wheel, int x, int y)
    {
        IntPtr w = (IntPtr)(((int)kind << 8) | (int)wheel);
        IntPtr l = (IntPtr)(((long)y << 32) | (uint)x);
        PostThreadMessageW(_threadId, MsgRaise, w, l);
    }

    private void RaiseFromMessage(IntPtr wParam, IntPtr lParam)
    {
        int w = (int)wParam;
        long l = (long)lParam;
        var evt = new HookEvent((HookEventKind)(w >> 8), (WheelKind)(w & 0xFF), (int)(l & 0xFFFFFFFF), (int)(l >> 32));
        try
        {
            Event?.Invoke(evt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Hook event handler threw for {Event}", evt);
        }
    }

    // ------------------------------------------------------------------ watchdog
    private void CheckAlive()
    {
        if (_threadId == 0)
        {
            return;
        }

        var info = new LASTINPUTINFO { cbSize = (uint)sizeof(LASTINPUTINFO) };
        if (!GetLastInputInfo(ref info))
        {
            return;
        }

        int lastCallback = Volatile.Read(ref _lastCallbackTick);
        // Input reached the system well after our last callback: Windows removed (or skipped) our hooks.
        if (unchecked((int)info.dwTime - lastCallback) > 1500)
        {
            Volatile.Write(ref _lastCallbackTick, Environment.TickCount);
            PostThreadMessageW(_threadId, MsgReinstall, IntPtr.Zero, IntPtr.Zero);
        }
    }

    /// <summary>Test hook: simulates Windows silently removing the hooks.</summary>
    internal void SimulateHookLoss()
    {
        if (_keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHook);
        }

        if (_mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
        }
    }

    public void Dispose()
    {
        _watchdog?.Dispose();
        if (_threadId != 0)
        {
            PostThreadMessageW(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread?.Join(TimeSpan.FromSeconds(2));
        }

        _started.Dispose();
    }
}
