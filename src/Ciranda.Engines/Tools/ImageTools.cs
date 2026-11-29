using System.Globalization;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Output;
using Ciranda.Core.Settings;
using Ciranda.Core.Tools;
using Ciranda.Engines.Conversion;
using Ciranda.Engines.Images;
using Ciranda.Engines.Media;
using ImageMagick;

namespace Ciranda.Engines.Tools;

/// <summary>Image tools: Compress, Metadata, Edit, Annotate, Background, Crop, Redact, Collage.</summary>
public sealed class ImageToolRunner : IToolRunner
{
    private static readonly HashSet<string> Ids =
    [
        FormatCatalog.ToolIds.Compress, FormatCatalog.ToolIds.Metadata, FormatCatalog.ToolIds.Edit, FormatCatalog.ToolIds.Annotate,
        FormatCatalog.ToolIds.Background, FormatCatalog.ToolIds.Crop, FormatCatalog.ToolIds.Redact, FormatCatalog.ToolIds.Collage,
    ];

    public bool Supports(Category category, string toolId) => category == Category.Image && Ids.Contains(toolId);

    public Task<JobResult> RunAsync(ToolRequest request, CancellationToken ct) => Task.Run(() =>
    {
        var op = request.Operation;
        if (op.ToolId == FormatCatalog.ToolIds.Collage)
        {
            return Collage(request, ct);
        }

        var outputs = new List<string>();
        for (int i = 0; i < request.Inputs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string input = request.Inputs[i];
            outputs.Add(op.ToolId switch
            {
                FormatCatalog.ToolIds.Compress => Compress(input, request, Options<CompressImageOptions>(op) ?? new CompressImageOptions()),
                FormatCatalog.ToolIds.Metadata => Metadata(input, request, Options<MetadataOptions>(op) ?? MetadataOptions.Strip),
                _ => Transform(input, request),
            });
            request.Report((i + 1.0) / request.Inputs.Count, Path.GetFileName(input));
        }

        return new JobResult(outputs);
    }, ct);

    private static T? Options<T>(ToolOperation op)
        where T : class => op.Options as T;

    // ------------------------------------------------------------ edit-like tools (same format out)
    private static string Transform(string input, ToolRequest request)
    {
        var op = request.Operation;
        var format = FileClassifier.FormatOf(input)!;
        using var image = ImageIO.Load(input, format.Id);
        MagickImage result = image;
        MagickImage? replaced = null;
        switch (op.ToolId)
        {
            case FormatCatalog.ToolIds.Edit:
                ImageEffects.Edit(image, Options<EditImageOptions>(op) ?? new EditImageOptions());
                break;
            case FormatCatalog.ToolIds.Annotate:
                ImageEffects.Annotate(image, (Options<AnnotateOptions>(op) ?? new AnnotateOptions([])).Items);
                break;
            case FormatCatalog.ToolIds.Crop:
                ImageEffects.Crop(image, Options<CropOptions>(op) ?? new CropOptions(CropMode.Aspect));
                break;
            case FormatCatalog.ToolIds.Redact:
                var redact = Options<RedactOptions>(op) ?? new RedactOptions([]);
                ImageEffects.Redact(image, redact.Regions.Select(r => r.Box), redact.Style, redact.Color);
                break;
            case FormatCatalog.ToolIds.Background:
                replaced = ImageEffects.Background(image, Options<BackgroundOptions>(op) ?? new BackgroundOptions());
                result = replaced;
                break;
            default:
                throw new NotSupportedException(op.ToolId);
        }

        using (replaced)
        {
            // Background adds transparency-free canvas; SVG sources are saved as PNG.
            string target = format.Id == "svg" ? "png" : format.Id;
            var plan = request.PlanFor(input);
            using var output = plan.NewFile(OutputNamer.WithSuffix(FileClassifier.BaseName(input), OutputNamer.ToolSuffix(op.ToolId, Category.Image)), FormatCatalog.GetFormat(target).PrimaryExtension);
            ImageIO.Save(result, output.TempPath, target, request.Settings.Quality);
            return output.Commit();
        }
    }

    // ------------------------------------------------------------ Compress
    private static string Compress(string input, ToolRequest request, CompressImageOptions o)
    {
        var (encoded, target) = CompressBytes(input, o);
        var plan = request.PlanFor(input);
        using var output = plan.NewFile(OutputNamer.WithSuffix(FileClassifier.BaseName(input), OutputNamer.ToolSuffix(FormatCatalog.ToolIds.Compress, Category.Image)),
            FormatCatalog.GetFormat(target).PrimaryExtension);
        File.WriteAllBytes(output.TempPath, encoded);
        return output.Commit();
    }

