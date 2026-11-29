using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ciranda.App.Wheel;

/// <summary>Opaque BGRA pixels of what is behind the wheel, in the physical pixels of the wheel window.</summary>
public sealed class LiquidSource
{
    private readonly byte[] _bgra;

    public LiquidSource(byte[] bgra, int width, int height, double scale)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (bgra.Length < width * height * 4)
        {
            throw new ArgumentException("The buffer is smaller than width × height × 4.", nameof(bgra));
        }

        _bgra = bgra;
        Width = width;
        Height = height;
        Scale = scale;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Physical pixels per DIP.</summary>
    public double Scale { get; }

    internal byte[] Pixels => _bgra;

    /// <summary>Copies a bitmap (any format) that covers <paramref name="dipWidth"/> DIPs of the window.</summary>
    public static LiquidSource FromBitmap(BitmapSource bitmap, double dipWidth)
    {
        BitmapSource source = bitmap.Format == PixelFormats.Bgra32 || bitmap.Format == PixelFormats.Pbgra32 || bitmap.Format == PixelFormats.Bgr32
            ? bitmap
            : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        int w = source.PixelWidth;
        int h = source.PixelHeight;
        var pixels = new byte[w * h * 4];
        source.CopyPixels(pixels, w * 4, 0);
        for (int i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }

        return new LiquidSource(pixels, w, h, w / dipWidth);
    }

    /// <summary>A flat colour (used when the screen could not be captured).</summary>
    public static LiquidSource Solid(Color color, int width, int height, double scale)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = 255;
        }

        return new LiquidSource(pixels, width, height, scale);
    }

    public LiquidSource Clone() => new((byte[])_bgra.Clone(), Width, Height, Scale);

    public Color PixelAt(int x, int y)
    {
        int i = ((y * Width) + x) * 4;
        return Color.FromRgb(_bgra[i + 2], _bgra[i + 1], _bgra[i]);
    }

    /// <summary>Bilinear sample of one channel (0 = B, 1 = G, 2 = R) at a point in pixel space (pixel centres at +0.5).</summary>
    internal float Sample(int channel, double x, double y)
    {
        double fx = x - 0.5;
        double fy = y - 0.5;
        int x0 = (int)Math.Floor(fx);
        int y0 = (int)Math.Floor(fy);
        float tx = (float)(fx - x0);
        float ty = (float)(fy - y0);
        int x1 = Math.Clamp(x0 + 1, 0, Width - 1);
        int y1 = Math.Clamp(y0 + 1, 0, Height - 1);
        x0 = Math.Clamp(x0, 0, Width - 1);
        y0 = Math.Clamp(y0, 0, Height - 1);
        int row0 = y0 * Width;
        int row1 = y1 * Width;
        float a = _bgra[((row0 + x0) * 4) + channel];
        float b = _bgra[((row0 + x1) * 4) + channel];
        float c = _bgra[((row1 + x0) * 4) + channel];
        float d = _bgra[((row1 + x1) * 4) + channel];
        float top = a + ((b - a) * tx);
        float bottom = c + ((d - c) * tx);
        return top + ((bottom - top) * ty);
    }
}

/// <summary>A shape of glass, as a signed distance field in physical pixels (negative inside).</summary>
public interface IGlassShape
{
    double Distance(double x, double y);

    /// <summary>Pixel rectangle that contains the whole shape.</summary>
    Int32Rect Bounds { get; }

    /// <summary>Optical centre (lens magnification is around this point).</summary>
    Point Center { get; }
}

public sealed class CircleGlass(Point center, double radius) : IGlassShape
{
    public Point Center => center;

    public Int32Rect Bounds => LiquidGlass.Box(new Rect(center.X - radius, center.Y - radius, 2 * radius, 2 * radius));

    public double Distance(double x, double y) => Math.Sqrt(((x - center.X) * (x - center.X)) + ((y - center.Y) * (y - center.Y))) - radius;
}

/// <summary>A full ring (a wheel with a single slice).</summary>
public sealed class RingGlass(Point center, double inner, double outer) : IGlassShape
{
    public Point Center => center;

    public Int32Rect Bounds => LiquidGlass.Box(new Rect(center.X - outer, center.Y - outer, 2 * outer, 2 * outer));

