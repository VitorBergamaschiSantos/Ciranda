using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Ciranda.Core.Tools;
using Image = System.Windows.Controls.Image;
using Path = System.Windows.Shapes.Path;

namespace Ciranda.App.Tools;

/// <summary>
/// Shows an image fitted to the available space with an overlay canvas whose coordinates are the ORIGINAL image
/// pixels (the displayed bitmap may be a downscaled preview). Overlays use <see cref="LineWidth"/> to keep
/// strokes the same thickness on screen at any zoom.
/// </summary>
public sealed class ImageStage : Grid
{
    private readonly Viewbox _box = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both, Margin = new Thickness(12) };
    private readonly Grid _surface = new();
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Image _compare = new() { Stretch = Stretch.Fill, Visibility = Visibility.Collapsed };
    private readonly RectangleGeometry _compareClip = new();

    public ImageStage()
    {
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_compare, BitmapScalingMode.HighQuality);
        Overlay = new Canvas { Background = Brushes.Transparent, ClipToBounds = true };
        _compare.Clip = _compareClip;
        _surface.Children.Add(_image);
        _surface.Children.Add(_compare);
        _surface.Children.Add(Overlay);
        _box.Child = _surface;
        Children.Add(_box);
        SizeChanged += (_, _) => ScaleChanged?.Invoke();
    }

    public Canvas Overlay { get; }

    public double PixelWidth { get; private set; } = 1;

    public double PixelHeight { get; private set; } = 1;

    /// <summary>Screen DIPs per image pixel.</summary>
    public double Scale => PixelWidth <= 0 || _box.ActualWidth <= 0 ? 1 : Math.Min((_box.ActualWidth) / PixelWidth, (_box.ActualHeight) / PixelHeight);

    /// <summary>Stroke width (in image pixels) that renders as <paramref name="dips"/> on screen.</summary>
    public double LineWidth(double dips = 2) => dips / Math.Max(0.0001, Scale);

    public event Action? ScaleChanged;

    public void SetImage(BitmapSource preview, double pixelWidth, double pixelHeight)
    {
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        _surface.Width = pixelWidth;
        _surface.Height = pixelHeight;
        _image.Source = preview;
        ScaleChanged?.Invoke();
    }

    /// <summary>Before/after: shows <paramref name="before"/> to the left of <paramref name="split"/> (0…1); null hides it.</summary>
    public void SetCompare(BitmapSource? before, double split)
    {
        _compare.Source = before;
        _compare.Visibility = before is null ? Visibility.Collapsed : Visibility.Visible;
        _compareClip.Rect = new Rect(0, 0, PixelWidth * Math.Clamp(split, 0, 1), PixelHeight);
    }

    public Point ToPixels(MouseEventArgs e) => e.GetPosition(Overlay);
}

/// <summary>Draggable crop rectangle (with optional fixed aspect) over an <see cref="ImageStage"/>.</summary>
public sealed class CropOverlay
{
    private readonly ImageStage _stage;
    private readonly Rectangle _frame = new() { Stroke = Brushes.White, Fill = Brushes.Transparent, Cursor = Cursors.SizeAll };
    private readonly Path _shade = new() { Fill = new SolidColorBrush(Color.FromArgb(0x88, 0, 0, 0)), IsHitTestVisible = false };
    private readonly List<Rectangle> _handles = [];
    private Rect _rect;
    private Point _dragStart;
    private Rect _rectStart;
    private int _dragging = -2; // -1 = move, 0..3 = corner

    public CropOverlay(ImageStage stage)
    {
        _stage = stage;
        stage.Overlay.Children.Add(_shade);
        stage.Overlay.Children.Add(_frame);
        for (int i = 0; i < 4; i++)
        {
            var handle = new Rectangle { Fill = Brushes.White, Stroke = Brushes.Black, Cursor = i is 0 or 3 ? Cursors.SizeNWSE : Cursors.SizeNESW };
            int index = i;
            handle.MouseLeftButtonDown += (_, e) => Begin(e, index);
            _handles.Add(handle);
            stage.Overlay.Children.Add(handle);
        }

        _frame.MouseLeftButtonDown += (_, e) => Begin(e, -1);
        stage.Overlay.MouseMove += OnMove;
        stage.Overlay.MouseLeftButtonUp += (_, _) =>
        {
            _dragging = -2;
            stage.Overlay.ReleaseMouseCapture();
        };
        stage.ScaleChanged += Layout;
    }

