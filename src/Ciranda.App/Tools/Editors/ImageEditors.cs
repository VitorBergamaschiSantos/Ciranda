using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Ciranda.Core.Catalog;
using Ciranda.Core.Tools;
using Ciranda.Engines.Images;
using Ciranda.Engines.Tools;
using ImageMagick;
using Wpf.Ui.Controls;
using Path = System.IO.Path;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Ciranda.App.Tools.Editors;

// ======================================================================= Compress
public sealed class CompressImageEditor : EditorBase
{
    private readonly ImageStage _stage = new();
    private readonly StackPanel _options = new();
    private CompressImageOptions _o = new();
    private bool _resize;
    private long _originalTotal;

    public override UIElement? Preview => _stage;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(CompressImageOptions);

    public override object? CreateMemento() => _o;

    public override void ApplyMemento(object memento)
    {
        _o = (CompressImageOptions)memento;
        _resize = _o.MaxDimension is not null;
    }

    public override string? ValidationError => _o.Mode == CompressMode.TargetSize && _o.TargetBytes < 1024 ? T("Tool_ErrorTooSmall") : null;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        using var preview = await Task.Run(() => LoadPreview(Context.FirstInput), ct);
        var info = new MagickImageInfo(Context.FirstInput);
        _stage.SetImage(Bitmap(preview), info.Width, info.Height);
        _originalTotal = Context.Inputs.Sum(p => new FileInfo(p).Length);
        BuildOptionsPanel();
        Estimate();
    }

    private void BuildOptionsPanel()
    {
        _options.Children.Clear();
        _options.Children.Add(Ui.Header(T("Tool_Mode")));
        _options.Children.Add(Ui.Chips<CompressMode>([(CompressMode.Preset, T("Tool_Preset")), (CompressMode.TargetSize, T("Tool_TargetSize")), (CompressMode.Percent, T("Tool_Reduce"))],
            _o.Mode, m => Update(_o with { Mode = m }, rebuild: true)));
        switch (_o.Mode)
        {
            case CompressMode.Preset:
                _options.Children.Add(Ui.Chips<CompressPreset>([(CompressPreset.High, T("Tool_High")), (CompressPreset.Balanced, T("Tool_Balanced")), (CompressPreset.Small, T("Tool_Small"))],
                    _o.Preset, p => Update(_o with { Preset = p })));
                _options.Children.Add(Ui.Hint(T("Tool_PresetHint")));
                break;
            case CompressMode.TargetSize:
                _options.Children.Add(Ui.Number(T("Tool_UpTo"), _o.TargetBytes / 1024.0, 4, 1_000_000, v => Update(_o with { TargetBytes = (long)(v * 1024) }), "KB"));
                break;
            default:
                _options.Children.Add(Ui.Slider(T("Tool_Reduce"), 10, 90, _o.ReducePercent, v => $"{v:0} %", v => Update(_o with { ReducePercent = (int)v })));
                break;
        }

        _options.Children.Add(Ui.Toggle(T("Tool_ResizeToo"), _resize, on =>
        {
            _resize = on;
            Update(_o with { MaxDimension = on ? _o.MaxDimension ?? 2048 : null }, rebuild: true);
        }));
        if (_resize)
        {
            _options.Children.Add(Ui.Number(T("Tool_LongSide"), _o.MaxDimension ?? 2048, 64, 20000, v => Update(_o with { MaxDimension = (int)v }), "px"));
        }
    }

    private void Update(CompressImageOptions o, bool rebuild = false)
    {
        _o = o;
        if (rebuild)
        {
            BuildOptionsPanel();
        }

        Notify();
        Estimate();
    }

    /// <summary>Runs the real compression on the first file to show the expected size.</summary>
    private void Estimate() => Debounce("estimate", 350, async () =>
    {
        Status = T("Tool_Estimating");
        Notify();
        var options = _o;
        try
        {
            var (data, format) = await Task.Run(() => ImageToolRunner.CompressBytes(Context.FirstInput, options), Token);
            long before = new FileInfo(Context.FirstInput).Length;
            double change = 100.0 * (data.LongLength - before) / Math.Max(1, before);
            Status = string.Format(CultureInfo.CurrentCulture, T("Tool_EstimateFormat"), Ui.Size(before), Ui.Size(data.LongLength), change, format.ToUpperInvariant());
        }
        catch (Core.Jobs.CirandaException ex)
        {
            Status = ex.Message;
        }

        Notify();
    });

    public override object? BuildOptions() => _o;
}

