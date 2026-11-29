using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Output;
using Ciranda.Core.Tools;
using Ciranda.Engines.Conversion;
using Ciranda.Engines.Documents;
using Ciranda.Engines.Processes;
using ImageMagick;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace Ciranda.Engines.Tools;

/// <summary>PDF tools: Compress (image resampling + qpdf), Metadata, Organize, Merge.</summary>
public sealed class PdfToolRunner : IToolRunner
{
    private static readonly HashSet<string> Ids = [FormatCatalog.ToolIds.Compress, FormatCatalog.ToolIds.Metadata, FormatCatalog.ToolIds.Organize, FormatCatalog.ToolIds.MergePdfs];

    private readonly EngineLocator _locator;

    public PdfToolRunner(EngineLocator locator) => _locator = locator;

    public bool Supports(Category category, string toolId) => category == Category.Pdf && Ids.Contains(toolId);

    public async Task<JobResult> RunAsync(ToolRequest request, CancellationToken ct)
    {
        var op = request.Operation;
        if (op.ToolId == FormatCatalog.ToolIds.MergePdfs)
        {
            return new JobResult([Merge(request, ct)]);
        }

        var outputs = new List<string>();
        var notes = new List<string>();
        for (int i = 0; i < request.Inputs.Count; i++)
        {
            string input = request.Inputs[i];
            outputs.Add(op.ToolId switch
            {
                FormatCatalog.ToolIds.Compress => await CompressAsync(input, request, op.Options as CompressPdfOptions ?? new CompressPdfOptions(), notes, ct).ConfigureAwait(false),
                FormatCatalog.ToolIds.Metadata => Metadata(input, request, op.Options as MetadataOptions ?? MetadataOptions.Strip),
                FormatCatalog.ToolIds.Organize => Organize(input, request, op.Options as OrganizePdfOptions ?? throw new ArgumentException("Organize needs OrganizePdfOptions.")),
                _ => throw new NotSupportedException(op.ToolId),
            });
            request.Report((i + 1.0) / request.Inputs.Count, Path.GetFileName(input));
        }

        return new JobResult(outputs, notes.Count > 0 ? string.Join(Environment.NewLine, notes.Distinct()) : null);
    }

    private static string Suffixed(string input, string toolId) =>
        OutputNamer.WithSuffix(FileClassifier.BaseName(input), OutputNamer.ToolSuffix(toolId, Category.Pdf));

    // ------------------------------------------------------------ Compress
    private async Task<string> CompressAsync(string input, ToolRequest request, CompressPdfOptions o, List<string> notes, CancellationToken ct)
    {
        var (maxPixels, quality) = o.Preset switch
        {
            CompressPreset.High => (2400, 85u),
            CompressPreset.Balanced => (1600, 70u),
            _ => (1100, 55u),
        };
        using var work = new WorkDir();
        string resampled = work.File("resampled.pdf");
        using (var document = PdfOpen.ForModify(input))
        {
            var done = new HashSet<int>();
            foreach (var page in document.Pages)
            {
                ct.ThrowIfCancellationRequested();
                var xobjects = page.Elements.GetDictionary("/Resources")?.Elements.GetDictionary("/XObject");
                if (xobjects is null)
                {
                    continue;
                }

                foreach (var key in xobjects.Elements.Keys.ToList())
                {
                    if (xobjects.Elements[key] is PdfReference { Value: PdfDictionary image } reference && done.Add(reference.ObjectNumber)
                        && image.Elements.GetName("/Subtype") == "/Image")
                    {
                        Resample(image, maxPixels, quality);
                    }
                }
            }

            document.Options.CompressContentStreams = true;
            document.Options.NoCompression = false;
            using var stream = File.Create(resampled);
            document.Save(stream);
        }

        string optimized = work.File("optimized.pdf");
        string qpdf = _locator.QpdfPath ?? throw new CirandaException(L.Format("Error_EngineMissing", "qpdf"));
        var result = await ProcessRunner.RunAsync(qpdf,
            ["--object-streams=generate", "--compress-streams=y", "--recompress-flate", "--compression-level=9", "--decode-level=generalized", resampled, optimized],
            new ProcessRunOptions { EngineName = "qpdf", Timeout = TimeSpan.FromMinutes(5) }, ct).ConfigureAwait(false);
        // qpdf exits with 3 for warnings that still produce a valid file.
        if (result.ExitCode is not 0 and not 3 || !File.Exists(optimized))
        {
            throw new CirandaException(L.Format("Error_Engine", "qpdf", Path.GetFileName(input)), result.StderrTail, input);
        }

        string best = new FileInfo(optimized).Length < new FileInfo(resampled).Length ? optimized : resampled;
        if (new FileInfo(best).Length >= new FileInfo(input).Length)
        {
            notes.Add(L.Get("Note_AlreadyOptimized"));
        }

        using var output = request.PlanFor(input).NewFile(Suffixed(input, FormatCatalog.ToolIds.Compress), "pdf");
        File.Copy(best, output.TempPath, overwrite: true);
        return output.Commit();
    }