    /// <summary>Width / height to enforce, or null for free cropping.</summary>
    public double? Aspect { get; set; }

    public PixelBox Box => new((int)Math.Round(_rect.X), (int)Math.Round(_rect.Y), (int)Math.Round(_rect.Width), (int)Math.Round(_rect.Height));

    public event Action? Changed;

    public void Reset()
    {
        double w = _stage.PixelWidth, h = _stage.PixelHeight;
        if (Aspect is { } a)
        {
            var box = Engines.Images.ImageEffects.Centered((int)w, (int)h, a);
            _rect = new Rect(box.X, box.Y, box.Width, box.Height);
        }
        else
        {
            _rect = new Rect(w * 0.1, h * 0.1, w * 0.8, h * 0.8);
        }

        Layout();
        Changed?.Invoke();
    }

    private void Begin(MouseButtonEventArgs e, int what)
    {
        _dragging = what;
        _dragStart = _stage.ToPixels(e);
        _rectStart = _rect;
        _stage.Overlay.CaptureMouse();
        e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_dragging == -2)
        {
            return;
        }

        var p = _stage.ToPixels(e);
        double dx = p.X - _dragStart.X, dy = p.Y - _dragStart.Y;
        double w = _stage.PixelWidth, h = _stage.PixelHeight;
        var r = _rectStart;
        if (_dragging == -1)
        {
            r.X = Math.Clamp(r.X + dx, 0, w - r.Width);
            r.Y = Math.Clamp(r.Y + dy, 0, h - r.Height);
        }
        else
        {
            double left = _dragging is 0 or 2 ? r.Left + dx : r.Left;
            double right = _dragging is 1 or 3 ? r.Right + dx : r.Right;
            double top = _dragging is 0 or 1 ? r.Top + dy : r.Top;
            double bottom = _dragging is 2 or 3 ? r.Bottom + dy : r.Bottom;
            left = Math.Clamp(left, 0, w);
            right = Math.Clamp(right, 0, w);
            top = Math.Clamp(top, 0, h);
            bottom = Math.Clamp(bottom, 0, h);
            double nw = Math.Max(8, right - left), nh = Math.Max(8, bottom - top);
            if (Aspect is { } a)
            {
                nh = nw / a;
                if (_dragging is 0 or 1)
                {
                    top = bottom - nh;
                }
            }

            r = new Rect(left, top, nw, nh);
            r.Intersect(new Rect(0, 0, w, h));
            if (r.IsEmpty)
            {
                return;
            }
        }

        _rect = r;
        Layout();
        Changed?.Invoke();
    }

    public void Layout()
    {
        double line = _stage.LineWidth(2);
        Canvas.SetLeft(_frame, _rect.X);
        Canvas.SetTop(_frame, _rect.Y);
        _frame.Width = _rect.Width;
        _frame.Height = _rect.Height;
        _frame.StrokeThickness = line;
        _frame.StrokeDashArray = [4, 3];
        var outer = new RectangleGeometry(new Rect(0, 0, _stage.PixelWidth, _stage.PixelHeight));
        _shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, outer, new RectangleGeometry(_rect));
        double size = _stage.LineWidth(12);
        var corners = new[] { _rect.TopLeft, _rect.TopRight, _rect.BottomLeft, _rect.BottomRight };
        for (int i = 0; i < 4; i++)
        {
            _handles[i].Width = _handles[i].Height = size;
            _handles[i].StrokeThickness = _stage.LineWidth(1);
            Canvas.SetLeft(_handles[i], corners[i].X - (size / 2));
            Canvas.SetTop(_handles[i], corners[i].Y - (size / 2));
        }
    }
}