    /// <summary>The compressed bytes and the format chosen (also used by the window to estimate the result).</summary>
    public static (byte[] Data, string Format) CompressBytes(string input, CompressImageOptions o)
    {
        var format = FileClassifier.FormatOf(input)!;
        long original = new FileInfo(input).Length;
        using var image = ImageIO.Load(input, format.Id);
        int? maxDimension = o.MaxDimension ?? (o.Mode == CompressMode.Preset ? o.Preset switch
        {
            CompressPreset.High => null,
            CompressPreset.Balanced => 3000,
            _ => 1920,
        } : null);
        if (maxDimension is { } max && Math.Max(image.Width, image.Height) > max)
        {
            image.Resize(new MagickGeometry((uint)max, (uint)max));
        }

        // Lossless or uncompressible sources become JPEG (opaque) or 8-bit PNG (with transparency).
        string target = format.Id switch
        {
            "jpg" or "webp" or "avif" => format.Id,
            "png" => "png",
            _ => image.HasAlpha ? "png" : "jpg",
        };
        if (format.Id == "png" && !image.HasAlpha && o.Mode != CompressMode.Preset)
        {
            target = "png"; // keep the user's format; palette reduction handles the size goal
        }

        long? goal = o.Mode switch
        {
            CompressMode.TargetSize => o.TargetBytes,
            CompressMode.Percent => (long)(original * Math.Clamp(100 - o.ReducePercent, 1, 99) / 100.0),
            _ => null,
        };
        byte[] encoded = target == "png" ? EncodePng(image, goal, o.Preset) : EncodeLossy(image, target, goal, o.Preset);
        return (encoded, target);
    }

    private static MagickFormat Magick(string target) => target switch
    {
        "webp" => MagickFormat.WebP,
        "avif" => MagickFormat.Avif,
        _ => MagickFormat.Jpeg,
    };

    private static byte[] Encode(MagickImage image, string target, uint quality)
    {
        using var copy = (MagickImage)image.Clone();
        if (target == "jpg" && copy.HasAlpha)
        {
            copy.BackgroundColor = MagickColors.White;
            copy.Alpha(AlphaAction.Remove);
        }

        copy.Quality = quality;
        copy.Strip();
        using var ms = new MemoryStream();
        copy.Write(ms, Magick(target));
        return ms.ToArray();
    }

