using System.Runtime.InteropServices;
using static Ciranda.Interop.Native.NativeMethods;

namespace Ciranda.Interop.Input;

/// <summary>SendInput helpers. Everything Ciranda injects carries <see cref="Marker"/> so its own hooks ignore it.</summary>
public static class InputInjector
{
    /// <summary>"CIRA" — placed in dwExtraInfo of every injected event.</summary>
    public static readonly UIntPtr Marker = new(0x43495241);

    private static readonly int InputSize = Marshal.SizeOf<INPUT>();

    /// <summary>A 0-pixel relative move: makes the OLE drag loop re-evaluate the drop target under the cursor.</summary>
    public static void NudgeMouse()
    {
        Send([MouseMove(0, 0)]);
    }

    /// <summary>Moves 1 px away and back (fallback when a 0-px move did not trigger DragEnter).</summary>
    public static void WiggleMouse()
    {
        Send([MouseMove(1, 0), MouseMove(-1, 0)]);
    }

    public static void KeyDown(int vk) => Send([Key(vk, up: false)]);

    public static void KeyUp(int vk) => Send([Key(vk, up: true)]);

    /// <summary>Sends a sequence of key transitions atomically (used to re-inject a swallowed modifier before the key that followed it).</summary>
    public static void Keys(params (int Vk, bool Up)[] keys) => Send(keys.Select(k => Key(k.Vk, k.Up)).ToArray());

    internal static INPUT MouseMove(int dx, int dy) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = MOUSEEVENTF_MOVE, dwExtraInfo = Marker } },
    };

    internal static INPUT Key(int vk, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = (ushort)vk,
                dwFlags = (up ? KEYEVENTF_KEYUP : 0) | (HotkeyKeys.IsExtended(vk) ? KEYEVENTF_EXTENDEDKEY : 0),
                dwExtraInfo = Marker,
            },
        },
    };

    private static void Send(INPUT[] inputs)
    {
        if (inputs.Length > 0)
        {
            SendInput((uint)inputs.Length, inputs, InputSize);
        }
    }
}
