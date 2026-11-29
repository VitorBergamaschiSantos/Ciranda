using System.Runtime.InteropServices.WindowsRuntime;
using Ciranda.Core.Tools;
using Ciranda.Engines.Documents;
using ImageMagick;
using Windows.Graphics.Imaging;
using Windows.Media.FaceAnalysis;
using Windows.Storage.Streams;

namespace Ciranda.Engines.Images;

/// <summary>On-device detection for the Redact tool: faces (Windows FaceDetector) and text lines (Windows OCR).</summary>
public static class Detection
{
    private const int MaxSide = 2000;

    public static async Task<IReadOnlyList<PixelBox>> FacesAsync(MagickImage image, CancellationToken ct)
    {
        if (!FaceDetector.IsSupported)
        {
            return [];
        }

        var (bitmap, scale) = await ToSoftwareBitmapAsync(image, ct).ConfigureAwait(false);
        using (bitmap)
        {
            var detector = await FaceDetector.CreateAsync().AsTask(ct).ConfigureAwait(false);
            var format = FaceDetector.GetSupportedBitmapPixelFormats().Contains(BitmapPixelFormat.Gray8) ? BitmapPixelFormat.Gray8 : FaceDetector.GetSupportedBitmapPixelFormats()[0];
            using var converted = SoftwareBitmap.Convert(bitmap, format);
            var faces = await detector.DetectFacesAsync(converted).AsTask(ct).ConfigureAwait(false);
            return faces.Select(f =>
            {
                // Grow the box a little: FaceDetector boxes are tight around eyes and mouth.
                double pad = f.FaceBox.Width * 0.15;
                return new PixelBox(
                    (int)((f.FaceBox.X - pad) / scale),
                    (int)((f.FaceBox.Y - (pad * 1.4)) / scale),
                    (int)((f.FaceBox.Width + (2 * pad)) / scale),
                    (int)((f.FaceBox.Height + (2.4 * pad)) / scale));
            }).Select(b => ImageEffects.Clamp(b, (int)image.Width, (int)image.Height)).ToList();
        }
    }

    public static async Task<IReadOnlyList<PixelBox>> TextAsync(MagickImage image, CancellationToken ct)
    {
        if (!WindowsOcr.IsAvailable)
        {
            return [];
        }

        using var copy = (MagickImage)image.Clone();
        double scale = Math.Min(1.0, (double)MaxSide * 2 / Math.Max(copy.Width, copy.Height));
        if (scale < 1)
        {
            copy.Resize((uint)(copy.Width * scale), (uint)(copy.Height * scale));
        }

        using var ms = new MemoryStream();
        copy.Write(ms, MagickFormat.Png);
        var lines = await WindowsOcr.RecognizeAsync(ms.ToArray(), ct).ConfigureAwait(false);
        return lines.Select(l => new PixelBox((int)(l.Left / scale) - 2, (int)(l.Top / scale) - 2, (int)(l.Width / scale) + 4, (int)(l.Height / scale) + 4))
            .Select(b => ImageEffects.Clamp(b, (int)image.Width, (int)image.Height)).ToList();
    }

    private static async Task<(SoftwareBitmap Bitmap, double Scale)> ToSoftwareBitmapAsync(MagickImage image, CancellationToken ct)
    {
        using var copy = (MagickImage)image.Clone();
        double scale = Math.Min(1.0, (double)MaxSide / Math.Max(copy.Width, copy.Height));
        if (scale < 1)
        {
            copy.Resize((uint)(copy.Width * scale), (uint)(copy.Height * scale));
        }

        using var ms = new MemoryStream();
        copy.Write(ms, MagickFormat.Png);
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(ms.ToArray().AsBuffer()).AsTask(ct).ConfigureAwait(false);
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
        var bitmap = await decoder.GetSoftwareBitmapAsync().AsTask(ct).ConfigureAwait(false);
        return (bitmap, scale);
    }
}
