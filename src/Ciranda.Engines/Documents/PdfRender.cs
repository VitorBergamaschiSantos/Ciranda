using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using ImageMagick;
using PDFtoImage;

namespace Ciranda.Engines.Documents;

/// <summary>Renders PDF pages to images with PDFium (via PDFtoImage).</summary>
public static class PdfRender
{
    public static int PageCount(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return PDFtoImage.Conversion.GetPageCount(stream);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not CirandaException)
        {
            throw new CirandaException(L.Format("Error_Corrupt", Path.GetFileName(path), "PDF"), ex.Message, path, ex);
        }
    }

    /// <summary>Renders one page (0-based) to PNG bytes at <paramref name="dpi"/> on a white background.</summary>
    public static byte[] RenderPng(string path, int pageIndex, int dpi)
    {
        using var pdf = File.OpenRead(path);
        using var png = new MemoryStream();
        PDFtoImage.Conversion.SavePng(png, pdf, pageIndex, leaveOpen: false, password: null,
            options: new RenderOptions { Dpi = dpi, WithAnnotations = true, WithFormFill = true, BackgroundColor = SkiaSharp.SKColors.White });
        return png.ToArray();
    }

    /// <summary>Writes one page as PNG or JPEG (quality from settings) to <paramref name="outputPath"/>.</summary>
    public static void SavePage(string pdfPath, int pageIndex, string outputPath, string format, int dpi, int jpegQuality)
    {
        byte[] png = RenderPng(pdfPath, pageIndex, dpi);
        if (format == "png")
        {
            File.WriteAllBytes(outputPath, png);
            return;
        }

        using var image = new MagickImage(png);
        image.Quality = (uint)Math.Clamp(jpegQuality, 1, 100);
        image.Density = new Density(dpi);
        using var stream = File.Create(outputPath);
        image.Write(stream, MagickFormat.Jpeg);
    }
}
