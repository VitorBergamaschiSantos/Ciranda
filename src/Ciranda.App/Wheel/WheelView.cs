using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Ciranda.Core.Catalog;
using Ciranda.Core.Settings;
using Ciranda.Core.Wheel;
using Wpf.Ui.Controls;
using Image = System.Windows.Controls.Image;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Ciranda.App.Wheel;

/// <summary>
/// The wheel itself. Static art (disk, relief, shadows) lives in elements with <see cref="BitmapCache"/>, so
/// effects are rasterised once; every frame only transforms and opacities change. All motion is driven by
/// springs/tweens stepped on <see cref="CompositionTarget.Rendering"/>.
/// </summary>
public sealed class WheelView : Canvas
{
    private static readonly Uri FontBase = new("pack://application:,,,/");

    public static readonly FontFamily LabelFamily = new(FontBase, "Segoe UI Variable Display, ./Assets/Fonts/#Inter Variable, ./Assets/Fonts/#Inter, Segoe UI");

    public static readonly FontFamily TextFamily = new(FontBase, "Segoe UI Variable Text, ./Assets/Fonts/#Inter Variable, ./Assets/Fonts/#Inter, Segoe UI");

    private readonly Canvas _root = new();
    private readonly ScaleTransform _rootScale = new(1, 1);
    private readonly Canvas _disk = new();
    private Canvas _sliceHost = new();
    private Canvas? _outgoing;
    private readonly RotateTransform _outgoingRotation = new();
    private readonly Canvas _center = new();
    private readonly PillText _pill = new();
    private readonly TextBlock _caption = new() { TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border _captionBox = new() { HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly Grid _captionHost = new();
    private readonly TextBlock _stats = new() { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 10, Padding = new Thickness(6, 3, 6, 3) };
    private readonly Border _statsBox;

    private readonly Spring _scale = new(1);
    private readonly Tween _opacity = new(1);
    private readonly Tween _exitScale = new(1);
    private readonly Tween _outRotation = new();
    private readonly Tween _outOpacity = new();
    private readonly List<SliceVisual> _slices = [];
    private readonly Stopwatch _handlerClock = new();

    private WheelModel? _model;
    private WheelMetrics _metrics = WheelMetrics.For(WheelSize.Medium);
    private WheelPalette _palette = WheelPalette.For(WheelStyle.Neumorphic, false, Colors.DodgerBlue);
    private int _selected = -1;
    private bool _animate = true;
    private bool _exiting;
    private Action? _exitDone;
    private double _pendingExitDelay;
    private bool _subscribed;
    private TimeSpan _lastRenderTime;
    private int _statsTick;

    // Liquid glass: the screen behind the wheel, and the same with the glass plate already laid over it
    // (what the slices and the centre lens refract).
    private LiquidSource? _liquidScreen;
    private LiquidSource? _liquidPlate;

    public WheelView()
    {
        _root.RenderTransform = _rootScale;
        _root.Children.Add(_disk);
        _root.Children.Add(_sliceHost);
        _root.Children.Add(_center);
        Children.Add(_root);
        _captionBox.Child = _caption;
        _captionHost.Children.Add(_captionBox);
        Children.Add(_captionHost);
        _statsBox = new Border { Child = _stats, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x10, 0x10, 0x14)), Visibility = Visibility.Collapsed };
        _stats.Foreground = Brushes.White;
        SetLeft(_statsBox, 4);
        SetTop(_statsBox, 4);
        Children.Add(_statsBox);
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
    }

    public FrameStats Stats { get; } = new();