// ======================================================================= Edit
public sealed class EditImageEditor : EditorBase
{
    private readonly ImageStage _stage = new();
    private readonly StackPanel _options = new();
    private EditImageOptions _o = new();
    private MagickImage? _base;
    private BitmapSource? _original;
    private bool _compare;
    private double _split = 0.5;

    public override UIElement? Preview => _stage;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(EditImageOptions);

    public override object? CreateMemento() => _o;

    public override void ApplyMemento(object memento) => _o = (EditImageOptions)memento;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        _base = await Task.Run(() => LoadPreview(Context.FirstInput, 1200), ct);
        _original = Bitmap(_base);
        _stage.SetImage(_original, _base.Width, _base.Height);
        Build();
        Render();
    }

    private void Build()
    {
        _options.Children.Clear();
        _options.Children.Add(Ui.Header(T("Tool_Adjust")));
        void Slider(string key, int value, Func<int, EditImageOptions> apply) =>
            _options.Children.Add(Ui.Slider(T(key), -100, 100, value, v => $"{v:+0;-0;0}", v => { _o = apply((int)v); Render(); }));
        Slider("Tool_Exposure", _o.Exposure, v => _o with { Exposure = v });
        Slider("Tool_Contrast", _o.Contrast, v => _o with { Contrast = v });
        Slider("Tool_Saturation", _o.Saturation, v => _o with { Saturation = v });
        Slider("Tool_Temperature", _o.Temperature, v => _o with { Temperature = v });
        Slider("Tool_Sharpness", _o.Sharpness, v => _o with { Sharpness = v });
        Slider("Tool_Vignette", _o.Vignette, v => _o with { Vignette = v });
        _options.Children.Add(Ui.Header(T("Tool_Filters")));
        _options.Children.Add(Ui.Chips<ImageFilter>(
            [(ImageFilter.None, T("Filter_None")), (ImageFilter.Mono, T("Filter_Mono")), (ImageFilter.Sepia, T("Filter_Sepia")), (ImageFilter.Vivid, T("Filter_Vivid")),
             (ImageFilter.Fade, T("Filter_Fade")), (ImageFilter.Noir, T("Filter_Noir")), (ImageFilter.Warm, T("Filter_Warm")), (ImageFilter.Cool, T("Filter_Cool"))],
            _o.Filter, f => { _o = _o with { Filter = f }; Render(); }));
        _options.Children.Add(Ui.Header(T("Tool_Compare")));
        _options.Children.Add(Ui.Toggle(T("Tool_BeforeAfter"), _compare, on => { _compare = on; UpdateCompare(); }));
        _options.Children.Add(Ui.Slider(T("Tool_Divider"), 0, 100, _split * 100, v => $"{v:0} %", v => { _split = v / 100; UpdateCompare(); }));
        _options.Children.Add(Ui.Action(T("Tool_Reset"), SymbolRegular.ArrowReset24, () => { _o = new EditImageOptions(); Build(); Render(); }));
    }

    private void UpdateCompare() => _stage.SetCompare(_compare ? _original : null, _split);

    private void Render() => Debounce("render", 60, async () =>
    {
        var options = _o;
        var bitmap = await Task.Run(() =>
        {
            using var copy = (MagickImage)_base!.Clone();
            ImageEffects.Edit(copy, options);
            return Bitmap(copy);
        }, Token);
        _stage.SetImage(bitmap, _base!.Width, _base.Height);
        UpdateCompare();
        Notify();
    });

    public override object? BuildOptions() => _o;

    public override void Dispose()
    {
        base.Dispose();
        _base?.Dispose();
    }
}

