using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Settings;
using Ciranda.Engines.Conversion;
using ImageMagick;

namespace Ciranda.Engines.Images;

/// <summary>Image ↔ image conversions with Magick.NET; HEIC is written through the Windows HEIF codec when Magick cannot.</summary>
public sealed class ImageConverter : IConverter
{
    public bool Supports(Category category, string routeName) =>
        category == Category.Image && routeName is "magick" or "heif-encoder" or "avif-encoder" or "magick+pdfsharp";

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionContext context, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            context.Report(0.05, null);
            if (context.ToFormat == "pdf")
            {
                using var pdf = context.Output.NewFile(context.BaseName, "pdf");
                ImagePdf.Write([context.InputPath], pdf.TempPath, context.Quality, p => context.Report(p, null), cancellationToken);
                return [pdf.Commit()];
            }

            using var image = ImageIO.Load(context.InputPath, context.FromFormat);
            cancellationToken.ThrowIfCancellationRequested();
            context.Report(0.4, null);
            using var output = context.Output.NewFile(context.BaseName, context.TargetExtension);
            ImageIO.Save(image, output.TempPath, context.ToFormat, context.Quality);
            cancellationToken.ThrowIfCancellationRequested();
            context.Report(0.95, null);
            return [output.Commit()];
        }, cancellationToken);
}

/// <summary>Shared image loading/saving used by the converter and the image tools.</summary>
public static class ImageIO
{
    /// <summary>Magick format used to decode a catalog image format from a stream.</summary>
    public static MagickFormat MagickFormatOf(string formatId) => formatId switch
    {
        "jpg" => MagickFormat.Jpeg,
        "png" => MagickFormat.Png,
        "webp" => MagickFormat.WebP,
        "heic" => MagickFormat.Heic,
        "tiff" => MagickFormat.Tiff,
        "avif" => MagickFormat.Avif,
        "bmp" => MagickFormat.Bmp,
        "svg" => MagickFormat.Svg,
        _ => MagickFormat.Unknown,
    };

    /// <summary>
    /// Loads the first frame and applies EXIF orientation. Reads through a .NET stream because the native
    /// ImageMagick file API cannot open paths longer than 260 characters.
    /// </summary>
    public static MagickImage Load(string path, string formatId)
    {
        try
        {
            var settings = new MagickReadSettings { FrameIndex = 0, FrameCount = 1, Format = MagickFormatOf(formatId) };
            if (formatId == "svg")
            {
                settings.BackgroundColor = MagickColors.Transparent;
                settings.Density = new Density(96);
            }

            using var stream = File.OpenRead(path);
            var image = new MagickImage(stream, settings);
            image.AutoOrient();
            return image;
        }
        catch (MagickException ex)
        {
            throw Corrupt(path, formatId, ex);
        }
    }

    /// <summary>Writes through a .NET stream (long-path safe).</summary>
    public static void Write(MagickImage image, string path, MagickFormat format)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        image.Write(stream, format);
    }

    public static void Save(MagickImage image, string path, string targetFormatId, QualitySettings quality)
    {
        switch (targetFormatId)
        {
            case "jpg":
                Flatten(image);
                image.Quality = (uint)Math.Clamp(quality.JpegQuality, 1, 100);
                Write(image, path, MagickFormat.Jpeg);
                break;
            case "png":
                Write(image, path, MagickFormat.Png);
                break;
            case "webp":
                image.Quality = (uint)Math.Clamp(quality.WebpQuality, 1, 100);
                Write(image, path, MagickFormat.WebP);
                break;
            case "tiff":
                image.Settings.Compression = CompressionMethod.Zip;
                Write(image, path, MagickFormat.Tiff);
                break;
            case "bmp":
                Flatten(image);
                Write(image, path, MagickFormat.Bmp3);
                break;
            case "avif":
                image.Quality = (uint)Math.Clamp(quality.AvifQuality, 1, 100);
                Write(image, path, MagickFormat.Avif);
                break;
            case "heic":
                SaveHeic(image, path, quality);
                break;
            default:
                throw new NotSupportedException($"Image target '{targetFormatId}' is not handled by ImageIO.");
        }
    }

    /// <summary>Magick.NET ships without an HEVC encoder, so HEIC goes through the Windows HEIF WIC codec.</summary>
    public static void SaveHeic(MagickImage image, string path, QualitySettings quality)
    {
        if (ImageCapabilities.MagickCanWriteHeic)
        {
            image.Quality = (uint)Math.Clamp(quality.HeicQuality, 1, 100);
            Write(image, path, MagickFormat.Heic);
            return;
        }

        if (!ImageCapabilities.WicCanWriteHeic)
        {
            throw new CirandaException(L.Get("Disabled_HeicEncoderHint"));
        }

        var source = ToBitmapSource(image);
        var encoder = BitmapEncoder.Create(ImageCapabilities.WicHeifContainer);
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>8-bit BGRA copy of the image as a frozen WPF bitmap (for WIC encoders and previews).</summary>
    public static BitmapSource ToBitmapSource(MagickImage image)
    {
        using var copy = (MagickImage)image.Clone();
        copy.Depth = 8;
        int width = (int)copy.Width;
        int height = (int)copy.Height;
        using var pixels = copy.GetPixelsUnsafe();
        byte[] bgra = pixels.ToByteArray(PixelMapping.BGRA)
            ?? throw new InvalidOperationException("Could not read pixels.");
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        source.Freeze();
        return source;
    }

    private static void Flatten(MagickImage image)
    {
        if (image.HasAlpha)
        {
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
        }
    }

    public static CirandaException Corrupt(string path, string formatId, Exception ex)
    {
        string label = FormatCatalog.TryGetFormat(formatId, out var f) ? f.Label : formatId.ToUpperInvariant();
        return new CirandaException(L.Format("Error_Corrupt", Path.GetFileName(path), label), ex.Message, path, ex);
    }
}