    public bool ShowStats
    {
        get => _statsBox.Visibility == Visibility.Visible;
        set => _statsBox.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public WheelModel? Model => _model;

    public int Selected => _selected;

    public bool IsExiting => _exiting;

    /// <summary>
    /// Builds and animates a new wheel. <paramref name="backdrop"/> is the screen behind it: blurred for the frosted
    /// glass style, sharp and at full resolution for the liquid glass style, null otherwise.
    /// </summary>
    public void Open(WheelModel model, WheelMetrics metrics, WheelPalette palette, BitmapSource? backdrop, bool animate)
    {
        _model = model;
        _metrics = metrics;
        _palette = palette;
        _animate = animate;
        _exiting = false;
        _exitDone = null;
        _selected = -1;
        Width = metrics.WindowWidth;
        Height = metrics.WindowHeight;
        _rootScale.CenterX = metrics.Center.X;
        _rootScale.CenterY = metrics.Center.Y;
        _liquidScreen = null;
        _liquidPlate = null;
        if (palette.Style == WheelStyle.Liquid)
        {
            _liquidScreen = backdrop is not null
                ? LiquidSource.FromBitmap(backdrop, metrics.WindowWidth)
                : LiquidSource.Solid(palette.Dark ? Color.FromRgb(0x24, 0x25, 0x29) : Color.FromRgb(0xEC, 0xEE, 0xF2),
                    (int)Math.Ceiling(metrics.WindowWidth), (int)Math.Ceiling(metrics.WindowHeight), 1);
        }

        BuildDisk(backdrop);
        DropOutgoing();
        _sliceHost.Children.Clear();
        _slices.Clear();
        BuildSlices(_sliceHost, model, stagger: animate);
        BuildCenter(model.CenterText);
        BuildCaption();

        _exitScale.Snap(1);
        if (animate)
        {
            _scale.Snap(0.82);
            _scale.Target = 1;
            _opacity.Snap(0);
            _opacity.Start(1, 0.13);
        }
        else
        {
            _scale.Snap(1);
            _opacity.Snap(0);
            _opacity.Start(1, 0.09, Ease.Linear);
        }

        Stats.ResetSession();
        Apply();
        Subscribe();
    }

    /// <summary>Highlights slice <paramref name="index"/> (−1 = none).</summary>
    public void Select(int index)
    {
        if (_model is null || index == _selected || _exiting)
        {
            return;
        }

        if (_selected >= 0 && _selected < _slices.Count)
        {
            _slices[_selected].SetSelected(false, _animate);
        }

        _selected = index;
        if (index >= 0 && index < _slices.Count)
        {
            var slice = _slices[index];
            slice.SetSelected(true, _animate);
            Panel.SetZIndex(slice, 10);
            foreach (var other in _slices.Where(s => s != slice))
            {
                Panel.SetZIndex(other, 0);
            }

            var data = _model.Slices[index];
            _pill.Transition(data.Label, _animate);
            SetCaption(data.Enabled ? data.Caption : data.DisabledReason ?? data.Caption, warning: !data.Enabled);
        }
        else
        {
            _pill.Transition(CenterLabel(_model.CenterText), _animate);
            SetCaption(string.Empty, warning: false);
        }
    }

    /// <summary>Replaces the wheel (Shift → Ctrl): old slices spin 20° and fade while the new ones enter.</summary>
    public void SwitchTo(WheelModel model)
    {
        if (_model is null)
        {
            return;
        }

        _model = model;
        _selected = -1;
        DropOutgoing();
        _outgoing = _sliceHost;
        _outgoing.RenderTransform = _outgoingRotation;
        _outgoingRotation.CenterX = _metrics.Center.X;
        _outgoingRotation.CenterY = _metrics.Center.Y;
        _outgoingRotation.Angle = 0;
        _outRotation.Snap(0);
        _outOpacity.Snap(1);
        if (_animate)
        {
            _outRotation.Start(20, 0.18);
        }

        _outOpacity.Start(0, _animate ? 0.16 : 0.09);

        _sliceHost = new Canvas();
        _root.Children.Insert(_root.Children.IndexOf(_center), _sliceHost);
        _slices.Clear();
        BuildSlices(_sliceHost, model, stagger: _animate);
        _pill.Transition(CenterLabel(model.CenterText), _animate);
        SetCaption(string.Empty, warning: false);
        Subscribe();
    }

    /// <summary>Drop confirmed: the chosen slice pulses (1 → 1.06 → 1), then the wheel shrinks into its centre.</summary>
    public void Confirm(Action done)
    {
        if (_selected >= 0 && _selected < _slices.Count && _animate)
        {
            _slices[_selected].Pulse();
            _pendingExitDelay = 0.11;
        }
        else
        {
            _pendingExitDelay = 0;
        }

        BeginExit(done, targetScale: _animate ? 0.55 : 1, duration: _animate ? 0.14 : 0.09);
    }

    /// <summary>Cancel: shrink to 0.9 and fade out.</summary>
    public void Cancel(Action done)
    {
        _pendingExitDelay = 0;
        BeginExit(done, targetScale: _animate ? 0.9 : 1, duration: _animate ? 0.12 : 0.09);
    }

    /// <summary>Runs the animations to completion (previews and tests).</summary>
    internal void Settle()
    {
        for (int i = 0; i < 180; i++)
        {
            Tick(1.0 / 60);
        }
    }

    /// <summary>Ends every animation immediately (a new wheel is about to open).</summary>
    public void Stop()
    {
        _exiting = false;
        _exitDone = null;
        Unsubscribe();
    }

    private void BeginExit(Action done, double targetScale, double duration)
    {
        _exiting = true;
        _exitDone = done;
        _exitScale.Snap(1);
        _exitTarget = (targetScale, duration);
        if (_pendingExitDelay <= 0)
        {
            StartExitTweens();
        }

        Subscribe();
    }

    private (double Scale, double Duration) _exitTarget;

    private void StartExitTweens()
    {
        _exitScale.Start(_exitTarget.Scale, _exitTarget.Duration, Ease.InCubic);
        _opacity.Start(0, _exitTarget.Duration, Ease.InCubic);
    }

    // ------------------------------------------------------------------ frame loop
    private void Subscribe()
    {
        if (!_subscribed)
        {
            _subscribed = true;
            _lastRenderTime = TimeSpan.Zero;
            CompositionTarget.Rendering += OnRendering;
        }
    }

    private void Unsubscribe()
    {
        if (_subscribed)
        {
            _subscribed = false;
            CompositionTarget.Rendering -= OnRendering;
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var renderingTime = ((RenderingEventArgs)e).RenderingTime;
        if (renderingTime == _lastRenderTime)
        {
            return; // WPF may raise Rendering more than once per frame
        }

        double dt = _lastRenderTime == TimeSpan.Zero ? 1.0 / 60 : (renderingTime - _lastRenderTime).TotalSeconds;
        double intervalMs = _lastRenderTime == TimeSpan.Zero ? 0 : dt * 1000;
        _lastRenderTime = renderingTime;
        _handlerClock.Restart();
        Tick(dt);
        _handlerClock.Stop();
        Stats.Record(intervalMs, _handlerClock.Elapsed.TotalMilliseconds);
        if (ShowStats && ++_statsTick % 6 == 0)
        {
            _stats.Text = Stats.Overlay();
        }
    }

    private void Tick(double dt)
    {
        _scale.Step(dt);
        _opacity.Step(dt);
        if (_exiting && _pendingExitDelay > 0)
        {
            _pendingExitDelay -= dt;
            if (_pendingExitDelay <= 0)
            {
                StartExitTweens();
            }
        }

        _exitScale.Step(dt);
        foreach (var slice in _slices)
        {
            slice.Step(dt);
        }

        _pill.Step(dt);
        if (_outgoing is not null)
        {
            _outRotation.Step(dt);
            _outOpacity.Step(dt);
            _outgoingRotation.Angle = _outRotation.Value;
            _outgoing.Opacity = _outOpacity.Value;
            if (_outOpacity.IsDone)
            {
                DropOutgoing();
            }
        }

        Apply();
        if (_exiting && _pendingExitDelay <= 0 && _opacity.IsDone)
        {
            var done = _exitDone;
            _exiting = false;
            _exitDone = null;
            Unsubscribe();
            done?.Invoke();
        }
    }

    private void Apply()
    {
        double s = _scale.Value * _exitScale.Value;
        _rootScale.ScaleX = s;
        _rootScale.ScaleY = s;
        _root.Opacity = _opacity.Value;
        _captionHost.Opacity = _opacity.Value;
        foreach (var slice in _slices)
        {
            slice.Apply();
        }
    }

    private void DropOutgoing()
    {
        if (_outgoing is not null)
        {
            _root.Children.Remove(_outgoing);
            _outgoing = null;
        }
    }

    // ------------------------------------------------------------------ building
    private void BuildDisk(BitmapSource? backdrop)
    {
        var m = _metrics;
        var p = _palette;
        var c = m.Center;
        double r = m.DiskRadius;
        _disk.Children.Clear();

        // Soft drop shadow (rasterised once).
        var shadow = new System.Windows.Shapes.Ellipse
        {
            Width = 2 * r,
            Height = 2 * r,
            Fill = Brushes.Black,
            Opacity = p.ShadowOpacity,
            Effect = new BlurEffect { Radius = p.ShadowBlur * m.Scale, RenderingBias = RenderingBias.Performance },
            CacheMode = Cache(),
        };
        SetLeft(shadow, c.X - r);
        SetTop(shadow, c.Y - r + (p.ShadowOffsetY * m.Scale));
        _disk.Children.Add(shadow);

        if (p.Style == WheelStyle.Liquid && _liquidScreen is not null)
        {
            double px = _liquidScreen.Scale;
            var plate = _liquidScreen.Clone();
            var layer = LiquidGlass.Render(_liquidScreen, new CircleGlass(new Point(c.X * px, c.Y * px), r * px), PlateOptics(px), compositeInto: plate);
            _liquidPlate = plate;
            _disk.Children.Add(GlassImage(layer, px));
        }
        else if (p.Style == WheelStyle.Glass)
        {
            if (backdrop is not null)
            {
                var image = new Image
                {
                    Source = backdrop,
                    Width = m.WindowWidth,
                    Height = m.WindowHeight,
                    Stretch = Stretch.Fill,
                    Clip = new EllipseGeometry(c, r, r),
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                _disk.Children.Add(image);
            }

            var glass = new Grid { Width = 2 * r, Height = 2 * r, CacheMode = Cache() };
            glass.Children.Add(new System.Windows.Shapes.Ellipse { Fill = new SolidColorBrush(backdrop is null ? WithAlpha(p.GlassTint, 0xE6) : p.GlassTint) });
            // Frutiger-Aero gloss on the upper half.
            glass.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Fill = new LinearGradientBrush(
                    new GradientStopCollection
                    {
                        new(WithAlpha(Colors.White, (byte)(p.Dark ? 0x26 : 0x73)), 0),
                        new(WithAlpha(Colors.White, 0x10), 0.42),
                        new(WithAlpha(Colors.White, 0), 0.55),
                    }, 90),
            });
            glass.Children.Add(new System.Windows.Shapes.Ellipse
            {
                StrokeThickness = 1.2 * m.Scale,
                Stroke = new LinearGradientBrush(
                    new GradientStopCollection { new(p.DiskRim, 0), new(WithAlpha(p.DiskRim, 0x22), 0.7), new(WithAlpha(p.DiskRim, 0x55), 1) }, 90),
            });
            SetLeft(glass, c.X - r);
            SetTop(glass, c.Y - r);
            _disk.Children.Add(glass);
        }
        else
        {
            var disk = new Grid { Width = 2 * r, Height = 2 * r, CacheMode = Cache() };
            disk.Children.Add(new System.Windows.Shapes.Ellipse { Fill = new SolidColorBrush(p.Disk) });
            disk.Children.Add(new System.Windows.Shapes.Ellipse { Stroke = new SolidColorBrush(p.DiskRim), StrokeThickness = 1 });
            SetLeft(disk, c.X - r);
            SetTop(disk, c.Y - r);
            _disk.Children.Add(disk);
        }
    }

    private void BuildSlices(Canvas host, WheelModel model, bool stagger)
    {
        int n = model.Slices.Count;
        for (int i = 0; i < n; i++)
        {
            var slice = model.Slices[i];
            var glass = _liquidPlate is null ? null : SliceGlass(i, n);
            var visual = new SliceVisual(slice, i, n, _metrics, _palette, _palette.SliceColor(slice), glass, _liquidPlate?.Scale ?? 1,
                stagger ? i * 0.012 : 0, _animate);
            host.Children.Add(visual);
            _slices.Add(visual);
        }
    }

    private void BuildCenter(string centerText)
    {
        var m = _metrics;
        var p = _palette;
        var c = m.Center;
        double r = m.CenterRadius;
        _center.Children.Clear();

        if (_liquidPlate is not null)
        {
            double px = _liquidPlate.Scale;
            var lens = LiquidGlass.Render(_liquidPlate, new CircleGlass(new Point(c.X * px, c.Y * px), r * px), CenterOptics(px));
            _center.Children.Add(GlassImage(lens, px));
        }
        else
        {
            var circle = new Grid { Width = 2 * r, Height = 2 * r, CacheMode = Cache() };
            circle.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Fill = new SolidColorBrush(p.CenterFill),
                Effect = p.Style == WheelStyle.Glass ? null : new DropShadowEffect { BlurRadius = 10 * m.Scale, ShadowDepth = 1.5 * m.Scale, Direction = 270, Opacity = p.Dark ? 0.45 : 0.12 },
            });
            if (p.Style == WheelStyle.Glass)
            {
                circle.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    StrokeThickness = 1.1 * m.Scale,
                    Stroke = new LinearGradientBrush(p.Specular, WithAlpha(p.Specular, 0x10), 90),
                });
            }

            SetLeft(circle, c.X - r);
            SetTop(circle, c.Y - r);
            _center.Children.Add(circle);
        }

        double pillW = (2 * r) - (8 * m.Scale);
        double pillH = 28 * m.Scale;
        var pillBack = new Border
        {
            Width = pillW,
            Height = pillH,
            CornerRadius = new CornerRadius(14 * m.Scale),
            Background = new SolidColorBrush(p.PillFill),
            Effect = new DropShadowEffect { BlurRadius = 8 * m.Scale, ShadowDepth = 1.5 * m.Scale, Direction = 270, Opacity = p.Dark ? 0.4 : 0.14 },
            CacheMode = Cache(),
        };
        SetLeft(pillBack, c.X - (pillW / 2));
        SetTop(pillBack, c.Y - (pillH / 2));
        _center.Children.Add(pillBack);

        _pill.Configure(pillW - (10 * m.Scale), pillH, 12 * m.Scale, p.PillText, m.Scale);
        SetLeft(_pill, c.X - ((pillW - (10 * m.Scale)) / 2));
        SetTop(_pill, c.Y - (pillH / 2));
        _center.Children.Add(_pill);
        _pill.SetImmediate(CenterLabel(centerText));
    }

    private void BuildCaption()
    {
        var m = _metrics;
        _caption.FontFamily = TextFamily;
        _caption.FontSize = 12 * m.Scale;
        _caption.MaxWidth = m.WindowWidth - (40 * m.Scale);
        _caption.Foreground = new SolidColorBrush(_palette.Caption);
        // A capsule behind the caption keeps it readable over whatever is under the wheel.
        _captionBox.Background = new SolidColorBrush(_palette.CaptionBack);
        _captionBox.CornerRadius = new CornerRadius(11 * m.Scale);
        _captionBox.Padding = new Thickness(10 * m.Scale, 3 * m.Scale, 10 * m.Scale, 4 * m.Scale);
        _captionHost.Width = m.WindowWidth;
        SetLeft(_captionHost, 0);
        SetTop(_captionHost, m.Center.Y + m.DiskRadius + (6 * m.Scale));
        SetCaption(string.Empty, warning: false);
    }

    private void SetCaption(string text, bool warning)
    {
        _caption.Text = text;
        _captionBox.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        _caption.Foreground = new SolidColorBrush(warning ? (_palette.Dark ? Color.FromRgb(0xFF, 0xB4, 0x6A) : Color.FromRgb(0xA8, 0x4B, 0x00)) : _palette.Caption);
    }

    // ------------------------------------------------------------------ liquid glass
    private GlassOptics PlateOptics(double px) => new()
    {
        Bevel = 16 * _metrics.Scale * px,
        Refraction = 7.5 * _metrics.Scale * px,
        Dispersion = 0.12,
        Saturation = 1.12,
        Tint = _palette.GlassTint,
        Specular = _palette.Dark ? 0.42 : 0.6,
        EdgeLight = _palette.Dark ? 0.38 : 0.55,
        Shade = 0.12,
    };

    private GlassOptics SliceOptics(double px) => new()
    {
        Bevel = 9 * _metrics.Scale * px,
        Refraction = 4.2 * _metrics.Scale * px,
        Dispersion = 0.08,
        Tint = _palette.SliceTint,
        Specular = _palette.Dark ? 0.35 : 0.5,
        EdgeLight = _palette.Dark ? 0.4 : 0.55,
        Shade = 0.1,
    };

    private GlassOptics CenterOptics(double px) => new()
    {
        Bevel = 12 * _metrics.Scale * px,
        Refraction = 5 * _metrics.Scale * px,
        Magnify = 1.18,
        Dispersion = 0.1,
        Tint = WithAlpha(_palette.GlassTint, (byte)(_palette.GlassTint.A * 0.8)),
        Specular = _palette.Dark ? 0.4 : 0.55,
        EdgeLight = _palette.Dark ? 0.4 : 0.55,
        Shade = 0.1,
    };

    private GlassLayer SliceGlass(int index, int count)
    {
        var m = _metrics;
        double px = _liquidPlate!.Scale;
        var center = new Point(m.Center.X * px, m.Center.Y * px);
        IGlassShape shape;
        if (count <= 1)
        {
            shape = new RingGlass(center, m.SliceInnerRadius * px, m.SliceOuterRadius * px);
        }
        else
        {
            var bounds = SliceGeometry.Create(m.Center, m.SliceInnerRadius, m.SliceOuterRadius, index, count, m.Gap, m.CornerRadius).Bounds;
            double fillet = SliceGeometry.FilletRadius(m.SliceInnerRadius, m.SliceOuterRadius, count, m.Gap, m.CornerRadius);
            shape = new SectorGlass(center, m.SliceInnerRadius * px, m.SliceOuterRadius * px, WheelMath.CenterAngle(index, count), Math.PI / count,
                m.Gap / 2 * px, fillet * px, new Rect(bounds.X * px, bounds.Y * px, bounds.Width * px, bounds.Height * px));
        }

        return LiquidGlass.Render(_liquidPlate, shape, SliceOptics(px));
    }

    /// <summary>A rendered piece of glass, placed on its exact pixels.</summary>
    internal static Image GlassImage(GlassLayer layer, double px)
    {
        var image = new Image
        {
            Source = layer.Bitmap,
            Width = layer.Bounds.Width / px,
            Height = layer.Bounds.Height / px,
            Stretch = Stretch.Fill,
        };
        SetLeft(image, layer.Bounds.X / px);
        SetTop(image, layer.Bounds.Y / px);
        return image;
    }

    /// <summary>Centre text: the file name shortened in the middle ("relat…final.pdf"), or "3 arquivos".</summary>
    private string CenterLabel(string text) =>
        TextFit.MiddleEllipsis(text, LabelFamily, FontWeights.SemiBold, 12 * _metrics.Scale, (2 * _metrics.CenterRadius) - (20 * _metrics.Scale));

    internal static BitmapCache Cache() => new() { EnableClearType = false, SnapsToDevicePixels = true };

    internal static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    internal static Color Lighten(Color c, double amount) => Color.FromArgb(c.A,
        (byte)(c.R + ((255 - c.R) * amount)), (byte)(c.G + ((255 - c.G) * amount)), (byte)(c.B + ((255 - c.B) * amount)));

    // ------------------------------------------------------------------ one slice
    private sealed class SliceVisual : Canvas
    {
        private readonly WheelSlice _data;
        private readonly bool _animate;
        private readonly Vector _direction;
        private readonly double _popOut;
        private readonly double _entryDistance;
        private readonly TranslateTransform _translate = new();
        private readonly ScaleTransform _pulseScale = new(1, 1);
        private readonly UIElement _shadow;
        private readonly UIElement _accent;
        private readonly UIElement _labelDark;
        private readonly UIElement _labelLight;
        private readonly double _shadowStrength;
        private readonly Spring _entry = new(0);
        private readonly Spring _sel = new(0);
        private readonly Tween _color = new(0);
        private readonly Spring _pulse = new(1, 700, 22);
        private double _delay;

        /// <param name="color">What the slice lights up in (its format's colour or the accent).</param>
        /// <param name="glass">Liquid glass style: the rendered pane of glass for this slice.</param>
        /// <param name="pixelScale">Physical pixels per DIP of <paramref name="glass"/>.</param>
        public SliceVisual(WheelSlice data, int index, int count, WheelMetrics m, WheelPalette p, Color color, GlassLayer? glass, double pixelScale,
            double delay, bool animate)
        {
            _data = data;
            _animate = animate;
            _delay = delay;
            var c = m.Center;
            double angle = WheelMath.CenterAngle(index, count);
            _direction = count == 1 ? new Vector(0, 0) : new Vector(Math.Cos(angle), Math.Sin(angle));
            _popOut = m.PopOut;
            _entryDistance = 8 * m.Scale;
            var labelPoint = SliceGeometry.LabelPoint(c, m.SliceInnerRadius, m.SliceOuterRadius, index, count);
            _pulseScale.CenterX = labelPoint.X;
            _pulseScale.CenterY = labelPoint.Y;
            var transforms = new TransformGroup();
            transforms.Children.Add(_pulseScale);
            transforms.Children.Add(_translate);
            RenderTransform = transforms;

            var geometry = SliceGeometry.Create(c, m.SliceInnerRadius, m.SliceOuterRadius, index, count, m.Gap, m.CornerRadius);
            var bounds = geometry.Bounds;
            _shadowStrength = p.Style switch
            {
                WheelStyle.Neumorphic when !p.Dark => 0.3,
                WheelStyle.Liquid when !p.Dark => 0.4,
                _ => 0.55,
            };

            // Shadow under the popped-out slice (hidden until selected).
            _shadow = new System.Windows.Shapes.Path
            {
                Data = geometry,
                Fill = Brushes.Black,
                Opacity = 0,
                Effect = new BlurEffect { Radius = 12 * m.Scale, RenderingBias = RenderingBias.Performance },
                RenderTransform = new TranslateTransform(0, 4 * m.Scale),
                CacheMode = Cache(),
            };
            Children.Add(_shadow);
            Children.Add(glass is not null ? BuildLiquidRest(glass, pixelScale) : BuildRest(geometry, bounds, labelPoint, m, p));
            _accent = BuildAccent(geometry, bounds, p, m, color);
            Children.Add(_accent);

            // Convert wheel with format colours: a short bar of the format's colour under the label.
            Color? marker = p.FormatColors && data.Kind == SliceKind.Format && FormatColors.For(data.Id) is { } mark
                ? (p.Dark && p.Style != WheelStyle.Liquid ? Lighten(mark, 0.3) : mark)
                : null;
            // On clear glass the label follows the brightness of what is behind it, with a soft halo.
            var (restLabel, restHalo) = glass is null
                ? (p.Label, (Color?)null)
                : glass.MeanLuminance > 0.6 ? (Color.FromRgb(0x0B, 0x0B, 0x10), Colors.White) : (Colors.White, (Color?)Colors.Black);
            _labelDark = BuildLabel(data, labelPoint, index, count, m, restLabel, restHalo, marker);
            _labelLight = BuildLabel(data, labelPoint, index, count, m, p.SelectedLabel, glass is null ? null : Colors.Black,
                marker is null ? null : WithAlpha(Colors.White, 0xD9));
            _labelLight.Opacity = 0;
            Children.Add(_labelDark);
            Children.Add(_labelLight);

            if (animate)
            {
                _entry.Snap(0);
            }
            else
            {
                _entry.Snap(1);
            }
        }

        public void SetSelected(bool selected, bool animate)
        {
            double selTarget = selected ? (_data.Enabled ? 1 : 0.35) : 0;
            double colorTarget = selected && _data.Enabled ? 1 : 0;
            if (animate)
            {
                _sel.Target = selTarget;
                _color.Start(colorTarget, 0.09, Ease.Linear);
            }
            else
            {
                // Reduced motion: colour only, no movement.
                _sel.Snap(0);
                _color.Start(colorTarget, 0.06, Ease.Linear);
            }
        }

        public void Pulse()
        {
            _pulse.Snap(1);
            _pulse.Kick(1.6); // ≈ 1 → 1.06 → 1
        }

        public void Step(double dt)
        {
            if (_delay > 0)
            {
                _delay -= dt;
                if (_delay <= 0)
                {
                    _entry.Target = 1;
                }
            }
            else if (_entry.Target != 1)
            {
                _entry.Target = 1;
            }

            _entry.Step(dt);
            _sel.Step(dt);
            _color.Step(dt);
            _pulse.Step(dt);
        }

        public void Apply()
        {
            double entry = Math.Clamp(_entry.Value, 0, 1.2);
            double distance = (_sel.Value * _popOut) - ((1 - entry) * _entryDistance);
            _translate.X = _direction.X * distance;
            _translate.Y = _direction.Y * distance;
            _shadow.Opacity = Math.Clamp(_sel.Value, 0, 1) * _shadowStrength;
            double color = _color.Value;
            _accent.Opacity = color;
            _labelLight.Opacity = color;
            _labelDark.Opacity = 1 - color;
            _pulseScale.ScaleX = _pulse.Value;
            _pulseScale.ScaleY = _pulse.Value;
            Opacity = (_data.Enabled ? 1 : 0.35) * Math.Clamp(entry, 0, 1);
        }

        private static UIElement BuildRest(Geometry geometry, Rect bounds, Point labelPoint, WheelMetrics m, WheelPalette p)
        {
            var group = new Canvas { CacheMode = Cache() };
            Brush fill;
            if (p.Style == WheelStyle.Glass)
            {
                fill = new LinearGradientBrush(
                    new GradientStopCollection { new(p.SliceCenter, 0), new(p.SliceEdge, 1) },
                    new Point(0, bounds.Top), new Point(0, bounds.Bottom)) { MappingMode = BrushMappingMode.Absolute };
            }
            else
            {
                double radius = Math.Max(bounds.Width, bounds.Height) * 0.75;
                fill = new RadialGradientBrush(p.SliceCenter, p.SliceEdge)
                {
                    MappingMode = BrushMappingMode.Absolute,
                    Center = labelPoint,
                    GradientOrigin = labelPoint - new Vector(6 * m.Scale, 8 * m.Scale),
                    RadiusX = radius,
                    RadiusY = radius,
                };
            }

            group.Children.Add(new System.Windows.Shapes.Path { Data = geometry, Fill = fill });

            // "Pillow" relief: an inner light band pushed to the top-left and an inner shade to the bottom-right.
            var relief = new Canvas { Clip = geometry };
            double offset = 3 * m.Scale;
            relief.Children.Add(new System.Windows.Shapes.Path
            {
                Data = geometry,
                Stroke = new SolidColorBrush(p.InnerLight),
                StrokeThickness = 9 * m.Scale,
                Effect = new BlurEffect { Radius = 7 * m.Scale, RenderingBias = RenderingBias.Performance },
                RenderTransform = new TranslateTransform(offset, offset),
            });
            relief.Children.Add(new System.Windows.Shapes.Path
            {
                Data = geometry,
                Stroke = new SolidColorBrush(p.InnerShade),
                StrokeThickness = 9 * m.Scale,
                Effect = new BlurEffect { Radius = 7 * m.Scale, RenderingBias = RenderingBias.Performance },
                RenderTransform = new TranslateTransform(-offset, -offset),
            });
            group.Children.Add(relief);

            Brush stroke = p.Style == WheelStyle.Glass
                ? new LinearGradientBrush(
                    new GradientStopCollection { new(p.Specular, 0), new(WithAlpha(p.Specular, 0x18), 0.65), new(WithAlpha(p.Specular, 0x40), 1) },
                    new Point(0, bounds.Top), new Point(0, bounds.Bottom)) { MappingMode = BrushMappingMode.Absolute }
                : new SolidColorBrush(p.SliceStroke);
            group.Children.Add(new System.Windows.Shapes.Path { Data = geometry, Stroke = stroke, StrokeThickness = p.Style == WheelStyle.Glass ? 1.2 * m.Scale : 1 });
            return group;
        }

        private static UIElement BuildLiquidRest(GlassLayer glass, double pixelScale)
        {
            var group = new Canvas();
            group.Children.Add(GlassImage(glass, pixelScale));
            return group;
        }

        private static UIElement BuildAccent(Geometry geometry, Rect bounds, WheelPalette p, WheelMetrics m, Color color)
        {
            var group = new Canvas { CacheMode = Cache(), Opacity = 0 };
            if (p.Style == WheelStyle.Liquid)
            {
                // Tinted glass: the colour sits on the glass, which still shows (and bends) what is behind it.
                group.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = geometry,
                    Fill = new LinearGradientBrush(
                        new GradientStopCollection { new(WithAlpha(Lighten(color, 0.2), 0xCC), 0), new(WithAlpha(color, 0xB8), 0.55), new(WithAlpha(color, 0xD1), 1) },
                        new Point(0, bounds.Top), new Point(0, bounds.Bottom)) { MappingMode = BrushMappingMode.Absolute },
                });
                group.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = geometry,
                    StrokeThickness = 1.2 * m.Scale,
                    Stroke = new LinearGradientBrush(
                        new GradientStopCollection { new(WithAlpha(Colors.White, 0xE6), 0), new(WithAlpha(Colors.White, 0x33), 0.6), new(WithAlpha(Colors.White, 0x8C), 1) },
                        new Point(0, bounds.Top), new Point(0, bounds.Bottom)) { MappingMode = BrushMappingMode.Absolute },
                });
            }
            else if (p.Style == WheelStyle.Glass)
            {
                group.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = geometry,
                    Fill = new LinearGradientBrush(
                        new GradientStopCollection { new(WithAlpha(Lighten(color, 0.28), 0xF2), 0), new(WithAlpha(color, 0xE6), 0.6), new(WithAlpha(color, 0xF2), 1) },
                        new Point(0, bounds.Top), new Point(0, bounds.Bottom)) { MappingMode = BrushMappingMode.Absolute },
                });
                // Glossy highlight on the upper part of the selected pane.
                group.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = geometry,
                    Fill = new LinearGradientBrush(
                        new GradientStopCollection { new(WithAlpha(Colors.White, 0x80), 0), new(WithAlpha(Colors.White, 0x14), 0.45), new(WithAlpha(Colors.White, 0), 0.55) },
                        new Point(0, bounds.Top), new Point(0, bounds.Bottom)) { MappingMode = BrushMappingMode.Absolute },
                });
                group.Children.Add(new System.Windows.Shapes.Path { Data = geometry, Stroke = new SolidColorBrush(WithAlpha(Colors.White, 0xB3)), StrokeThickness = 1.2 * m.Scale });
            }
            else
            {
                group.Children.Add(new System.Windows.Shapes.Path { Data = geometry, Fill = new SolidColorBrush(color) });
                group.Children.Add(new System.Windows.Shapes.Path { Data = geometry, Stroke = new SolidColorBrush(WithAlpha(Colors.White, 0x40)), StrokeThickness = 1 });
            }

            return group;
        }

        /// <param name="halo">Soft glow around the text (liquid glass, where the background can be anything).</param>
        /// <param name="marker">Colour of the short bar under a format label, if any.</param>
        private static UIElement BuildLabel(WheelSlice data, Point at, int index, int count, WheelMetrics m, Color color, Color? halo, Color? marker)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            double available = AvailableWidth(index, count, m);
            FrameworkElement content;
            if (data.Kind == SliceKind.Format)
            {
                double size = TextFit.FitSize(data.Label, LabelFamily, FontWeights.ExtraBold, 14 * m.Scale, 9 * m.Scale, available * 0.92, 1);
                content = new TextBlock
                {
                    Text = data.Label,
                    FontFamily = LabelFamily,
                    FontWeight = FontWeights.ExtraBold,
                    FontSize = size,
                    Foreground = brush,
                    TextAlignment = TextAlignment.Center,
                };
            }
            else
            {
                double size = TextFit.FitSize(data.Label, LabelFamily, FontWeights.Bold, 9.5 * m.Scale, 7 * m.Scale, available * 0.9, 2);
                var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                panel.Children.Add(new SymbolIcon
                {
                    Symbol = SliceIcons.For(data.IconKey),
                    FontSize = 16 * m.Scale,
                    Foreground = brush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 2 * m.Scale),
                });
                panel.Children.Add(new TextBlock
                {
                    Text = data.Label,
                    FontFamily = LabelFamily,
                    FontWeight = FontWeights.Bold,
                    FontSize = size,
                    Foreground = brush,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.WrapWithOverflow,
                    MaxWidth = available,
                    LineHeight = size * 1.1,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                });
                content = panel;
            }

            if (marker is { } markerColor)
            {
                content.HorizontalAlignment = HorizontalAlignment.Center;
                var stack = new StackPanel();
                stack.Children.Add(content);
                stack.Children.Add(new Border
                {
                    Width = 14 * m.Scale,
                    Height = 3 * m.Scale,
                    CornerRadius = new CornerRadius(1.5 * m.Scale),
                    Background = new SolidColorBrush(markerColor),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2 * m.Scale, 0, 0),
                });
                content = stack;
            }

            if (halo is { } haloColor)
            {
                content.Effect = new DropShadowEffect { Color = haloColor, ShadowDepth = 0, BlurRadius = 10 * m.Scale, Opacity = 0.9, RenderingBias = RenderingBias.Quality };
                content.CacheMode = Cache();
            }

            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var desired = content.DesiredSize;
            SetLeft(content, at.X - (desired.Width / 2));
            SetTop(content, at.Y - (desired.Height / 2));
            return content;
        }

        /// <summary>Horizontal room for a label: the chord of the slice at the label radius, minus padding.</summary>
        private static double AvailableWidth(int index, int count, WheelMetrics m)
        {
            double ring = m.SliceOuterRadius - m.SliceInnerRadius;
            if (count <= 2)
            {
                return ring * 2.2;
            }

            double r = (m.SliceInnerRadius + m.SliceOuterRadius) / 2;
            double chord = (2 * r * Math.Sin(Math.PI / count)) - m.Gap - (10 * m.Scale);
            // Slices on the left/right have more horizontal room (the label runs along the radius).
            double angle = WheelMath.CenterAngle(index, count);
            double horizontality = Math.Abs(Math.Cos(angle));
            return Math.Max(chord, (chord * (1 - horizontality)) + (ring * 0.95 * horizontality));
        }
    }

    // ------------------------------------------------------------------ centre pill text
    private sealed class PillText : Canvas
    {
        private readonly TextBlock _current = new();
        private readonly TextBlock _previous = new();
        private readonly Tween _progress = new(1);
        private double _slide;

        public PillText()
        {
            foreach (var t in new[] { _previous, _current })
            {
                t.FontFamily = LabelFamily;
                t.FontWeight = FontWeights.SemiBold;
                t.TextAlignment = TextAlignment.Center;
                t.TextTrimming = TextTrimming.CharacterEllipsis;
                t.RenderTransform = new TranslateTransform();
                Children.Add(t);
            }

            ClipToBounds = true;
        }

        public void Configure(double width, double height, double fontSize, Color color, double scale)
        {
            Width = width;
            Height = height;
            _slide = 6 * scale;
            var brush = new SolidColorBrush(color);
            foreach (var t in new[] { _previous, _current })
            {
                t.Width = width;
                t.FontSize = fontSize;
                t.Foreground = brush;
                SetTop(t, (height - (fontSize * 1.33)) / 2);
            }
        }

        public void SetImmediate(string text)
        {
            _current.Text = text;
            _previous.Text = string.Empty;
            _progress.Snap(1);
            Step(0);
        }

        /// <summary>Vertical 6-px slide + crossfade from the old text to the new one.</summary>
        public void Transition(string text, bool animate)
        {
            if (_current.Text == text)
            {
                return;
            }

            _previous.Text = _current.Text;
            _current.Text = text;
            _progress.Snap(0);
            _progress.Start(1, animate ? 0.14 : 0.06);
            Step(0);
        }

        public void Step(double dt)
        {
            _progress.Step(dt);
            double t = _progress.Value;
            _current.Opacity = t;
            _previous.Opacity = 1 - t;
            ((TranslateTransform)_current.RenderTransform).Y = (1 - t) * _slide;
            ((TranslateTransform)_previous.RenderTransform).Y = -t * _slide;
        }
    }
}

