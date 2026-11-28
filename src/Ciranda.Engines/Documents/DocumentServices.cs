using System.IO.Compression;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Output;
using Ciranda.Engines.Conversion;
using Ciranda.Engines.Images;
using Markdig;

namespace Ciranda.Engines.Documents;

/// <summary>Shared building blocks for the document converters.</summary>
public sealed class DocumentServices
{
    public const int ImageDpi = 300;

    private static readonly MarkdownPipeline MarkdownPipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    public DocumentServices(EngineLocator locator)
    {
        Locator = locator;
        Pandoc = new Pandoc(locator);
        LibreOffice = new LibreOffice(locator);
        Office = new Office();
        WebView = new WebViewPdf();
    }

    public EngineLocator Locator { get; }

    public Pandoc Pandoc { get; }

    public LibreOffice LibreOffice { get; }

    public Office Office { get; }

    public WebViewPdf WebView { get; }

    // ------------------------------------------------------------ HTML / Markdown
    public const string Css = """
        :root { color-scheme: light; }
        body { font-family: "Segoe UI", system-ui, sans-serif; font-size: 11pt; line-height: 1.55; color: #1b1b1f; max-width: 46em; margin: 0 auto; }
        h1, h2, h3, h4 { line-height: 1.25; color: #10243e; }
        h1 { font-size: 1.9em; } h2 { font-size: 1.45em; } h3 { font-size: 1.2em; }
        table { border-collapse: collapse; margin: 1em 0; }
        th, td { border: 1px solid #b9bec7; padding: 0.3em 0.6em; vertical-align: top; }
        th { background: #eef1f5; }
        code, pre { font-family: "Cascadia Mono", Consolas, monospace; background: #f4f5f7; }
        pre { padding: 0.8em; overflow-x: auto; white-space: pre-wrap; }
        blockquote { border-left: 4px solid #c8ced8; margin-left: 0; padding-left: 1em; color: #4a5060; }
        img { max-width: 100%; }
        .cover { page-break-after: always; text-align: center; }
        .cover img { max-height: 95vh; }
        """;

    public static string HtmlPage(string title, string body, string language = "pt-BR") => $"""
        <!DOCTYPE html>
        <html lang="{language}"><head><meta charset="utf-8"><title>{TextWriters.E(title)}</title><style>{Css}</style></head>
        <body>
        {body}
        </body></html>
        """;

    public static string MarkdownToHtmlPage(string markdown, string title) => HtmlPage(title, Markdown.ToHtml(markdown, MarkdownPipeline));