    /// <summary>Re-encodes one image XObject as JPEG when it is large and opaque (DCT or 8-bit Flate RGB/Gray).</summary>
    private static void Resample(PdfDictionary image, int maxPixels, uint quality)
    {
        var elements = image.Elements;
        if (elements.ContainsKey("/SMask") || elements.ContainsKey("/Mask") || elements.GetBoolean("/ImageMask") || image.Stream is null)
        {
            return;
        }

        int width = elements.GetInteger("/Width"), height = elements.GetInteger("/Height");
        string filter = elements["/Filter"] is PdfArray array ? (array.Elements.Count == 1 ? array.Elements.GetName(0) : "multi") : elements.GetName("/Filter");
        string colorSpace = elements.GetName("/ColorSpace");
        byte[] original = image.Stream.Value;
        MagickImage? decoded = null;
        try
        {
            if (filter == "/DCTDecode")
            {
                decoded = new MagickImage(original);
            }
            else if (filter == "/FlateDecode" && elements.GetInteger("/BitsPerComponent") == 8 && colorSpace is "/DeviceRGB" or "/DeviceGray" && !elements.ContainsKey("/DecodeParms"))
            {
                byte[] raw;
                using (var zlib = new System.IO.Compression.ZLibStream(new MemoryStream(original), System.IO.Compression.CompressionMode.Decompress))
                using (var buffer = new MemoryStream())
                {
                    zlib.CopyTo(buffer);
                    raw = buffer.ToArray();
                }

                int channels = colorSpace == "/DeviceRGB" ? 3 : 1;
                if (raw.Length < width * height * channels)
                {
                    return;
                }

                var settings = new MagickReadSettings
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    Format = colorSpace == "/DeviceRGB" ? MagickFormat.Rgb : MagickFormat.Gray,
                    Depth = 8,
                };
                decoded = new MagickImage(raw, settings);
            }
            else
            {
                return;
            }

            bool gray = colorSpace == "/DeviceGray" || decoded.ColorSpace == ColorSpace.Gray;
            if (Math.Max(decoded.Width, decoded.Height) > maxPixels)
            {
                decoded.Resize(new MagickGeometry((uint)maxPixels, (uint)maxPixels));
            }

            decoded.Strip();
            decoded.Quality = quality;
            if (gray)
            {
                decoded.ColorType = ColorType.Grayscale;
            }

            using var ms = new MemoryStream();
            decoded.Write(ms, MagickFormat.Jpeg);
            if (ms.Length >= original.Length)
            {
                return; // never make an image bigger
            }

            image.Stream.Value = ms.ToArray();
            elements.SetName("/Filter", "/DCTDecode");
            elements.SetInteger("/Width", (int)decoded.Width);
            elements.SetInteger("/Height", (int)decoded.Height);
            elements.SetInteger("/BitsPerComponent", 8);
            elements.SetName("/ColorSpace", gray ? "/DeviceGray" : "/DeviceRGB");
            elements.Remove("/DecodeParms");
            elements.Remove("/Decode");
            elements.SetInteger("/Length", (int)ms.Length);
        }
        catch (MagickException)
        {
            // Unusual image encodings (CMYK JPEG with Adobe transforms, ICC-based…) are left untouched.
        }
        finally
        {
            decoded?.Dispose();
        }
    }

    // ------------------------------------------------------------ Metadata
    private static string Metadata(string input, ToolRequest request, MetadataOptions o)
    {
        using var document = PdfOpen.ForModify(input);
        var info = document.Info;
        if (o.StripAll)
        {
            info.Elements.Clear();
            document.Internals.Catalog.Elements.Remove("/Metadata"); // XMP packet
        }
        else
        {
            foreach (var (key, value) in o.Fields)
            {
                if (value is null)
                {
                    continue;
                }

                switch (key)
                {
                    case MetadataKeys.Title:
                        info.Title = value;
                        break;
                    case MetadataKeys.Author:
                        info.Author = value;
                        break;
                    case MetadataKeys.Subject:
                        info.Subject = value;
                        break;
                    case MetadataKeys.Keywords:
                        info.Keywords = value;
                        break;
                    case MetadataKeys.Creator:
                        info.Creator = value;
                        break;
                }
            }

            // Keep the XMP packet consistent with the Info dictionary by dropping the stale one.
            document.Internals.Catalog.Elements.Remove("/Metadata");
        }

        string suffix = L.Get(o.StripAll ? "Suffix_metadata_strip" : "Suffix_metadata");
        using var output = request.PlanFor(input).NewFile(OutputNamer.WithSuffix(FileClassifier.BaseName(input), suffix), "pdf");
        using (var stream = File.Create(output.TempPath))
        {
            document.Save(stream);
        }

        return output.Commit();
    }

    // ------------------------------------------------------------ Organize / Merge
    private static string Organize(string input, ToolRequest request, OrganizePdfOptions o)
    {
        if (o.Pages.Count == 0)
        {
            throw new CirandaException(L.Get("Error_EmptyRange"), filePath: input);
        }

        using var source = PdfOpen.ForImport(input);
        using var result = new PdfDocument();
        result.Info.Title = source.Info.Title;
        foreach (var item in o.Pages)
        {
            if (item.SourceIndex < 0 || item.SourceIndex >= source.PageCount)
            {
                continue;
            }

            var page = result.AddPage(source.Pages[item.SourceIndex]);
            page.Rotate = (((source.Pages[item.SourceIndex].Rotate + item.Rotation) % 360) + 360) % 360;
        }

        using var output = request.PlanFor(input).NewFile(Suffixed(input, FormatCatalog.ToolIds.Organize), "pdf");
        using (var stream = File.Create(output.TempPath))
        {
            result.Save(stream);
        }

        return output.Commit();
    }

    private static string Merge(ToolRequest request, CancellationToken ct)
    {
        var order = request.Operation.Options is OrderOptions { Order.Count: > 0 } o ? o.Order : request.Inputs;
        using var result = new PdfDocument();
        result.Info.Creator = "Ciranda";
        for (int i = 0; i < order.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var source = PdfOpen.ForImport(order[i]);
            foreach (var page in source.Pages)
            {
                result.AddPage(page);
            }

            request.Report((i + 1.0) / order.Count, Path.GetFileName(order[i]));
        }

        using var output = request.PlanFor(order[0]).NewFile(OutputNamer.WithSuffix(OutputNamer.MultiBaseName(order), L.Get("Suffix_merge")), "pdf");
        using (var stream = File.Create(output.TempPath))
        {
            result.Save(stream);
        }

        return output.Commit();
    }
}