// ======================================================================= Annotate
public sealed class AnnotateEditor : EditorBase
{
    public sealed record Memento(AnnotationKind Tool, string Color, double Thickness);

    private readonly ImageStage _stage = new();
    private readonly StackPanel _options = new();
    private readonly List<Annotation> _items = [];
    private readonly Stack<Annotation> _redo = new();
    private AnnotationKind _tool = AnnotationKind.Arrow;
    private string _color = "#FF3B30";
    private double _thickness = 6;
    private string _text = string.Empty;
    private Point? _start;
    private Annotation? _draft;
    private double _unit = 1;

    public override UIElement? Preview => _stage;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(Memento);

    public override object? CreateMemento() => new Memento(_tool, _color, _thickness);

    public override void ApplyMemento(object memento)
    {
        var m = (Memento)memento;
        (_tool, _color, _thickness) = (m.Tool, m.Color, m.Thickness);
    }

    public override string? ValidationError => _items.Count == 0 ? T("Tool_DrawSomething") : null;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        using var preview = await Task.Run(() => LoadPreview(Context.FirstInput, 1600), ct);
        var info = new MagickImageInfo(Context.FirstInput);
        _unit = Math.Max(1, Math.Max(info.Width, info.Height) / 900.0);
        _stage.SetImage(Bitmap(preview), info.Width, info.Height);
        _stage.Overlay.MouseLeftButtonDown += OnDown;
        _stage.Overlay.MouseMove += OnMove;
        _stage.Overlay.MouseLeftButtonUp += OnUp;
        _stage.Overlay.Cursor = Cursors.Cross;
        _stage.Focusable = true;
        _stage.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Undo();
            }
            else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Redo();
            }
        };
        Build();
    }

    private void Build()
    {
        _options.Children.Clear();
        _options.Children.Add(Ui.Header(T("Tool_Shape")));
        _options.Children.Add(Ui.Chips<AnnotationKind>(
            [(AnnotationKind.Arrow, T("Shape_Arrow")), (AnnotationKind.Rectangle, T("Shape_Rectangle")), (AnnotationKind.Ellipse, T("Shape_Ellipse")),
             (AnnotationKind.Line, T("Shape_Line")), (AnnotationKind.Text, T("Shape_Text")), (AnnotationKind.Number, T("Shape_Number")), (AnnotationKind.Highlight, T("Shape_Highlight"))],
            _tool, k => _tool = k));
        _options.Children.Add(Ui.Text(T("Tool_TextToAdd"), _text, t => _text = t));
        _options.Children.Add(Ui.Header(T("Tool_Color")));
        _options.Children.Add(Ui.Swatches(_color, c => _color = c));
        _options.Children.Add(Ui.Slider(T("Tool_Thickness"), 1, 30, _thickness, v => $"{v:0}", v => _thickness = v));
        _options.Children.Add(new WrapPanel
        {
            Children =
            {
                Ui.Action(T("Tool_Undo"), SymbolRegular.ArrowUndo24, Undo),
                Ui.Action(T("Tool_Redo"), SymbolRegular.ArrowRedo24, Redo),
                Ui.Action(T("Tool_Clear"), SymbolRegular.Delete24, () => { _items.Clear(); _redo.Clear(); Render(); }),
            },
        });
        _options.Children.Add(Ui.Hint(T("Tool_AnnotateHint")));
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        _stage.Focus();
        var p = _stage.ToPixels(e);
        if (_tool is AnnotationKind.Text or AnnotationKind.Number)
        {
            int number = _items.Count(i => i.Kind == AnnotationKind.Number) + 1;
            if (_tool == AnnotationKind.Text && string.IsNullOrWhiteSpace(_text))
            {
                return;
            }

            Commit(new Annotation(_tool, p.X, p.Y, p.X, p.Y, _color, _thickness * _unit, _text, number));
            return;
        }

        _start = p;
        _stage.Overlay.CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_start is not { } s)
        {
            return;
        }

        var p = _stage.ToPixels(e);
        _draft = new Annotation(_tool, s.X, s.Y, p.X, p.Y, _color, _thickness * _unit);
        Render();
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        _stage.Overlay.ReleaseMouseCapture();
        if (_draft is { } draft && (Math.Abs(draft.X2 - draft.X1) > 3 || Math.Abs(draft.Y2 - draft.Y1) > 3))
        {
            Commit(draft);
        }

        _start = null;
        _draft = null;
        Render();
    }

    private void Commit(Annotation a)
    {
        _items.Add(a);
        _redo.Clear();
        Render();
    }

    private void Undo()
    {
        if (_items.Count > 0)
        {
            _redo.Push(_items[^1]);
            _items.RemoveAt(_items.Count - 1);
            Render();
        }
    }

    private void Redo()
    {
        if (_redo.Count > 0)
        {
            _items.Add(_redo.Pop());
            Render();
        }
    }

    /// <summary>WPF rendering of the annotations (the saved file is drawn by Magick with the same geometry).</summary>
    private void Render()
    {
        _stage.Overlay.Children.Clear();
        foreach (var a in _draft is null ? _items : _items.Append(_draft))
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(a.Color));
            double x1 = Math.Min(a.X1, a.X2), y1 = Math.Min(a.Y1, a.Y2), w = Math.Abs(a.X2 - a.X1), h = Math.Abs(a.Y2 - a.Y1);
            UIElement shape = a.Kind switch
            {
                AnnotationKind.Rectangle => Place(new Rectangle { Width = w, Height = h, Stroke = brush, StrokeThickness = a.Thickness }, x1, y1),
                AnnotationKind.Ellipse => Place(new Ellipse { Width = w, Height = h, Stroke = brush, StrokeThickness = a.Thickness }, x1, y1),
                AnnotationKind.Highlight => Place(new Rectangle { Width = w, Height = h, Fill = new SolidColorBrush(Color.FromArgb(0x61, brush.Color.R, brush.Color.G, brush.Color.B)) }, x1, y1),
                AnnotationKind.Line => new Line { X1 = a.X1, Y1 = a.Y1, X2 = a.X2, Y2 = a.Y2, Stroke = brush, StrokeThickness = a.Thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round },
                AnnotationKind.Arrow => Arrow(a, brush),
                AnnotationKind.Text => Place(new TextBlock { Text = a.Text, Foreground = brush, FontSize = Math.Max(10, a.Thickness * 6), FontFamily = new FontFamily("Segoe UI") }, a.X1, a.Y1 - (Math.Max(10, a.Thickness * 6) * 1.1)),
                _ => NumberBadge(a, brush),
            };
            _stage.Overlay.Children.Add(shape);
        }

        Notify();
    }

    private static UIElement Place(FrameworkElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        return element;
    }

    private static UIElement Arrow(Annotation a, Brush brush)
    {
        double angle = Math.Atan2(a.Y2 - a.Y1, a.X2 - a.X1);
        double head = Math.Max(12, a.Thickness * 4);
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(a.X1, a.Y1), false, false);
            ctx.LineTo(new Point(a.X2 - (Math.Cos(angle) * head * 0.6), a.Y2 - (Math.Sin(angle) * head * 0.6)), true, true);
            ctx.BeginFigure(new Point(a.X2, a.Y2), true, true);
            ctx.LineTo(new Point(a.X2 - (head * Math.Cos(angle - 0.45)), a.Y2 - (head * Math.Sin(angle - 0.45))), true, true);
            ctx.LineTo(new Point(a.X2 - (head * Math.Cos(angle + 0.45)), a.Y2 - (head * Math.Sin(angle + 0.45))), true, true);
        }

        return new System.Windows.Shapes.Path { Data = geometry, Stroke = brush, Fill = brush, StrokeThickness = a.Thickness, StrokeStartLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
    }

    private static UIElement NumberBadge(Annotation a, Brush brush)
    {
        double r = Math.Max(14, a.Thickness * 3.5);
        var grid = new Grid { Width = 2 * r, Height = 2 * r };
        grid.Children.Add(new Ellipse { Fill = brush });
        grid.Children.Add(new TextBlock
        {
            Text = a.Number.ToString(CultureInfo.InvariantCulture),
            Foreground = Brushes.White,
            FontWeight = FontWeights.Bold,
            FontSize = r * 1.1,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return Place(grid, a.X1 - r, a.Y1 - r);
    }

    public override object? BuildOptions() => new AnnotateOptions(_items.ToList());
}

// ======================================================================= Background
public sealed class BackgroundEditor : EditorBase
{
    private readonly ImageStage _stage = new();
    private readonly StackPanel _options = new();
    private BackgroundOptions _o = new();
    private MagickImage? _base;

    public override UIElement? Preview => _stage;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(BackgroundOptions);

    public override object? CreateMemento() => _o with { ImagePath = _o.Kind == BackgroundKind.Image ? _o.ImagePath : null };

    public override void ApplyMemento(object memento) => _o = (BackgroundOptions)memento;

    public override string? ValidationError => _o.Kind == BackgroundKind.Image && (_o.ImagePath is null || !File.Exists(_o.ImagePath)) ? T("Tool_ChooseImage") : null;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        _base = await Task.Run(() => LoadPreview(Context.FirstInput, 900), ct);
        Build();
        Render();
    }

    private void Build()
    {
        _options.Children.Clear();
        _options.Children.Add(Ui.Header(T("Tool_Backdrop")));
        _options.Children.Add(Ui.Chips<BackgroundKind>([(BackgroundKind.Color, T("Bg_Color")), (BackgroundKind.Gradient, T("Bg_Gradient")), (BackgroundKind.Image, T("Bg_Image"))],
            _o.Kind, k => Set(_o with { Kind = k }, rebuild: true)));
        if (_o.Kind == BackgroundKind.Image)
        {
            _options.Children.Add(Ui.Action(T("Tool_ChooseImage"), SymbolRegular.Image24, () =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Filter = T("Tool_ImageFilter") };
                if (dialog.ShowDialog() == true)
                {
                    Set(_o with { ImagePath = dialog.FileName });
                }
            }));
        }
        else
        {
            _options.Children.Add(Ui.Swatches(_o.Color1, c => Set(_o with { Color1 = c })));
            if (_o.Kind == BackgroundKind.Gradient)
            {
                _options.Children.Add(Ui.Swatches(_o.Color2, c => Set(_o with { Color2 = c })));
            }
        }

        _options.Children.Add(Ui.Header(T("Tool_Aspect")));
        _options.Children.Add(Ui.Chips<(double, double)>([((0, 0), T("Aspect_Original")), ((1, 1), "1:1"), ((4, 5), "4:5"), ((16, 9), "16:9"), ((9, 16), "9:16"), ((4, 3), "4:3")],
            (_o.AspectWidth, _o.AspectHeight), a => Set(_o with { AspectWidth = a.Item1, AspectHeight = a.Item2 })));
        _options.Children.Add(Ui.Slider(T("Tool_Padding"), 0, 30, _o.PaddingPercent, v => $"{v:0} %", v => Set(_o with { PaddingPercent = v })));
        _options.Children.Add(Ui.Slider(T("Tool_Corners"), 0, 20, _o.CornerPercent, v => $"{v:0} %", v => Set(_o with { CornerPercent = v })));
        _options.Children.Add(Ui.Toggle(T("Tool_Shadow"), _o.Shadow, on => Set(_o with { Shadow = on })));
    }

    private void Set(BackgroundOptions o, bool rebuild = false)
    {
        _o = o;
        if (rebuild)
        {
            Build();
        }

        Render();
    }

    private void Render() => Debounce("render", 120, async () =>
    {
        var options = _o;
        if (options.Kind == BackgroundKind.Image && (options.ImagePath is null || !File.Exists(options.ImagePath)))
        {
            options = options with { Kind = BackgroundKind.Color, Color1 = "#808080" };
        }

        var (bitmap, w, h) = await Task.Run(() =>
        {
            using var canvas = ImageEffects.Background(_base!, options);
            return (Bitmap(canvas), canvas.Width, canvas.Height);
        }, Token);
        _stage.SetImage(bitmap, w, h);
        Notify();
    });

    public override object? BuildOptions() => _o;

    public override void Dispose()
    {
        base.Dispose();
        _base?.Dispose();
    }
}

