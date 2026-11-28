using System.Windows.Input;
using System.Windows.Interop;
using static Ciranda.Interop.Native.NativeMethods;

namespace Ciranda.Interop.Input;

/// <summary>System-wide shortcuts (RegisterHotKey) on a message-only window. Create on the UI thread.</summary>
public sealed class GlobalHotkeys : IDisposable
{
    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _callbacks = [];
    private int _nextId = 0xC100;

    public GlobalHotkeys()
    {
        _source = new HwndSource(new HwndSourceParameters("Ciranda.Hotkeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        _source.AddHook(WndProc);
    }

    /// <summary>Parses "Ctrl+Alt+Space" style gestures into RegisterHotKey modifiers and a virtual key.</summary>
    public static bool TryParse(string gesture, out uint modifiers, out int vk)
    {
        modifiers = 0;
        vk = 0;
        foreach (var part in gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control":
                    modifiers |= MOD_CONTROL;
                    break;
                case "alt":
                    modifiers |= MOD_ALT;
                    break;
                case "shift":
                    modifiers |= MOD_SHIFT;
                    break;
                case "win" or "windows":
                    modifiers |= MOD_WIN;
                    break;
                default:
                    if (!Enum.TryParse<Key>(part, ignoreCase: true, out var key))
                    {
                        return false;
                    }

                    vk = KeyInterop.VirtualKeyFromKey(key);
                    break;
            }
        }

        return vk != 0;
    }

    /// <summary>Registers a shortcut. Returns an id, or −1 when the gesture is invalid or taken by another app.</summary>
    public int Register(string gesture, Action callback)
    {
        if (!TryParse(gesture, out uint modifiers, out int vk))
        {
            return -1;
        }

        int id = _nextId++;
        if (!RegisterHotKey(_source.Handle, id, modifiers | MOD_NOREPEAT, (uint)vk))
        {
            return -1;
        }

        _callbacks[id] = callback;
        return id;
    }

    public void Unregister(int id)
    {
        if (_callbacks.Remove(id))
        {
            UnregisterHotKey(_source.Handle, id);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _callbacks.TryGetValue((int)wParam, out var callback))
        {
            handled = true;
            callback();
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (var id in _callbacks.Keys.ToList())
        {
            UnregisterHotKey(_source.Handle, id);
        }

        _callbacks.Clear();
        _source.Dispose();
    }
}
