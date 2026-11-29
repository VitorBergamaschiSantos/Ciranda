using System.Globalization;
using Ciranda.Core.Tools;
using ImageMagick;
using ImageMagick.Drawing;

namespace Ciranda.Engines.Images;

/// <summary>
/// Pixel operations shared by the tool runners and the live previews in the tool windows, so what the user sees
/// is what gets saved.
/// </summary>
public static class ImageEffects
{
    public static MagickColor Color(string hex) => new(hex.StartsWith('#') ? hex : "#" + hex);

    // ------------------------------------------------------------ Edit
    public static void Edit(MagickImage image, EditImageOptions o)
    {
        if (o.Exposure != 0)
        {
            image.Evaluate(Channels.RGB, EvaluateOperator.Multiply, Math.Pow(2, o.Exposure / 50.0));
        }

        if (o.Contrast != 0)
        {
            Contrast(image, o.Contrast / 12.0);
        }

        if (o.Saturation != 0)
        {
            image.Modulate(new Percentage(100), new Percentage(100 + o.Saturation), new Percentage(100));
        }

        if (o.Temperature != 0)
        {
            Temperature(image, o.Temperature);
        }

        if (o.Sharpness > 0)
        {
            image.UnsharpMask(0, 1 + (o.Sharpness / 50.0), o.Sharpness / 60.0, 0.02);
        }
        else if (o.Sharpness < 0)
        {
            image.Blur(0, -o.Sharpness / 25.0);
        }

        switch (o.Filter)
        {
            case ImageFilter.Mono:
                image.Grayscale();
                break;
            case ImageFilter.Sepia:
                image.SepiaTone(new Percentage(80));
                break;
            case ImageFilter.Vivid:
                image.Modulate(new Percentage(102), new Percentage(140), new Percentage(100));
                Contrast(image, 3);
                break;
            case ImageFilter.Fade:
                image.Modulate(new Percentage(105), new Percentage(70), new Percentage(100));
                image.Level(new Percentage(-12), new Percentage(100));
                break;
            case ImageFilter.Noir:
                image.Grayscale();
                Contrast(image, 6);
                break;
            case ImageFilter.Warm:
                Temperature(image, 35);
                break;
            case ImageFilter.Cool:
                Temperature(image, -35);
                break;
        }

        if (o.Vignette != 0)
        {
            Vignette(image, o.Vignette);
        }
    }

    /// <summary>Sigmoidal contrast around the mid-tones: positive increases, negative flattens.</summary>
    private static void Contrast(MagickImage image, double strength)
    {
        if (strength > 0)
        {
            image.SigmoidalContrast(strength);
        }
        else if (strength < 0)
        {
            image.InverseSigmoidalContrast(-strength);
        }
    }

    private static void Temperature(MagickImage image, int amount)
    {
        double k = amount / 400.0;
        image.Evaluate(Channels.Red, EvaluateOperator.Multiply, 1 + k);
        image.Evaluate(Channels.Blue, EvaluateOperator.Multiply, 1 - k);
    }

    /// <summary>Darkens (positive) or lightens (negative) the corners with a radial gradient.</summary>
    private static void Vignette(MagickImage image, int amount)
    {
        string edge = amount > 0 ? "black" : "white";
        using var overlay = new MagickImage($"radial-gradient:none-{edge}", image.Width, image.Height);
        overlay.Evaluate(Channels.Alpha, EvaluateOperator.Multiply, Math.Min(1, Math.Abs(amount) / 100.0));
        image.Composite(overlay, CompositeOperator.Over);
    }