// ======================================================================= Crop (image and video)
public sealed class CropEditor : EditorBase
{
    public sealed record Memento(CropMode Mode, double AspectWidth, double AspectHeight, int ExactWidth, int ExactHeight);

    private readonly ImageStage _stage = new();
    private readonly StackPanel _options = new();
    private MediaTimeline? _timeline;
    private CropOverlay? _overlay;
    private CropMode _mode = CropMode.Rectangle;
    private (double W, double H) _aspect = (0, 0);
    private int _exactW = 1080, _exactH = 1080;

    public override UIElement? Preview => (UIElement?)_timeline ?? _stage;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(Memento);

    public override object? CreateMemento() => new Memento(_mode, _aspect.W, _aspect.H, _exactW, _exactH);

    public override void ApplyMemento(object memento)
    {
        var m = (Memento)memento;
        (_mode, _aspect, _exactW, _exactH) = (m.Mode, (m.AspectWidth, m.AspectHeight), Math.Max(1, m.ExactWidth), Math.Max(1, m.ExactHeight));
    }

    private bool Multi => Context.Inputs.Count > 1;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        if (Context.Category == Category.Video)
        {
            _timeline = new MediaTimeline(Context, range: false, tall: false, stage: _stage);
            await _timeline.LoadAsync(ct);
            if (_timeline.Info?.Video is null)
            {
                throw new Core.Jobs.CirandaException(Core.Localization.L.Get("Error_NoVideo"), filePath: Context.FirstInput);
            }
        }
        else
        {
            using var preview = await Task.Run(() => LoadPreview(Context.FirstInput), ct);
            var info = new MagickImageInfo(Context.FirstInput);
            _stage.SetImage(Bitmap(preview), info.Width, info.Height);
        }