    public double Distance(double x, double y)
    {
        double r = Math.Sqrt(((x - center.X) * (x - center.X)) + ((y - center.Y) * (y - center.Y)));
        return Math.Max(inner - r, r - outer);
    }
}

/// <summary>
/// One wheel slice: an annular sector whose straight edges are pulled in by half the gap, with fillets of radius
/// <paramref name="fillet"/> — the same shape <see cref="SliceGeometry.Create"/> draws. Rounding convex corners by
/// a radius is the same as shrinking the sharp shape by it and growing it back, so the distance is the distance to
/// the shrunk sector minus the fillet radius; around a corner that is the distance to the fillet's centre.
/// </summary>
public sealed class SectorGlass : IGlassShape
{
    private readonly Point _center;
    private readonly double _inner;
    private readonly double _outer;
    private readonly double _halfGap;
    private readonly double _fillet;
    private readonly Rect _bounds;
    private readonly double _cosHalf;
    private readonly double _sinHalf;
    private readonly double _cosMid;
    private readonly double _sinMid;
    private readonly Point _innerCorner;
    private readonly Point _outerCorner;

    public SectorGlass(Point center, double inner, double outer, double centerAngle, double halfStep, double halfGap, double fillet, Rect bounds)
    {
        _center = center;
        _inner = inner;
        _outer = outer;
        _halfGap = halfGap;
        _fillet = fillet;
        _bounds = bounds;
        _cosHalf = Math.Cos(halfStep);
        _sinHalf = Math.Sin(halfStep);
        _cosMid = Math.Cos(centerAngle);
        _sinMid = Math.Sin(centerAngle);
        _innerCorner = Corner(inner + fillet);
        _outerCorner = Corner(outer - fillet);
    }

    public Point Center => _center;

    public Int32Rect Bounds => LiquidGlass.Box(_bounds);

    public double Distance(double x, double y)
    {
        double dx = x - _center.X;
        double dy = y - _center.Y;
        // Rotate so the slice is centred on +X, then fold onto the upper half (the slice is symmetric).
        double lx = (dx * _cosMid) + (dy * _sinMid);
        double ly = Math.Abs((-dx * _sinMid) + (dy * _cosMid));
        double r = Math.Sqrt((lx * lx) + (ly * ly));
        // The sector shrunk by the fillet radius: its ring part and its straight edge (a line through the centre
        // at +halfStep, pulled in by half the gap and then by the fillet).
        double radial = Math.Max(_inner + _fillet - r, r - (_outer - _fillet));
        double across = (ly * _cosHalf) - (lx * _sinHalf) + _halfGap + _fillet;
        double shrunk;
        if (radial > 0 && across > 0)
        {
            var corner = r > (_inner + _outer) / 2 ? _outerCorner : _innerCorner;
            shrunk = Math.Sqrt(((lx - corner.X) * (lx - corner.X)) + ((ly - corner.Y) * (ly - corner.Y)));
        }
        else
        {
            shrunk = Math.Max(radial, across);
        }

        return shrunk - _fillet;
    }

    /// <summary>Fillet centre (local coordinates) at <paramref name="radius"/> from the centre, fillet + gap/2 from the edge line.</summary>
    private Point Corner(double radius)
    {
        double off = _halfGap + _fillet;
        double along = Math.Sqrt(Math.Max(0, (radius * radius) - (off * off)));
        return new Point((along * _cosHalf) + (off * _sinHalf), (along * _sinHalf) - (off * _cosHalf));
    }
}

/// <summary>How one piece of glass bends and lights what is behind it. Lengths are in physical pixels.</summary>
public sealed record GlassOptics
{
    /// <summary>Width of the rounded rim; inside it the glass is flat and the background shows undistorted.</summary>
    public double Bevel { get; init; } = 10;

    /// <summary>How far (px) the rim pulls the background inwards; kept below Bevel / 2 so the image never folds over.</summary>
    public double Refraction { get; init; } = 4;

    /// <summary>Lens magnification around the shape centre (1 = none).</summary>
    public double Magnify { get; init; } = 1;

    /// <summary>Chromatic dispersion at the rim (red bends a little more than blue).</summary>
    public double Dispersion { get; init; } = 0.08;

    public double Saturation { get; init; } = 1;