    // ------------------------------------------------------------ Annotate
    public static void Annotate(MagickImage image, IReadOnlyList<Annotation> items)
    {
        foreach (var a in items)
        {
            var color = Color(a.Color);
            var d = new Drawables().StrokeColor(color).StrokeWidth(a.Thickness).StrokeLineCap(LineCap.Round).StrokeLineJoin(LineJoin.Round);
            double x1 = Math.Min(a.X1, a.X2), y1 = Math.Min(a.Y1, a.Y2), x2 = Math.Max(a.X1, a.X2), y2 = Math.Max(a.Y1, a.Y2);
            switch (a.Kind)
            {
                case AnnotationKind.Line:
                    d.FillColor(MagickColors.Transparent).Line(a.X1, a.Y1, a.X2, a.Y2);
                    break;
                case AnnotationKind.Arrow:
                {
                    double angle = Math.Atan2(a.Y2 - a.Y1, a.X2 - a.X1);
                    double head = Math.Max(12, a.Thickness * 4);
                    // Stop the shaft inside the head so the tip stays sharp.
                    double sx = a.X2 - (Math.Cos(angle) * head * 0.6), sy = a.Y2 - (Math.Sin(angle) * head * 0.6);
                    d.FillColor(MagickColors.Transparent).Line(a.X1, a.Y1, sx, sy);
                    d.FillColor(color).StrokeWidth(1).Polygon(
                        new PointD(a.X2, a.Y2),
                        new PointD(a.X2 - (head * Math.Cos(angle - 0.45)), a.Y2 - (head * Math.Sin(angle - 0.45))),
                        new PointD(a.X2 - (head * Math.Cos(angle + 0.45)), a.Y2 - (head * Math.Sin(angle + 0.45))));
                    break;
                }

                case AnnotationKind.Rectangle:
                    d.FillColor(MagickColors.Transparent).Rectangle(x1, y1, x2, y2);
                    break;
                case AnnotationKind.Ellipse:
                    d.FillColor(MagickColors.Transparent).Ellipse((x1 + x2) / 2, (y1 + y2) / 2, (x2 - x1) / 2, (y2 - y1) / 2, 0, 360);
                    break;
                case AnnotationKind.Highlight:
                    d.StrokeWidth(0).FillColor(new MagickColor(color.R, color.G, color.B, (ushort)(Quantum.Max * 0.38))).Rectangle(x1, y1, x2, y2);
                    break;
                case AnnotationKind.Text:
                    d.StrokeWidth(0).FillColor(color).Font("Segoe UI").FontPointSize(Math.Max(10, a.Thickness * 6)).Text(a.X1, a.Y1, a.Text ?? string.Empty);
                    break;
                case AnnotationKind.Number:
                {
                    double r = Math.Max(14, a.Thickness * 3.5);
                    d.StrokeWidth(0).FillColor(color).Circle(a.X1, a.Y1, a.X1 + r, a.Y1);
                    d.FillColor(MagickColors.White).Font("Segoe UI", FontStyleType.Normal, FontWeight.Bold, FontStretch.Normal).FontPointSize(r * 1.1)
                        .TextAlignment(TextAlignment.Center).Text(a.X1, a.Y1 + (r * 0.38), a.Number.ToString(CultureInfo.InvariantCulture));
                    break;
                }
            }

            d.Draw(image);
        }
    }

    // ------------------------------------------------------------ Redact
    public static void Redact(MagickImage image, IEnumerable<PixelBox> boxes, RedactStyle style, string color)
    {
        foreach (var box in boxes.Select(b => Clamp(b, (int)image.Width, (int)image.Height)).Where(b => !b.IsEmpty))
        {
            if (style == RedactStyle.Solid)
            {
                new Drawables().StrokeWidth(0).FillColor(Color(color)).Rectangle(box.X, box.Y, box.X + box.Width, box.Y + box.Height).Draw(image);
                continue;
            }

            // Irreversible blur: pixelate hard, then smooth, so text and faces cannot be recovered.
            using var region = (MagickImage)image.CloneArea(new MagickGeometry(box.X, box.Y, (uint)box.Width, (uint)box.Height));
            region.ResetPage();
            uint w = (uint)Math.Max(1, box.Width / 16), h = (uint)Math.Max(1, box.Height / 16);
            region.Scale(w, h);
            region.Scale((uint)box.Width, (uint)box.Height);
            region.Blur(0, Math.Max(4, Math.Min(box.Width, box.Height) / 12.0));
            image.Composite(region, box.X, box.Y, CompositeOperator.Over);
        }
    }