        if (Multi && _mode == CropMode.Rectangle)
        {
            _mode = CropMode.Aspect;
        }

        if (Multi && _aspect.W <= 0)
        {
            _aspect = (1, 1);
        }

        _overlay = new CropOverlay(_stage);
        _overlay.Changed += () =>
        {
            var box = _overlay.Box;
            Status = _mode == CropMode.Exact
                ? string.Format(CultureInfo.CurrentCulture, T("Tool_CropExactStatus"), box.Width, box.Height, _exactW, _exactH)
                : $"{box.Width} × {box.Height} px";
            Notify();
        };
        ApplyAspect();
        Build();
    }

    private void Build()
    {
        _options.Children.Clear();
        _options.Children.Add(Ui.Header(T("Tool_Aspect")));
        var aspects = new List<((double, double), string)> { ((0, 0), T("Aspect_Free")), ((1, 1), "1:1"), ((4, 5), "4:5"), ((16, 9), "16:9"), ((9, 16), "9:16"), ((4, 3), "4:3"), ((3, 2), "3:2") };
        if (Multi)
        {
            aspects.RemoveAt(0);
        }

        _options.Children.Add(Ui.Chips<(double, double)>(aspects, _aspect, a =>
        {
            _aspect = a;
            if (_mode != CropMode.Exact)
            {
                _mode = Multi || a.Item1 > 0 ? CropMode.Aspect : CropMode.Rectangle;
            }

            ApplyAspect();
        }));
        _options.Children.Add(Ui.Header(T("Tool_ExactSize")));
        _options.Children.Add(Ui.Toggle(T("Tool_UseExactSize"), _mode == CropMode.Exact, on =>
        {
            _mode = on ? CropMode.Exact : Multi || _aspect.W > 0 ? CropMode.Aspect : CropMode.Rectangle;
            ApplyAspect();
        }));
        _options.Children.Add(Ui.Number(T("Tool_Width"), _exactW, 1, 20000, v => { _exactW = (int)v; ApplyAspect(); }, "px"));
        _options.Children.Add(Ui.Number(T("Tool_Height"), _exactH, 1, 20000, v => { _exactH = (int)v; ApplyAspect(); }, "px"));
        _options.Children.Add(Ui.Hint(Multi ? T("Tool_CropMultiHint") : T("Tool_CropHint")));
        if (_timeline is not null)
        {
            _options.Children.Add(Ui.Hint(T("Tool_CropVideoHint")));
        }
    }

    private void ApplyAspect()
    {
        _overlay!.Aspect = _mode switch
        {
            CropMode.Exact => (double)_exactW / _exactH,
            _ when _aspect.W > 0 => _aspect.W / _aspect.H,
            _ => null,
        };
        _overlay.Reset();
        Notify();
    }

    public override string? ValidationError => _overlay is { Box.IsEmpty: true } ? T("Tool_ErrorEmptyCrop") : null;

    public override object? BuildOptions()
    {
        // A single file keeps the rectangle where the user placed it; a selection is cropped centred.
        PixelBox? box = Multi ? null : _overlay!.Box;
        return _mode switch
        {
            CropMode.Exact => new CropOptions(CropMode.Exact, box, ExactWidth: _exactW, ExactHeight: _exactH),
            CropMode.Aspect => new CropOptions(CropMode.Aspect, box, _aspect.W, _aspect.H),
            _ => new CropOptions(CropMode.Rectangle, box),
        };
    }

    public override void Dispose()
    {
        base.Dispose();
        _timeline?.Dispose();
    }
}

