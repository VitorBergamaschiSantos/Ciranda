using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Ciranda.Engines.Documents;

/// <summary>Offline OCR with Windows.Media.Ocr (languages installed in Windows; pt-BR or the profile language first).</summary>
public static class WindowsOcr
{
    public static bool IsAvailable => OcrEngine.AvailableRecognizerLanguages.Count > 0;

    private static OcrEngine? CreateEngine()
    {
        foreach (var tag in new[] { "pt-BR", "pt-PT", "en-US" })
        {
            var language = new Language(tag);
            if (OcrEngine.IsLanguageSupported(language))
            {
                return OcrEngine.TryCreateFromLanguage(language);
            }
        }

        return OcrEngine.TryCreateFromUserProfileLanguages()
            ?? (OcrEngine.AvailableRecognizerLanguages.Count > 0 ? OcrEngine.TryCreateFromLanguage(OcrEngine.AvailableRecognizerLanguages[0]) : null);
    }

    /// <summary>Recognises a PNG image; returns lines with boxes in the image's pixel space.</summary>
    public static async Task<IReadOnlyList<(string Text, double Left, double Top, double Width, double Height)>> RecognizeAsync(byte[] png, CancellationToken ct)
    {
        var engine = CreateEngine() ?? throw new InvalidOperationException("No Windows OCR language is installed.");
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(png.AsBuffer()).AsTask(ct).ConfigureAwait(false);
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
        // Windows OCR accepts images up to OcrEngine.MaxImageDimension (10 000 px) per side.
        uint max = OcrEngine.MaxImageDimension;
        var transform = new BitmapTransform();
        double scale = Math.Min(1.0, (double)max / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        if (scale < 1)
        {
            transform.ScaledWidth = (uint)(decoder.PixelWidth * scale);
            transform.ScaledHeight = (uint)(decoder.PixelHeight * scale);
        }

        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(ct).ConfigureAwait(false);
        var result = await engine.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
        var lines = new List<(string, double, double, double, double)>();
        foreach (var line in result.Lines)
        {
            if (line.Words.Count == 0)
            {
                continue;
            }

            double left = line.Words.Min(w => w.BoundingRect.X) / scale;
            double top = line.Words.Min(w => w.BoundingRect.Y) / scale;
            double right = line.Words.Max(w => w.BoundingRect.X + w.BoundingRect.Width) / scale;
            double bottom = line.Words.Max(w => w.BoundingRect.Y + w.BoundingRect.Height) / scale;
            lines.Add((line.Text, left, top, right - left, bottom - top));
        }

        return lines;
    }

    /// <summary>OCR delegate for <see cref="PdfStructure"/>: renders the page at 300 DPI and maps the boxes back to points.</summary>
    public static PdfStructure.OcrPage ForPdf(string pdfPath) => async (pageNumber, width, height, ct) =>
    {
        const int dpi = 300;
        byte[] png = await Task.Run(() => PdfRender.RenderPng(pdfPath, pageNumber - 1, dpi), ct).ConfigureAwait(false);
        var lines = await RecognizeAsync(png, ct).ConfigureAwait(false);
        double toPoints = 72.0 / dpi;
        var result = new List<PageLine>();
        double? previousBottom = null;
        foreach (var (text, left, top, w, h) in lines.OrderBy(l => l.Top))
        {
            // A vertical gap larger than one line starts a new paragraph.
            if (previousBottom is { } pb && top - pb > h * 0.9)
            {
                result.Add(new PageLine(string.Empty, 0, 0, 0, 0, 0, false));
            }

            result.Add(new PageLine(text, left * toPoints, top * toPoints, w * toPoints, h * toPoints, h * toPoints * 0.8, false));
            previousBottom = top + h;
        }

        return result;
    };
}