    public static PixelBox Clamp(PixelBox b, int width, int height)
    {
        int x = Math.Clamp(b.X, 0, width);
        int y = Math.Clamp(b.Y, 0, height);
        return new PixelBox(x, y, Math.Clamp(b.Width, 0, width - x), Math.Clamp(b.Height, 0, height - y));
    }

    // ------------------------------------------------------------ Crop
    /// <summary>The source rectangle a crop keeps (shared with the crop overlay in the window).</summary>
    public static PixelBox CropBox(int width, int height, CropOptions o) => o.Mode switch
    {
        CropMode.Rectangle when o.Box is { } box => Clamp(box, width, height),
        CropMode.Aspect or CropMode.Exact when o.Box is { IsEmpty: false } placed => Clamp(placed, width, height), // positioned by the user (single file)
        CropMode.Aspect => Centered(width, height, o.AspectWidth / o.AspectHeight),
        CropMode.Exact => Centered(width, height, (double)o.ExactWidth / o.ExactHeight),
        _ => new PixelBox(0, 0, width, height),
    };

    public static PixelBox Centered(int width, int height, double aspect)
    {
        int w = width, h = (int)Math.Round(width / aspect);
        if (h > height)
        {
            h = height;
            w = (int)Math.Round(height * aspect);
        }

        return new PixelBox((width - w) / 2, (height - h) / 2, Math.Max(1, w), Math.Max(1, h));
    }

    public static void Crop(MagickImage image, CropOptions o)
    {
        var box = CropBox((int)image.Width, (int)image.Height, o);
        image.Crop(new MagickGeometry(box.X, box.Y, (uint)box.Width, (uint)box.Height));
        image.ResetPage();
        if (o.Mode == CropMode.Exact)
        {
            image.Resize(new MagickGeometry((uint)o.ExactWidth, (uint)o.ExactHeight) { IgnoreAspectRatio = true });
        }
    }

    // ------------------------------------------------------------ Background
    public static MagickImage Background(MagickImage photo, BackgroundOptions o)
    {
        uint w = photo.Width, h = photo.Height;
        double pad = o.PaddingPercent / 100.0 * Math.Max(w, h);
        double minW = w + (2 * pad), minH = h + (2 * pad);
        double aspect = o.AspectWidth > 0 && o.AspectHeight > 0 ? o.AspectWidth / o.AspectHeight : minW / minH;
        double cw = minW, ch = minH;
        if (cw / ch < aspect)
        {
            cw = ch * aspect;
        }
        else
        {
            ch = cw / aspect;
        }

        uint canvasW = (uint)Math.Round(cw), canvasH = (uint)Math.Round(ch);
        var canvas = o.Kind switch
        {
            BackgroundKind.Gradient => new MagickImage($"gradient:{o.Color1}-{o.Color2}", canvasW, canvasH),
            BackgroundKind.Image when o.ImagePath is not null && File.Exists(o.ImagePath) => Cover(o.ImagePath, canvasW, canvasH),
            _ => new MagickImage(Color(o.Color1), canvasW, canvasH),
        };
        canvas.Alpha(AlphaAction.Off);

        using var rounded = (MagickImage)photo.Clone();
        rounded.Alpha(AlphaAction.Set);
        double radius = o.CornerPercent / 100.0 * Math.Min(w, h);
        if (radius > 0.5)
        {
            using var mask = new MagickImage(MagickColors.Transparent, w, h);
            new Drawables().FillColor(MagickColors.White).RoundRectangle(0, 0, w - 1, h - 1, radius, radius).Draw(mask);
            rounded.Composite(mask, CompositeOperator.CopyAlpha);
        }

        int x = (int)((canvasW - w) / 2), y = (int)((canvasH - h) / 2);
        if (o.Shadow)
        {
            using var shadow = (MagickImage)rounded.Clone();
            shadow.Shadow(0, 0, Math.Max(6, Math.Max(w, h) / 60.0), new Percentage(45), MagickColors.Black);
            int offset = (int)Math.Max(4, Math.Max(w, h) / 90.0);
            canvas.Composite(shadow, x - (int)((shadow.Width - w) / 2), y - (int)((shadow.Height - h) / 2) + offset, CompositeOperator.Over);
        }

        canvas.Composite(rounded, x, y, CompositeOperator.Over);
        return canvas;
    }