    /// <summary>Colour laid over the glass; its alpha is the amount.</summary>
    public Color Tint { get; init; } = Colors.Transparent;

    /// <summary>Strength of the rim highlights (light from the top-left, a weaker bounce on the opposite side).</summary>
    public double Specular { get; init; } = 0.5;

    /// <summary>Strength of the thin bright line along the very edge.</summary>
    public double EdgeLight { get; init; } = 0.45;

    /// <summary>Darkening of the lower rim.</summary>
    public double Shade { get; init; } = 0.1;
}

/// <summary>A rendered piece of glass: premultiplied pixels for <see cref="Bounds"/> and their mean luminance.</summary>
public sealed record GlassLayer(BitmapSource Bitmap, Int32Rect Bounds, double MeanLuminance);

/// <summary>
/// "Liquid glass" in software: each piece of the wheel is a slab of clear glass with a rounded rim. Inside the
/// rim the screen behind is reproduced pixel for pixel (so it stays sharp); across the rim it is pulled inwards
/// along the surface normal (refraction, with a touch of dispersion), and the rim catches a highlight. Runs once
/// per wheel opening on a snapshot of the screen; a medium wheel at 150 % takes a few milliseconds.
/// </summary>
public static class LiquidGlass
{
    private const double LightX = -0.6;
    private const double LightY = -0.8;

    public static GlassLayer Render(LiquidSource source, IGlassShape shape, GlassOptics optics, LiquidSource? compositeInto = null)
    {
        var box = Intersect(shape.Bounds, source.Width, source.Height);
        int w = Math.Max(1, box.Width);
        int h = Math.Max(1, box.Height);
        var output = new byte[w * h * 4];
        var rowLuma = new double[h];
        var rowCount = new int[h];
        var center = shape.Center;
        float tintA = optics.Tint.A / 255f;
        float tintR = optics.Tint.R;
        float tintG = optics.Tint.G;
        float tintB = optics.Tint.B;
        float saturation = (float)optics.Saturation;

        if (box.Width > 0 && box.Height > 0)
        {
            Parallel.For(0, h, row =>
            {
                double py = box.Y + row + 0.5;
                double lumaSum = 0;
                int count = 0;
                for (int col = 0; col < w; col++)
                {
                    double px = box.X + col + 0.5;
                    double d = shape.Distance(px, py);
                    if (d >= 0.5)
                    {
                        continue;
                    }

                    double coverage = Math.Min(1, 0.5 - d);
                    double depth = Math.Max(0, -d);
                    double e = Math.Max(0, 1 - (depth / optics.Bevel));
                    double nx = 0;
                    double ny = 0;
                    if (e > 0)
                    {
                        double gx = shape.Distance(px + 0.75, py) - shape.Distance(px - 0.75, py);
                        double gy = shape.Distance(px, py + 0.75) - shape.Distance(px, py - 0.75);
                        double length = Math.Sqrt((gx * gx) + (gy * gy));
                        if (length > 1e-9)
                        {
                            nx = gx / length;
                            ny = gy / length;
                        }
                    }

                    double sx = px;
                    double sy = py;
                    if (optics.Magnify != 1)
                    {
                        sx = center.X + ((px - center.X) / optics.Magnify);
                        sy = center.Y + ((py - center.Y) / optics.Magnify);
                    }

                    double shift = optics.Refraction * e * e;
                    float r, g, b;
                    if (shift > 0.01 && optics.Dispersion > 0)
                    {
                        double sr = shift * (1 + optics.Dispersion);
                        double sb = shift * (1 - optics.Dispersion);
                        r = source.Sample(2, sx - (nx * sr), sy - (ny * sr));
                        g = source.Sample(1, sx - (nx * shift), sy - (ny * shift));
                        b = source.Sample(0, sx - (nx * sb), sy - (ny * sb));
                    }
                    else
                    {
                        double ux = sx - (nx * shift);
                        double uy = sy - (ny * shift);
                        r = source.Sample(2, ux, uy);
                        g = source.Sample(1, ux, uy);
                        b = source.Sample(0, ux, uy);
                    }

                    if (saturation != 1)
                    {
                        float luma = (0.2126f * r) + (0.7152f * g) + (0.0722f * b);
                        r = luma + ((r - luma) * saturation);
                        g = luma + ((g - luma) * saturation);
                        b = luma + ((b - luma) * saturation);
                    }

                    if (tintA > 0)
                    {
                        r += (tintR - r) * tintA;
                        g += (tintG - g) * tintA;
                        b += (tintB - b) * tintA;
                    }

                    if (e > 0 || depth < 1.6)
                    {
                        double facing = (nx * LightX) + (ny * LightY);
                        double highlight = e * e * e * optics.Specular * (Math.Max(0, facing) + (0.4 * Math.Max(0, -facing)));
                        double edge = optics.EdgeLight * Math.Clamp(1.6 - depth, 0, 1) * (0.5 + (0.5 * Math.Max(0, facing)));
                        float light = (float)Math.Min(1, highlight + edge);
                        float shade = (float)(optics.Shade * e * e * Math.Max(0, ny));
                        r = (r * (1 - shade)) + ((255 - (r * (1 - shade))) * light);
                        g = (g * (1 - shade)) + ((255 - (g * (1 - shade))) * light);
                        b = (b * (1 - shade)) + ((255 - (b * (1 - shade))) * light);
                    }

                    r = Math.Clamp(r, 0, 255);
                    g = Math.Clamp(g, 0, 255);
                    b = Math.Clamp(b, 0, 255);
                    if (coverage >= 1)
                    {
                        lumaSum += ((0.2126 * r) + (0.7152 * g) + (0.0722 * b)) / 255;
                        count++;
                    }

                    int o = ((row * w) + col) * 4;
                    float a = (float)coverage;
                    output[o] = (byte)((b * a) + 0.5f);
                    output[o + 1] = (byte)((g * a) + 0.5f);
                    output[o + 2] = (byte)((r * a) + 0.5f);
                    output[o + 3] = (byte)((255 * a) + 0.5f);
                }

                rowLuma[row] = lumaSum;
                rowCount[row] = count;
            });
        }

        if (compositeInto is not null && box.Width > 0 && box.Height > 0)
        {
            Composite(output, box, compositeInto);
        }

        int total = rowCount.Sum();
        double mean = total > 0 ? rowLuma.Sum() / total : 0.5;
        var bitmap = BitmapSource.Create(w, h, 96 * source.Scale, 96 * source.Scale, PixelFormats.Pbgra32, null, output, w * 4);
        bitmap.Freeze();
        return new GlassLayer(bitmap, box, mean);
    }