/// <summary>Font-size fitting and middle ellipsis based on measured text.</summary>
public static class TextFit
{
    public static double Measure(string text, FontFamily family, FontWeight weight, double size)
    {
        var typeface = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size, Brushes.Black, 1.0);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    /// <summary>Largest size in [min, start] at which every word fits on at most <paramref name="maxLines"/> lines.</summary>
    public static double FitSize(string text, FontFamily family, FontWeight weight, double start, double min, double maxWidth, int maxLines)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (double size = start; size >= min; size -= 0.5)
        {
            if (words.All(w => Measure(w, family, weight, size) <= maxWidth) && Lines(words, family, weight, size, maxWidth) <= maxLines)
            {
                return size;
            }
        }

        return min;
    }

    public static string MiddleEllipsis(string text, FontFamily family, FontWeight weight, double size, double maxWidth)
    {
        if (Measure(text, family, weight, size) <= maxWidth)
        {
            return text;
        }

        int keep = text.Length;
        while (keep > 2)
        {
            keep--;
            int head = (keep + 1) / 2;
            int tail = keep - head;
            string candidate = string.Concat(text.AsSpan(0, head), "…", text.AsSpan(text.Length - tail));
            if (Measure(candidate, family, weight, size) <= maxWidth)
            {
                return candidate;
            }
        }

        return "…";
    }

    private static int Lines(string[] words, FontFamily family, FontWeight weight, double size, double maxWidth)
    {
        int lines = 1;
        double space = Measure(" ", family, weight, size);
        double current = 0;
        foreach (var word in words)
        {
            double w = Measure(word, family, weight, size);
            if (current > 0 && current + space + w > maxWidth)
            {
                lines++;
                current = w;
            }
            else
            {
                current = current > 0 ? current + space + w : w;
            }
        }

        return lines;
    }
}

