using System.Runtime.InteropServices;
using Ciranda.Interop.Native;
using Microsoft.Extensions.Logging;
using static Ciranda.Interop.Native.NativeMethods;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace Ciranda.Interop.Drop;

[Flags]
public enum DropEffect
{
    None = 0,
    Copy = 1,
    Move = 2,
    Link = 4,
}

/// <summary>Callbacks from the drop catcher (all on the UI thread that created it).</summary>
public interface IDropCatcherSink
{
    /// <summary>A drag entered the catcher. Return false to reject (non-file drags).</summary>
    bool OnDragEnter(DropPayload payload, ComDataObject data, int x, int y);

    /// <summary>Cursor feedback for the current position (physical pixels).</summary>
    DropEffect OnDragOver(int x, int y, DropEffect allowed);

    void OnDragLeave();

    /// <summary>The user released the button. Return the effect performed (never Move: the source must keep the original).</summary>
    DropEffect OnDrop(DropPayload payload, ComDataObject data, int x, int y, DropEffect allowed);
}

/// <summary>
/// An invisible but hit-testable (layered, alpha = 1) Win32 window that covers the whole virtual screen while
/// the wheel is up and registers an OLE drop target. Covering everything means the drop always lands on
/// Ciranda — selection works by angle even far outside the wheel — and the drag source never sees a
/// different target (so it never moves or deletes the original).
/// </summary>
public sealed class DropCatcher : IDisposable
{
    private const string ClassName = "Ciranda.DropCatcher";
    private static WndProc? _wndProc;
    private readonly ILogger<DropCatcher> _logger;
    private readonly Target _target;
    private bool _visible;

    public DropCatcher(IDropCatcherSink sink, ILogger<DropCatcher> logger)
    {
        _logger = logger;
        RegisterClass();
        Handle = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
            ClassName, "Ciranda drop catcher", WS_POPUP,
            0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        if (Handle == IntPtr.Zero)
        {
            throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastPInvokeError()}");
        }

        // Alpha 1/255: invisible to the eye but still hit-testable (alpha 0 would be click-through).
        SetLayeredWindowAttributes(Handle, 0, 1, LWA_ALPHA);
        _target = new Target(sink, logger);
        // WPF initialises OLE lazily; RegisterDragDrop fails with E_OUTOFMEMORY until OleInitialize has run on this STA thread.
        int init = OleInitialize(IntPtr.Zero);
        if (init < 0)
        {
            throw new COMException("OleInitialize failed.", init);
        }

        int hr = RegisterDragDrop(Handle, _target);
        if (hr != 0)
        {
            throw new COMException("RegisterDragDrop failed. The UI thread must be STA with OLE initialized.", hr);
        }
    }

    public IntPtr Handle { get; }

    public bool IsVisible => _visible;

    /// <summary>Covers the entire virtual screen (all monitors) without activating.</summary>
    public void Show()
    {
        int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        SetWindowPos(Handle, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        _visible = true;
    }

    public void Hide()
    {
        if (_visible)
        {
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_HIDEWINDOW | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER);
            _visible = false;
        }
    }

    public void Dispose()
    {
        RevokeDragDrop(Handle);
        DestroyWindow(Handle);
    }

    private static void RegisterClass()
    {
        if (_wndProc is not null)
        {
            return;
        }

        _wndProc = (hwnd, msg, w, l) => DefWindowProcW(hwnd, msg, w, l);
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null),
            hbrBackground = GetStockObject(4), // BLACK_BRUSH
            lpszClassName = ClassName,
        };
        RegisterClassExW(ref wc);
    }

    private static (int X, int Y) Unpack(long pt) => ((int)(pt & 0xFFFFFFFF), (int)(pt >> 32));

    /// <summary>The COM object OLE calls. Exceptions never cross the COM boundary.</summary>
    [ComVisible(true)]
    private sealed class Target(IDropCatcherSink sink, ILogger logger) : IOleDropTarget
    {
        private DropPayload _payload = DropPayload.Empty;

        public int DragEnter(ComDataObject pDataObj, int grfKeyState, long pt, ref int pdwEffect)
        {
            try
            {
                var (x, y) = Unpack(pt);
                _payload = DropPayload.Read(pDataObj);
                bool accept = sink.OnDragEnter(_payload, pDataObj, x, y);
                pdwEffect = accept ? (int)Choose(sink.OnDragOver(x, y, (DropEffect)pdwEffect), (DropEffect)pdwEffect) : 0;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "DragEnter failed");
                pdwEffect = 0;
            }

            return 0;
        }

        public int DragOver(int grfKeyState, long pt, ref int pdwEffect)
        {
            try
            {
                var (x, y) = Unpack(pt);
                pdwEffect = _payload.HasFiles ? (int)Choose(sink.OnDragOver(x, y, (DropEffect)pdwEffect), (DropEffect)pdwEffect) : 0;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "DragOver failed");
                pdwEffect = 0;
            }

            return 0;
        }

        public int DragLeave()
        {
            try
            {
                _payload = DropPayload.Empty;
                sink.OnDragLeave();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "DragLeave failed");
            }

            return 0;
        }

        public int Drop(ComDataObject pDataObj, int grfKeyState, long pt, ref int pdwEffect)
        {
            try
            {
                var (x, y) = Unpack(pt);
                var payload = _payload.HasFiles ? _payload : DropPayload.Read(pDataObj);
                _payload = DropPayload.Empty;
                pdwEffect = (int)Choose(sink.OnDrop(payload, pDataObj, x, y, (DropEffect)pdwEffect), (DropEffect)pdwEffect);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Drop failed");
                pdwEffect = 0;
            }

            return 0;
        }

        /// <summary>Never report Move: Explorer would delete the original after an optimized move.</summary>
        private static DropEffect Choose(DropEffect wanted, DropEffect allowed)
        {
            if (wanted == DropEffect.None)
            {
                return DropEffect.None;
            }

            if (allowed.HasFlag(DropEffect.Copy))
            {
                return DropEffect.Copy;
            }

            return allowed.HasFlag(DropEffect.Link) ? DropEffect.Link : DropEffect.None;
        }
    }
}