// ======================================================================= Redact (image)
public sealed class RedactImageEditor : EditorBase
{
    public sealed record Memento(RedactStyle Style, string Color);

    private readonly ImageStage _stage = new();
    private readonly StackPanel _options = new();
    private RegionsOverlay? _regions;
    private MagickImage? _full;
    private RedactStyle _style = RedactStyle.Blur;
    private string _color = "#000000";

    public override UIElement? Preview => _stage;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(Memento);

    public override object? CreateMemento() => new Memento(_style, _color);

    public override void ApplyMemento(object memento)
    {
        var m = (Memento)memento;
        (_style, _color) = (m.Style, m.Color);
    }

    public override string? ValidationError => _regions is null || !_regions.Regions.Any(r => r.Selected) ? T("Tool_MarkAreas") : null;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        _full = await Task.Run(() => ImageIO.Load(Context.FirstInput, Context.FormatId), ct);
        using var preview = await Task.Run(() => LoadPreview(Context.FirstInput), ct);
        _stage.SetImage(Bitmap(preview), _full.Width, _full.Height);
        _regions = new RegionsOverlay(_stage, Context.Accent, T("Region_Manual"));
        _regions.Changed += () =>
        {
            Status = string.Format(CultureInfo.CurrentCulture, T("Tool_AreasSelected"), _regions.Regions.Count(r => r.Selected));
            Notify();
        };
        Build();
        await DetectAsync(faces: true, text: true);
    }

    private void Build()
    {
        _options.Children.Clear();
        _options.Children.Add(Ui.Header(T("Tool_Detect")));
        _options.Children.Add(new WrapPanel
        {
            Children =
            {
                Ui.Action(T("Tool_DetectFaces"), SymbolRegular.PersonSquare24, () => _ = DetectAsync(true, false)),
                Ui.Action(T("Tool_DetectText"), SymbolRegular.TextT24, () => _ = DetectAsync(false, true)),
                Ui.Action(T("Tool_Clear"), SymbolRegular.Delete24, () => _regions!.Clear()),
            },
        });
        _options.Children.Add(Ui.Hint(T("Tool_RedactHint")));
        _options.Children.Add(Ui.Header(T("Tool_Cover")));
        _options.Children.Add(Ui.Chips<RedactStyle>([(RedactStyle.Blur, T("Redact_Blur")), (RedactStyle.Solid, T("Redact_Solid"))], _style, s => { _style = s; Build(); }));
        if (_style == RedactStyle.Solid)
        {
            _options.Children.Add(Ui.Swatches(_color, c => _color = c));
        }
    }

    private async Task DetectAsync(bool faces, bool text)
    {
        Status = T("Tool_Detecting");
        Notify();
        if (faces)
        {
            foreach (var box in await Detection.FacesAsync(_full!, Token))
            {
                _regions!.Add(box, T("Region_Face"));
            }
        }

        if (text)
        {
            foreach (var box in await Detection.TextAsync(_full!, Token))
            {
                _regions!.Add(box, T("Region_Text"), selected: false);
            }
        }

        Status = string.Format(CultureInfo.CurrentCulture, T("Tool_AreasSelected"), _regions!.Regions.Count(r => r.Selected));
        Notify();
    }

    public override object? BuildOptions() =>
        new RedactOptions(_regions!.Regions.Where(r => r.Selected).Select(r => new RedactRegion(r.Box)).ToList(), _style, _color);

    public override void Dispose()
    {
        base.Dispose();
        _full?.Dispose();
    }
}