    /// <summary>Pixel box around a rectangle (in pixels), with a pixel of margin for anti-aliasing.</summary>
    internal static Int32Rect Box(Rect rect)
    {
        int x0 = (int)Math.Floor(rect.Left) - 1;
        int y0 = (int)Math.Floor(rect.Top) - 1;
        int x1 = (int)Math.Ceiling(rect.Right) + 1;
        int y1 = (int)Math.Ceiling(rect.Bottom) + 1;
        return new Int32Rect(x0, y0, x1 - x0, y1 - y0);
    }

    private static Int32Rect Intersect(Int32Rect r, int width, int height)
    {
        int x0 = Math.Max(0, r.X);
        int y0 = Math.Max(0, r.Y);
        int x1 = Math.Min(width, r.X + r.Width);
        int y1 = Math.Min(height, r.Y + r.Height);
        return new Int32Rect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    /// <summary>Lays premultiplied pixels over an opaque image (so later glass refracts this glass).</summary>
    private static void Composite(byte[] layer, Int32Rect box, LiquidSource target)
    {
        var pixels = target.Pixels;
        for (int row = 0; row < box.Height; row++)
        {
            for (int col = 0; col < box.Width; col++)
            {
                int s = ((row * box.Width) + col) * 4;
                int alpha = layer[s + 3];
                if (alpha == 0)
                {
                    continue;
                }

                int t = (((box.Y + row) * target.Width) + box.X + col) * 4;
                int inverse = 255 - alpha;
                pixels[t] = (byte)(layer[s] + ((pixels[t] * inverse) / 255));
                pixels[t + 1] = (byte)(layer[s + 1] + ((pixels[t + 1] * inverse) / 255));
                pixels[t + 2] = (byte)(layer[s + 2] + ((pixels[t + 2] * inverse) / 255));
            }
        }
    }
}