    /// <summary>Plain text as a structure: one paragraph per non-empty line.</summary>
    public static DocModel FromPlainText(string text, string title)
    {
        var model = new DocModel { Title = title };
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                model.Blocks.Add(new ParagraphBlock(line.TrimEnd()));
            }
        }

        return model;
    }

    public async Task HtmlToPdfAsync(string htmlPath, string pdfPath, CancellationToken ct) =>
        await WebView.PrintAsync(htmlPath, pdfPath, ct).ConfigureAwait(false);

    // ------------------------------------------------------------ PDF helpers
    /// <summary>Recovers the structure of a PDF, with OCR for image-only pages when Windows OCR is available.</summary>
    public async Task<DocModel> PdfModelAsync(string pdfPath, ConversionContext context, double from, double to, CancellationToken ct)
    {
        var ocr = WindowsOcr.IsAvailable ? WindowsOcr.ForPdf(pdfPath) : null;
        var model = await PdfStructure.ExtractAsync(pdfPath, ocr, p => context.Report(from + ((to - from) * p), null), ct).ConfigureAwait(false);
        if (model.UsedOcr)
        {
            context.Notes.Add(L.Get("Note_OcrUsed"));
        }
        else if (ocr is null && model.Pages.Any(p => p.Lines.Count == 0))
        {
            context.Notes.Add(L.Get("Note_OcrMissing"));
        }

        if (string.IsNullOrWhiteSpace(model.Title))
        {
            model.Title = context.BaseName;
        }

        return model;
    }

    /// <summary>
    /// Renders every page at 300 DPI. One page → "base.png"; several → a new folder "base (páginas)" with
    /// "base (página 01).png"… (<paramref name="folderKey"/> picks "páginas"/"slides").
    /// </summary>
    public static IReadOnlyList<string> PdfToImages(string pdfPath, ConversionContext context, string folderKey, bool alwaysFolder, CancellationToken ct)
    {
        int pages = PdfRender.PageCount(pdfPath);
        string extension = context.ToFormat == "jpg" ? "jpg" : "png";
        if (pages == 1 && !alwaysFolder)
        {
            using var single = context.Output.NewFile(context.BaseName, extension);
            PdfRender.SavePage(pdfPath, 0, single.TempPath, context.ToFormat, ImageDpi, context.Quality.JpegQuality);
            return [single.Commit()];
        }

        using var folder = context.Output.NewDirectory(OutputNamer.WithSuffix(context.BaseName, L.Get($"Folder_{folderKey}")));
        string digits = pages >= 100 ? "000" : pages >= 10 ? "00" : "0";
        string itemKey = folderKey == "slides" ? "Suffix_slide" : "Suffix_page";
        for (int i = 0; i < pages; i++)
        {
            ct.ThrowIfCancellationRequested();
            string name = OutputNamer.WithSuffix(context.BaseName, L.Format(itemKey, (i + 1).ToString(digits, System.Globalization.CultureInfo.InvariantCulture)));
            PdfRender.SavePage(pdfPath, i, Path.Combine(folder.TempPath, $"{name}.{extension}"), context.ToFormat, ImageDpi, context.Quality.JpegQuality);
            context.Report((i + 1.0) / pages, null);
        }

        return [folder.Commit()];
    }

    /// <summary>
    /// Apple Pages bundles carry a QuickLook preview (Preview.pdf, or a JPEG thumbnail). Extracts it as a PDF
    /// in <paramref name="work"/>; fails with a clear message when there is none.
    /// </summary>
    public static string ExtractPagesPreview(string pagesPath, WorkDir work, Core.Settings.QualitySettings quality)
    {
        string pdf = work.File("preview.pdf");
        try
        {
            if (Directory.Exists(pagesPath))
            {
                // Older Pages documents are folders (packages).
                string? pdfInFolder = Directory.EnumerateFiles(pagesPath, "*.pdf", SearchOption.AllDirectories).FirstOrDefault(p => Path.GetFileName(p).Contains("Preview", StringComparison.OrdinalIgnoreCase));
                if (pdfInFolder is not null)
                {
                    File.Copy(pdfInFolder, pdf);
                    return pdf;
                }

                string? jpgInFolder = Directory.EnumerateFiles(pagesPath, "*.jp*g", SearchOption.AllDirectories).FirstOrDefault();
                if (jpgInFolder is not null)
                {
                    ImagePdf.Write([jpgInFolder], pdf, quality, _ => { }, CancellationToken.None);
                    return pdf;
                }
            }
            else
            {
                using var zip = ZipFile.OpenRead(pagesPath);
                var entry = zip.Entries.FirstOrDefault(e => e.FullName.Equals("QuickLook/Preview.pdf", StringComparison.OrdinalIgnoreCase))
                    ?? zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("preview.pdf", StringComparison.OrdinalIgnoreCase));
                if (entry is not null)
                {
                    entry.ExtractToFile(pdf);
                    return pdf;
                }

                var jpeg = zip.Entries.FirstOrDefault(e => e.FullName.Equals("preview.jpg", StringComparison.OrdinalIgnoreCase))
                    ?? zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("Thumbnail.jpg", StringComparison.OrdinalIgnoreCase));
                if (jpeg is not null)
                {
                    string jpg = work.File("preview.jpg");
                    jpeg.ExtractToFile(jpg);
                    ImagePdf.Write([jpg], pdf, quality, _ => { }, CancellationToken.None);
                    return pdf;
                }
            }
        }
        catch (InvalidDataException ex)
        {
            throw new CirandaException(L.Format("Error_Corrupt", Path.GetFileName(pagesPath), "PAGES"), ex.Message, pagesPath, ex);
        }

        throw new CirandaException(L.Get("Error_PagesNoPreview"), filePath: pagesPath);
    }
}