// ======================================================================= Collage
public sealed class CollageEditor : EditorBase
{
    public sealed record Memento(CollageLayout Layout, int Spacing, int CornerRadius, string Background);

    private readonly ImageStage _stage = new();
    private readonly StackPanel _options = new();
    private readonly ReorderableList _list = new() { Height = 220 };
    private readonly Dictionary<string, MagickImage> _thumbs = [];
    private CollageLayout _layout = CollageLayout.Grid;
    private int _spacing = 16, _corner = 12;
    private string _background = "#FFFFFF";

    public override UIElement? Preview => _stage;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(Memento);

    public override object? CreateMemento() => new Memento(_layout, _spacing, _corner, _background);

    public override void ApplyMemento(object memento)
    {
        var m = (Memento)memento;
        (_layout, _spacing, _corner, _background) = (m.Layout, m.Spacing, m.CornerRadius, m.Background);
    }

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        foreach (var path in Context.Inputs)
        {
            var thumb = await Task.Run(() => LoadPreview(path, 700), ct);
            _thumbs[path] = thumb;
            using var small = (MagickImage)thumb.Clone();
            small.Thumbnail(112, 80);
            _list.Items.Add(new ReorderableList.Item(path, Path.GetFileName(path), $"{thumb.Width}×{thumb.Height}", Bitmap(small)));
        }

