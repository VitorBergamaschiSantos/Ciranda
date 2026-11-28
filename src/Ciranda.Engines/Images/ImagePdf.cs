using Ciranda.Core.Catalog;
using Ciranda.Core.Settings;
using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Ciranda.Engines.Images;

/// <summary>
/// Builds a PDF with one page per image, in order. Each page has the image's aspect ratio with the long side
/// of an A4 sheet (842 pt), and the image is embedded at full resolution (JPEG for opaque images, PNG when
/// there is transparency).
/// </summary>
public static class ImagePdf
{
    private const double LongSide = 842; // A4 long side in points

    public static void Write(IReadOnlyList<string> images, string outputPath, QualitySettings quality, Action<double> progress, CancellationToken ct)
    {
        using var document = new PdfDocument();
        document.Info.Creator = "Ciranda";
        for (int i = 0; i < images.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string path = images[i];
            string formatId = FileClassifier.FormatOf(path)?.Id ?? "png";
            using var image = ImageIO.Load(path, formatId);
            using var encoded = new MemoryStream();
            if (image.HasAlpha)
            {
                image.Write(encoded, MagickFormat.Png);
            }
            else
            {
                image.Quality = (uint)Math.Clamp(quality.JpegQuality, 60, 100);
                image.Write(encoded, MagickFormat.Jpeg);
            }

            encoded.Position = 0;
            double aspect = (double)image.Width / image.Height;
            double width = aspect >= 1 ? LongSide : LongSide * aspect;
            double height = aspect >= 1 ? LongSide / aspect : LongSide;
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(width);
            page.Height = XUnit.FromPoint(height);
            using (var gfx = XGraphics.FromPdfPage(page))
            using (var ximage = XImage.FromStream(encoded))
            {
                gfx.DrawImage(ximage, 0, 0, width, height);
            }

            progress((i + 1.0) / images.Count);
        }

        using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        document.Save(stream);
    }
}