    private static MagickImage Cover(string path, uint width, uint height)
    {
        var image = ImageIO.Load(path, Core.Catalog.FileClassifier.FormatOf(path)?.Id ?? "jpg");
        image.Resize(new MagickGeometry(width, height) { FillArea = true });
        image.Crop(width, height, Gravity.Center);
        image.ResetPage();
        image.Blur(0, Math.Max(width, height) / 60.0);
        return image;
    }

    // ------------------------------------------------------------ Collage
    public static MagickImage Collage(IReadOnlyList<MagickImage> images, CollageOptions o)
    {
        int n = images.Count, s = o.Spacing, width = o.Width;
        var tiles = new List<(MagickImage Image, int X, int Y, int W, int H)>();
        int height;
        switch (o.Layout)
        {
            case CollageLayout.Row:
            {
                double sumAspect = images.Sum(i => (double)i.Width / i.Height);
                int h = (int)((width - ((n + 1) * s)) / sumAspect);
                int x = s;
                foreach (var img in images)
                {
                    int w = (int)(h * (double)img.Width / img.Height);
                    tiles.Add((img, x, s, w, h));
                    x += w + s;
                }

                height = h + (2 * s);
                break;
            }

            case CollageLayout.Column:
            {
                int w = width - (2 * s);
                int y = s;
                foreach (var img in images)
                {
                    int h = (int)(w * (double)img.Height / img.Width);
                    tiles.Add((img, s, y, w, h));
                    y += h + s;
                }

                height = y;
                break;
            }

            case CollageLayout.Featured when n > 1:
            {
                int heroW = width - (2 * s);
                int heroH = (int)(heroW * 9.0 / 16);
                tiles.Add((images[0], s, s, heroW, heroH));
                int rest = n - 1;
                int cell = (width - ((rest + 1) * s)) / rest;
                for (int i = 0; i < rest; i++)
                {
                    tiles.Add((images[i + 1], s + (i * (cell + s)), heroH + (2 * s), cell, cell));
                }

                height = heroH + cell + (3 * s);
                break;
            }

            default:
            {
                int cols = (int)Math.Ceiling(Math.Sqrt(n));
                int rows = (int)Math.Ceiling(n / (double)cols);
                int cell = (width - ((cols + 1) * s)) / cols;
                for (int i = 0; i < n; i++)
                {
                    tiles.Add((images[i], s + ((i % cols) * (cell + s)), s + ((i / cols) * (cell + s)), cell, cell));
                }

                height = (rows * cell) + ((rows + 1) * s);
                break;
            }
        }

        var canvas = new MagickImage(Color(o.Background), (uint)width, (uint)Math.Max(1, height));
        foreach (var (img, x, y, w, h) in tiles)
        {
            using var tile = (MagickImage)img.Clone();
            tile.Resize(new MagickGeometry((uint)w, (uint)h) { FillArea = true });
            tile.Crop((uint)w, (uint)h, Gravity.Center);
            tile.ResetPage();
            if (o.CornerRadius > 0)
            {
                tile.Alpha(AlphaAction.Set);
                using var mask = new MagickImage(MagickColors.Transparent, (uint)w, (uint)h);
                new Drawables().FillColor(MagickColors.White).RoundRectangle(0, 0, w - 1, h - 1, o.CornerRadius, o.CornerRadius).Draw(mask);
                tile.Composite(mask, CompositeOperator.CopyAlpha);
            }

            canvas.Composite(tile, x, y, CompositeOperator.Over);
        }

        return canvas;
    }
}