        _list.Reordered += Render;
        _options.Children.Add(Ui.Header(T("Tool_Layout")));
        _options.Children.Add(Ui.Chips<CollageLayout>([(CollageLayout.Grid, T("Layout_Grid")), (CollageLayout.Row, T("Layout_Row")), (CollageLayout.Column, T("Layout_Column")), (CollageLayout.Featured, T("Layout_Featured"))],
            _layout, l => { _layout = l; Render(); }));
        _options.Children.Add(Ui.Slider(T("Tool_Spacing"), 0, 60, _spacing, v => $"{v:0} px", v => { _spacing = (int)v; Render(); }));
        _options.Children.Add(Ui.Slider(T("Tool_Corners"), 0, 60, _corner, v => $"{v:0} px", v => { _corner = (int)v; Render(); }));
        _options.Children.Add(Ui.Header(T("Tool_Backdrop")));
        _options.Children.Add(Ui.Swatches(_background, c => { _background = c; Render(); }));
        _options.Children.Add(Ui.Header(T("Tool_Order")));
        _options.Children.Add(_list);
        _options.Children.Add(_list.Buttons());
        Render();
    }

    private void Render() => Debounce("render", 120, async () =>
    {
        var order = _list.Items.Select(i => _thumbs[i.Path]).ToList();
        var options = new CollageOptions([], _layout, _spacing / 2, _corner / 2, _background, 1200);
        var (bitmap, w, h) = await Task.Run(() =>
        {
            using var collage = ImageEffects.Collage(order, options);
            return (Bitmap(collage), collage.Width, collage.Height);
        }, Token);
        _stage.SetImage(bitmap, w, h);
        Notify();
    });

    public override object? BuildOptions() => new CollageOptions(_list.Items.Select(i => i.Path).ToList(), _layout, _spacing, _corner, _background);

    public override void Dispose()
    {
        base.Dispose();
        foreach (var t in _thumbs.Values)
        {
            t.Dispose();
        }
    }
}
