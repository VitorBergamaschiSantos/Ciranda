using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Ciranda.Core.Wheel;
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
        Hide();
        Opacity = 1;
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
    public int SliceAt(int x, int y, int sliceCount)
    {
        return Core.Wheel.WheelMath.IndexAt(x - CenterPx.X, y - CenterPx.Y, sliceCount, Metrics.DeadZoneRadius * PixelScale);
    }
}

/// <summary>Simple wheel renderer (milestone 2): grey slices, labels, centre text and selection highlight.</summary>
public sealed class WheelView : FrameworkElement
{
    private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.ExtraBold, FontStretches.Normal);
    private WheelModel? _model;
    private WheelMetrics _metrics = WheelMetrics.For(Core.Settings.WheelSize.Medium);
    private int _selected = -1;

    public Color Accent { get; set; } = Color.FromRgb(0x00, 0x67, 0xC0);

    public WheelModel? Model => _model;

    public int Selected => _selected;

    public void SetModel(WheelModel model, WheelMetrics metrics)
    {
        _model = model;
        _metrics = metrics;
        _selected = -1;
        Width = metrics.WindowWidth;
        Height = metrics.WindowHeight;
        InvalidateVisual();
    }

    public void SetSelection(int index)
    {
        if (index != _selected)
        {
            _selected = index;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_model is null)
        {
            return;
        }

        var m = _metrics;
        var c = m.Center;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xE9, 0xEA, 0xEB)), null, c, m.DiskRadius, m.DiskRadius);
        int n = _model.Slices.Count;
        for (int i = 0; i < n; i++)
        {
            var slice = _model.Slices[i];
            var geometry = SliceGeometry.Create(c, m.SliceInnerRadius, m.SliceOuterRadius, i, n, m.Gap, m.CornerRadius);
            var fill = i == _selected && slice.Enabled ? new SolidColorBrush(Accent) : new SolidColorBrush(Color.FromRgb(0xD3, 0xD5, 0xD8));
            dc.PushOpacity(slice.Enabled ? 1 : 0.35);
            dc.DrawGeometry(fill, null, geometry);
            var text = new FormattedText(slice.Label, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace,
                (n > 8 ? 11 : 13) * m.Scale, i == _selected ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11)), dpi)
            {
                MaxTextWidth = (m.SliceOuterRadius - m.SliceInnerRadius) * 1.1,
                TextAlignment = TextAlignment.Center,
            };
            var p = SliceGeometry.LabelPoint(c, m.SliceInnerRadius, m.SliceOuterRadius, i, n);
            dc.DrawText(text, new Point(p.X - (text.MaxTextWidth / 2), p.Y - (text.Height / 2)));
            dc.Pop();
        }

        dc.DrawEllipse(Brushes.White, null, c, m.CenterRadius, m.CenterRadius);
        string center = _selected >= 0 ? _model.Slices[_selected].Label : _model.CenterText;
        var centerText = new FormattedText(center, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace,
            11 * m.Scale, Brushes.Black, dpi)
        {
            MaxTextWidth = m.CenterRadius * 1.8,
            MaxLineCount = 2,
            Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
        };
        dc.DrawText(centerText, new Point(c.X - (centerText.MaxTextWidth / 2), c.Y - (centerText.Height / 2)));
        if (_selected >= 0)
        {
            var caption = new FormattedText(_model.Slices[_selected].Caption, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12 * m.Scale, new SolidColorBrush(Color.FromRgb(0x6B, 0x6B, 0x6B)), dpi);
            dc.DrawText(caption, new Point(c.X - (caption.Width / 2), c.Y + m.DiskRadius + (10 * m.Scale)));
        }
    }
}