    /// <summary>Highest quality whose size fits the goal (binary search over 10…95).</summary>
    private static byte[] EncodeLossy(MagickImage image, string target, long? goal, CompressPreset preset)
    {
        if (goal is null)
        {
            uint q = preset switch { CompressPreset.High => 85u, CompressPreset.Balanced => 72u, _ => 55u };
            return Encode(image, target, q);
        }

        byte[] smallest = Encode(image, target, 10);
        if (smallest.LongLength > goal)
        {
            throw new CirandaException(L.Format("Error_Impossible", MediaArgs.FormatSize(smallest.LongLength)));
        }

        byte[] best = smallest;
        uint lo = 11, hi = 95;
        while (lo <= hi)
        {
            uint mid = (lo + hi) / 2;
            byte[] candidate = Encode(image, target, mid);
            if (candidate.LongLength <= goal)
            {
                best = candidate;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return best;
    }

    /// <summary>PNG: palette quantisation (256 → 2 colours) until the goal fits.</summary>
    private static byte[] EncodePng(MagickImage image, long? goal, CompressPreset preset)
    {
        byte[] Quantized(uint colors)
        {
            using var copy = (MagickImage)image.Clone();
            copy.Strip();
            copy.Quantize(new QuantizeSettings { Colors = colors, DitherMethod = DitherMethod.FloydSteinberg });
            copy.Settings.SetDefine(MagickFormat.Png, "compression-level", "9");
            using var ms = new MemoryStream();
            copy.Write(ms, MagickFormat.Png8);
            return ms.ToArray();
        }

        if (goal is null)
        {
            return Quantized(preset switch { CompressPreset.High => 256u, CompressPreset.Balanced => 192u, _ => 96u });
        }

        foreach (uint colors in new uint[] { 256, 192, 128, 96, 64, 48, 32, 16, 8, 4, 2 })
        {
            byte[] candidate = Quantized(colors);
            if (candidate.LongLength <= goal)
            {
                return candidate;
            }

            if (colors == 2)
            {
                throw new CirandaException(L.Format("Error_Impossible", MediaArgs.FormatSize(candidate.LongLength)));
            }
        }

        throw new InvalidOperationException("unreachable");
    }

    // ------------------------------------------------------------ Metadata
    private static string Metadata(string input, ToolRequest request, MetadataOptions o)
    {
        var format = FileClassifier.FormatOf(input)!;
        using var image = ImageIO.Load(input, format.Id);
        string suffixKey = o.StripAll ? "Suffix_metadata_strip" : "Suffix_metadata";
        if (o.StripAll)
        {
            image.Strip();
        }
        else
        {
            var exif = image.GetExifProfile() ?? new ExifProfile();
            Set(exif, ExifTag.Make, o.Fields, MetadataKeys.CameraMake);
            Set(exif, ExifTag.Model, o.Fields, MetadataKeys.CameraModel);
            Set(exif, ExifTag.Artist, o.Fields, MetadataKeys.Author);
            Set(exif, ExifTag.ImageDescription, o.Fields, MetadataKeys.Title);
            if (o.Fields.TryGetValue(MetadataKeys.DateTaken, out var date))
            {
                if (string.IsNullOrEmpty(date))
                {
                    exif.RemoveValue(ExifTag.DateTimeOriginal);
                }
                else if (DateTime.TryParse(date, CultureInfo.CurrentCulture, DateTimeStyles.None, out var parsed) || DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                {
                    exif.SetValue(ExifTag.DateTimeOriginal, parsed.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture));
                }
            }

            SetGps(exif, o.Fields);
            image.SetProfile(exif);
        }

        string target = format.Id == "svg" ? "png" : format.Id;
        var quality = request.Settings.Quality;
        if (target == "jpg" && image.Quality > 0)
        {
            // Keep the source's JPEG quality so editing tags does not visibly recompress the photo.
            quality = new QualitySettings { JpegQuality = (int)Math.Max(image.Quality, 85u) };
        }

        var plan = request.PlanFor(input);
        using var output = plan.NewFile(OutputNamer.WithSuffix(FileClassifier.BaseName(input), L.Get(suffixKey)), FormatCatalog.GetFormat(target).PrimaryExtension);
        ImageIO.Save(image, output.TempPath, target, quality);
        return output.Commit();
    }

    private static void Set(IExifProfile exif, ExifTag<string> tag, IReadOnlyDictionary<string, string?> fields, string key)
    {
        if (!fields.TryGetValue(key, out var value))
        {
            return;
        }

        if (string.IsNullOrEmpty(value))
        {
            exif.RemoveValue(tag);
        }
        else
        {
            exif.SetValue(tag, value);
        }
    }

    private static void SetGps(IExifProfile exif, IReadOnlyDictionary<string, string?> fields)
    {
        if (!fields.TryGetValue(MetadataKeys.Latitude, out var lat) || !fields.TryGetValue(MetadataKeys.Longitude, out var lon))
        {
            return;
        }

        if (string.IsNullOrEmpty(lat) || string.IsNullOrEmpty(lon))
        {
            foreach (var tag in new ExifTag[] { ExifTag.GPSLatitude, ExifTag.GPSLatitudeRef, ExifTag.GPSLongitude, ExifTag.GPSLongitudeRef, ExifTag.GPSAltitude, ExifTag.GPSAltitudeRef })
            {
                exif.RemoveValue(tag);
            }

            return;
        }

        double la = double.Parse(lat.Replace(',', '.'), CultureInfo.InvariantCulture);
        double lo = double.Parse(lon.Replace(',', '.'), CultureInfo.InvariantCulture);
        exif.SetValue(ExifTag.GPSLatitudeRef, la < 0 ? "S" : "N");
        exif.SetValue(ExifTag.GPSLatitude, Dms(Math.Abs(la)));
        exif.SetValue(ExifTag.GPSLongitudeRef, lo < 0 ? "W" : "E");
        exif.SetValue(ExifTag.GPSLongitude, Dms(Math.Abs(lo)));
    }

    private static Rational[] Dms(double value)
    {
        int degrees = (int)value;
        double minutesFull = (value - degrees) * 60;
        int minutes = (int)minutesFull;
        double seconds = (minutesFull - minutes) * 60;
        return [new Rational((uint)degrees, 1), new Rational((uint)minutes, 1), new Rational((uint)Math.Round(seconds * 1000), 1000)];
    }

    // ------------------------------------------------------------ Collage
    private static JobResult Collage(ToolRequest request, CancellationToken ct)
    {
        var o = Options<CollageOptions>(request.Operation) ?? new CollageOptions(request.Inputs);
        var order = o.Order.Count == request.Inputs.Count ? o.Order : request.Inputs;
        var images = new List<MagickImage>();
        try
        {
            foreach (var path in order)
            {
                ct.ThrowIfCancellationRequested();
                images.Add(ImageIO.Load(path, FileClassifier.FormatOf(path)?.Id ?? "jpg"));
            }

            using var collage = ImageEffects.Collage(images, o);
            var plan = request.PlanFor(order[0]);
            using var output = plan.NewFile(OutputNamer.WithSuffix(OutputNamer.MultiBaseName(order), L.Get("Suffix_collage")), "png");
            ImageIO.Save(collage, output.TempPath, "png", request.Settings.Quality);
            return new JobResult([output.Commit()]);
        }
        finally
        {
            foreach (var image in images)
            {
                image.Dispose();
            }
        }
    }
}