/// <summary>Fluent System Icons for tool and action slices.</summary>
public static class SliceIcons
{
    public static SymbolRegular For(string? key) => key switch
    {
        FormatCatalog.ToolIds.Compress => SymbolRegular.ArrowMinimize24,
        FormatCatalog.ToolIds.Metadata => SymbolRegular.Tag24,
        FormatCatalog.ToolIds.Edit => SymbolRegular.ImageEdit24,
        FormatCatalog.ToolIds.Annotate => SymbolRegular.Pen24,
        FormatCatalog.ToolIds.Background => SymbolRegular.ColorBackground24,
        FormatCatalog.ToolIds.Crop => SymbolRegular.Crop24,
        FormatCatalog.ToolIds.Redact => SymbolRegular.EyeOff24,
        FormatCatalog.ToolIds.Mute => SymbolRegular.SpeakerMute24,
        FormatCatalog.ToolIds.Trim => SymbolRegular.Cut24,
        FormatCatalog.ToolIds.Speed => SymbolRegular.TopSpeed24,
        FormatCatalog.ToolIds.Frame => SymbolRegular.Image24,
        FormatCatalog.ToolIds.Split => SymbolRegular.SplitVertical24,
        FormatCatalog.ToolIds.Normalize => SymbolRegular.DataBarVertical24,
        FormatCatalog.ToolIds.Visualize => SymbolRegular.Pulse24,
        FormatCatalog.ToolIds.Channels => SymbolRegular.Speaker224,
        FormatCatalog.ToolIds.Beep => SymbolRegular.Alert24,
        FormatCatalog.ToolIds.Organize => SymbolRegular.Grid24,
        FormatCatalog.ToolIds.Extract => SymbolRegular.FolderOpen24,
        FormatCatalog.ToolIds.CreatePdf => SymbolRegular.DocumentPdf24,
        FormatCatalog.ToolIds.Collage => SymbolRegular.LayoutCellFour24,
        FormatCatalog.ToolIds.JoinVideos => SymbolRegular.Link24,
        FormatCatalog.ToolIds.MergePdfs => SymbolRegular.DocumentMultiple24,
        FormatCatalog.ActionIds.Share => SymbolRegular.Share24,
        FormatCatalog.ActionIds.Float => SymbolRegular.Pin24,
        FormatCatalog.ActionIds.Copy => SymbolRegular.Copy24,
        FormatCatalog.ActionIds.Move => SymbolRegular.FolderArrowRight24,
        FormatCatalog.ActionIds.CopyPath => SymbolRegular.Clipboard24,
        FormatCatalog.ActionIds.Terminal => SymbolRegular.WindowConsole20,
        _ => SymbolRegular.Circle24,
    };

    /// <summary>Icon for a file category (HUD, settings).</summary>
    public static SymbolRegular ForCategory(Category? category) => category switch
    {
        Category.Image => SymbolRegular.Image24,
        Category.Video => SymbolRegular.Video24,
        Category.Audio => SymbolRegular.MusicNote224,
        Category.Pdf => SymbolRegular.DocumentPdf24,
        Category.Document => SymbolRegular.DocumentText24,
        Category.Presentation => SymbolRegular.SlideMultiple24,
        Category.Spreadsheet => SymbolRegular.Table24,
        Category.Epub => SymbolRegular.BookOpen24,
        Category.Subtitle => SymbolRegular.ClosedCaption24,
        Category.Archive => SymbolRegular.Archive24,
        _ => SymbolRegular.Document24,
    };
}
