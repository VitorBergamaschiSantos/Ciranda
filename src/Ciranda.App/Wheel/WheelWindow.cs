using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Ciranda.Interop.Display;

namespace Ciranda.App.Wheel;

/// <summary>
/// The per-pixel-alpha overlay that shows the wheel. It is created at startup and kept hidden so it can
/// appear in well under 50 ms. In drag mode it is click-through (the DropCatcher underneath receives the
/// drop); in focus mode (global shortcut) it takes keyboard focus.
/// </summary>
public sealed class WheelWindow : Window
{
    private readonly WheelView _view = new();
    private IntPtr _hwnd;
    private (int X, int Y) _desiredTopLeft;
    private (int W, int H) _desiredSize;

    static WheelWindow()
    {
        // Only the wheel may be visible: nothing (a theme manager included) can give the overlay a background.
        BackgroundProperty.OverrideMetadata(typeof(WheelWindow), new FrameworkPropertyMetadata(Brushes.Transparent, null, (_, _) => Brushes.Transparent));
    }

    public WheelWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Title = "Ciranda";
        Content = _view;
        Focusable = true;
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ScreenInfo.MakeOverlay(_hwnd, clickThrough: true);
        };
        DpiChanged += (_, _) => ApplyBounds();
    }

    public WheelView View => _view;

    public IntPtr Handle => _hwnd;

    /// <summary>Wheel centre on screen in physical pixels (after clamping to the work area).</summary>
    public (int X, int Y) CenterPx { get; private set; }

    /// <summary>Physical pixels per DIP on the monitor that shows the wheel.</summary>
    public double PixelScale { get; private set; } = 1;

    /// <summary>The window rectangle in physical pixels (what the glass style captures behind the wheel).</summary>
    public PixelRect BoundsPx => new(_desiredTopLeft.X, _desiredTopLeft.Y, _desiredTopLeft.X + _desiredSize.W, _desiredTopLeft.Y + _desiredSize.H);

    public WheelMetrics Metrics { get; private set; } = WheelMetrics.For(Core.Settings.WheelSize.Medium);

    /// <summary>Creates the HWND and renders once while invisible, so the first real show is fast.</summary>
    public void Prewarm(IntPtr owner)
    {
        var helper = new WindowInteropHelper(this) { Owner = owner };
        helper.EnsureHandle();
        Left = -10000;
        Top = -10000;
        Opacity = 0;
        Show();
        UpdateLayout();
        Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
        Hide();
        Opacity = 1;
        _view.Stop();
    }

    /// <summary>Positions the window so the wheel centre is at <paramref name="cursorPx"/> (clamped to the monitor's work area).</summary>
    public void Place((int X, int Y) cursorPx, WheelMetrics metrics, bool clickThrough)
    {
        Metrics = metrics;
        var monitor = ScreenInfo.MonitorAt(cursorPx.X, cursorPx.Y);
        PixelScale = monitor.Scale;
        int radius = (int)Math.Ceiling((metrics.DiskRadius + metrics.PopOut + 4) * monitor.Scale);
        int caption = (int)Math.Ceiling(metrics.CaptionHeight * monitor.Scale);
        CenterPx = ScreenInfo.ClampCenter(cursorPx.X, cursorPx.Y, monitor.WorkArea, radius, caption);

        Width = metrics.WindowWidth;
        Height = metrics.WindowHeight;
        _desiredSize = ((int)Math.Round(metrics.WindowWidth * monitor.Scale), (int)Math.Round(metrics.WindowHeight * monitor.Scale));
        _desiredTopLeft = (
            CenterPx.X - (int)Math.Round(metrics.Center.X * monitor.Scale),
            CenterPx.Y - (int)Math.Round(metrics.Center.Y * monitor.Scale));
        if (_hwnd != IntPtr.Zero)
        {
            ScreenInfo.MakeOverlay(_hwnd, clickThrough);
        }

        ApplyBounds();
    }

    private void ApplyBounds()
    {
        if (_hwnd != IntPtr.Zero && _desiredSize.W > 0)
        {
            ScreenInfo.SetBounds(_hwnd, _desiredTopLeft.X, _desiredTopLeft.Y, _desiredSize.W, _desiredSize.H);
        }
    }

    /// <summary>Slice index for a screen point (physical px): by angle, −1 inside the dead zone.</summary>
    public int SliceAt(int x, int y, int sliceCount) =>
        Core.Wheel.WheelMath.IndexAt(x - CenterPx.X, y - CenterPx.Y, sliceCount, Metrics.DeadZoneRadius * PixelScale);
}
