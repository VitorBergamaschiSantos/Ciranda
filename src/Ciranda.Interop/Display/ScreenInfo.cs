using System.Runtime.InteropServices;
using static Ciranda.Interop.Native.NativeMethods;

namespace Ciranda.Interop.Display;

/// <summary>A rectangle in physical pixels.</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;
}

/// <summary>Monitor under a point: work area in physical pixels and its effective DPI scale.</summary>
public readonly record struct MonitorArea(PixelRect Bounds, PixelRect WorkArea, double Scale);

public static class ScreenInfo
{
    public static (int X, int Y) CursorPosition()
    {
        GetCursorPos(out var p);
        return (p.X, p.Y);
    }

    public static MonitorArea MonitorAt(int x, int y)
    {
        IntPtr monitor = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(monitor, ref info);
        double scale = 1.0;
        if (GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
        {
            scale = dpiX / 96.0;
        }

        return new MonitorArea(
            new PixelRect(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom),
            new PixelRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom),
            scale);
    }

    /// <summary>Windows "Show animations in Windows" (SPI_GETCLIENTAREAANIMATION).</summary>
    public static bool AnimationsEnabled()
    {
        return !SystemParametersInfoBool(SPI_GETCLIENTAREAANIMATION, 0, out bool enabled, 0) || enabled;
    }

    /// <summary>
    /// Moves a wheel centre inside the work area so a disk of <paramref name="radius"/> (plus
    /// <paramref name="bottomExtra"/> for the caption) fits. Selection keeps using the returned centre.
    /// </summary>
    public static (int X, int Y) ClampCenter(int x, int y, PixelRect work, int radius, int bottomExtra)
    {
        int minX = work.Left + radius;
        int maxX = work.Right - radius;
        int minY = work.Top + radius;
        int maxY = work.Bottom - radius - bottomExtra;
        int cx = minX > maxX ? (work.Left + work.Right) / 2 : Math.Clamp(x, minX, maxX);
        int cy = minY > maxY ? (work.Top + work.Bottom) / 2 : Math.Clamp(y, minY, maxY);
        return (cx, cy);
    }

    public static void SetBounds(IntPtr hwnd, int x, int y, int width, int height) =>
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE);

    /// <summary>Adds WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW (+ WS_EX_TRANSPARENT when click-through) to a window.</summary>
    public static void MakeOverlay(IntPtr hwnd, bool clickThrough)
    {
        long ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        ex |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
        ex = clickThrough ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (IntPtr)ex);
    }

    public static bool IsProcessElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }
}