/// <summary>Rectangles the user can toggle (detected faces/text) or draw (manual redaction areas).</summary>
public sealed class RegionsOverlay
{
    private readonly ImageStage _stage;
    private readonly Color _accent;
    private readonly string _manualLabel;
    private Point? _drawStart;
    private Rectangle? _drawing;

    public RegionsOverlay(ImageStage stage, Color accent, string manualLabel)
    {
        _stage = stage;
        _accent = accent;
        _manualLabel = manualLabel;
        stage.Overlay.MouseLeftButtonDown += OnDown;
        stage.Overlay.MouseMove += OnMove;
        stage.Overlay.MouseLeftButtonUp += OnUp;
        stage.ScaleChanged += Render;
    }

    public sealed class Region(PixelBox box, string kind)
    {
        public PixelBox Box { get; set; } = box;

        public string Kind { get; } = kind;

        public bool Selected { get; set; } = true;

        public TimeSpan? Start { get; set; }

        public TimeSpan? End { get; set; }
    }

    public List<Region> Regions { get; } = [];

    public event Action? Changed;

    /// <summary>Applied to every region added from now on (video: the time range it covers).</summary>
    public Action<Region>? OnAdded { get; set; }

    public void Add(PixelBox box, string kind, bool selected = true)
    {
        var region = new Region(box, kind) { Selected = selected };
        OnAdded?.Invoke(region);
        Regions.Add(region);
        Render();
        Changed?.Invoke();
    }

    public void Clear()
    {
        Regions.Clear();
        Render();
        Changed?.Invoke();
    }

    public void Render()
    {
        foreach (var r in _stage.Overlay.Children.OfType<Rectangle>().Where(r => r.Tag is Region).ToList())
        {
            _stage.Overlay.Children.Remove(r);
        }

        foreach (var region in Regions)
        {
            var rect = new Rectangle
            {
                Width = region.Box.Width,
                Height = region.Box.Height,
                Stroke = new SolidColorBrush(region.Selected ? _accent : Colors.White),
                StrokeThickness = _stage.LineWidth(2),
                StrokeDashArray = region.Selected ? null : [4, 3],
                Fill = new SolidColorBrush(region.Selected ? Color.FromArgb(0x66, _accent.R, _accent.G, _accent.B) : Color.FromArgb(0x10, 255, 255, 255)),
                Tag = region,
                Cursor = Cursors.Hand,
                ToolTip = region.Kind,
            };
            rect.MouseLeftButtonDown += (_, e) =>
            {
                region.Selected = !region.Selected;
                e.Handled = true;
                Render();
                Changed?.Invoke();
            };
            rect.MouseRightButtonUp += (_, e) =>
            {
                Regions.Remove(region);
                e.Handled = true;
                Render();
                Changed?.Invoke();
            };
            Canvas.SetLeft(rect, region.Box.X);
            Canvas.SetTop(rect, region.Box.Y);
            _stage.Overlay.Children.Add(rect);
        }
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        _drawStart = _stage.ToPixels(e);
        _drawing = new Rectangle { Stroke = new SolidColorBrush(_accent), StrokeThickness = _stage.LineWidth(2), IsHitTestVisible = false };
        _stage.Overlay.Children.Add(_drawing);
        _stage.Overlay.CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_drawStart is not { } start || _drawing is null)
        {
            return;
        }

        var p = _stage.ToPixels(e);
        var rect = new Rect(start, p);
        Canvas.SetLeft(_drawing, rect.X);
        Canvas.SetTop(_drawing, rect.Y);
        _drawing.Width = rect.Width;
        _drawing.Height = rect.Height;
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_drawStart is not { } start || _drawing is null)
        {
            return;
        }

        _stage.Overlay.ReleaseMouseCapture();
        _stage.Overlay.Children.Remove(_drawing);
        var rect = new Rect(start, _stage.ToPixels(e));
        _drawStart = null;
        _drawing = null;
        if (rect.Width >= 6 && rect.Height >= 6)
        {
            Add(new PixelBox((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height), _manualLabel);
        }
    }
}
