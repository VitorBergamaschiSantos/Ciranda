using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Output;
using Ciranda.Engines.Conversion;

namespace Ciranda.Engines.Documents;

/// <summary>EPUB → PDF (Pandoc → HTML with cover and table of contents → WebView2) and → DOCX/ODT/TXT/MD/HTML (Pandoc).</summary>
public sealed class EpubConverter : IConverter
{
    private readonly DocumentServices _services;

    public EpubConverter(DocumentServices services) => _services = services;

    public bool Supports(Category category, string routeName) => category == Category.Epub;

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionContext context, CancellationToken ct)
    {
        using var work = new WorkDir();
        string staged = work.Stage(context.InputPath, "epub");
        string title = BookTitle(staged) ?? context.BaseName;
        context.Report(0.1, null);
        if (context.ToFormat == "pdf")
        {
            string css = work.File("style.css");
            await File.WriteAllTextAsync(css, DocumentServices.Css, ct).ConfigureAwait(false);
            string html = work.File("book.html");
            await _services.Pandoc.ConvertAsync(staged, "epub", html, "html", null, title, ct, "--toc", "--toc-depth=2", $"--css={css}").ConfigureAwait(false);
            if (CoverImage(staged) is { } cover)
            {
                string page = await File.ReadAllTextAsync(html, ct).ConfigureAwait(false);
                string figure = $"<div class=\"cover\"><img src=\"data:{cover.Mime};base64,{Convert.ToBase64String(cover.Bytes)}\" alt=\"\"/></div>";
                int body = page.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
                int insert = body < 0 ? -1 : page.IndexOf('>', body) + 1;
                if (insert > 0)
                {
                    page = page.Insert(insert, figure);
                    await File.WriteAllTextAsync(html, page, Encoding.UTF8, ct).ConfigureAwait(false);
                }
            }

            context.Report(0.6, null);
            string pdf = work.File("book.pdf");
            await _services.HtmlToPdfAsync(html, pdf, ct).ConfigureAwait(false);
            return [Commit(pdf, context)];
        }

        string produced = work.File("out." + context.TargetExtension);
        var extra = context.ToFormat == "html" ? new[] { "--toc" } : [];
        await _services.Pandoc.ConvertAsync(staged, "epub", produced, context.ToFormat, null, title, ct, extra).ConfigureAwait(false);
        return [Commit(produced, context)];
    }

    private static string Commit(string produced, ConversionContext context)
    {
        using var output = context.Output.NewFile(context.BaseName, context.TargetExtension);
        File.Copy(produced, output.TempPath, overwrite: true);
        return output.Commit();
    }

    private static XDocument? Package(ZipArchive zip, out string folder)
    {
        folder = string.Empty;
        var container = zip.GetEntry("META-INF/container.xml");
        if (container is null)
        {
            return null;
        }

        using var cs = container.Open();
        var path = XDocument.Load(cs).Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
        var opf = path is null ? null : zip.GetEntry(path);
        if (opf is null)
        {
            return null;
        }

        folder = Path.GetDirectoryName(path!)?.Replace('\\', '/') ?? string.Empty;
        using var os = opf.Open();
        return XDocument.Load(os);
    }

    private static string? BookTitle(string epub)
    {
        try
        {
            using var zip = ZipFile.OpenRead(epub);
            return Package(zip, out _)?.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Trim();
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException or IOException)
        {
            throw new CirandaException(L.Format("Error_Corrupt", Path.GetFileName(epub), "EPUB"), ex.Message, epub, ex);
        }
    }

    /// <summary>Finds the cover image (EPUB 3 properties="cover-image" or EPUB 2 meta name="cover").</summary>
    private static (byte[] Bytes, string Mime)? CoverImage(string epub)
    {
        using var zip = ZipFile.OpenRead(epub);
        var opf = Package(zip, out string folder);
        if (opf is null)
        {
            return null;
        }

        var items = opf.Descendants().Where(e => e.Name.LocalName == "item").ToList();
        string? coverId = opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "meta" && (string?)e.Attribute("name") == "cover")?.Attribute("content")?.Value;
        var item = items.FirstOrDefault(i => ((string?)i.Attribute("properties"))?.Contains("cover-image", StringComparison.Ordinal) == true)
            ?? items.FirstOrDefault(i => (string?)i.Attribute("id") == coverId);
        string? href = item?.Attribute("href")?.Value;
        if (href is null)
        {
            return null;
        }

        var entry = zip.GetEntry(string.IsNullOrEmpty(folder) ? href : $"{folder}/{href}");
        if (entry is null)
        {
            return null;
        }

        using var stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return (ms.ToArray(), (string?)item!.Attribute("media-type") ?? "image/jpeg");
    }
}

/// <summary>Presentations (PPTX, PPT, ODP) → PDF, or JPG/PNG (one file per slide, in a folder).</summary>
public sealed class PresentationConverter : IConverter
{
    private readonly DocumentServices _services;

    public PresentationConverter(DocumentServices services) => _services = services;

    public bool Supports(Category category, string routeName) => category == Category.Presentation;

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionContext context, CancellationToken ct)
    {
        using var work = new WorkDir();
        string staged = work.Stage(context.InputPath, FormatCatalog.GetFormat(context.FromFormat).PrimaryExtension);
        context.Report(0.05, null);
        switch (context.Route.Name, context.ToFormat)
        {
            case ("powerpoint", "pdf"):
            {
                string pdf = work.File("out.pdf");
                await _services.Office.PowerPointToPdfAsync(staged, pdf, ct).ConfigureAwait(false);
                return [Commit(pdf, context, "pdf")];
            }

            case ("powerpoint", _):
            {
                var images = await _services.Office.PowerPointToImagesAsync(staged, work.Path, context.ToFormat, ct).ConfigureAwait(false);
                using var folder = context.Output.NewDirectory(OutputNamer.WithSuffix(context.BaseName, L.Get("Folder_slides")));
                string digits = images.Count >= 100 ? "000" : images.Count >= 10 ? "00" : "0";
                for (int i = 0; i < images.Count; i++)
                {
                    string name = OutputNamer.WithSuffix(context.BaseName, L.Format("Suffix_slide", (i + 1).ToString(digits, System.Globalization.CultureInfo.InvariantCulture)));
                    File.Move(images[i], Path.Combine(folder.TempPath, $"{name}.{context.TargetExtension}"));
                }

                return [folder.Commit()];
            }

            case ("libreoffice", "pdf"):
            {
                string pdf = await _services.LibreOffice.ConvertAsync(staged, "pdf", Directory.CreateDirectory(Path.Combine(work.Path, "lo")).FullName, ct).ConfigureAwait(false);
                return [Commit(pdf, context, "pdf")];
            }

            case ("libreoffice+pdfium", _):
            {
                string pdf = await _services.LibreOffice.ConvertAsync(staged, "pdf", Directory.CreateDirectory(Path.Combine(work.Path, "lo")).FullName, ct).ConfigureAwait(false);
                return await Task.Run(() => DocumentServices.PdfToImages(pdf, context, "slides", alwaysFolder: true, ct), ct).ConfigureAwait(false);
            }

            default:
                throw new NotSupportedException($"Presentation route {context.Route.Name} → {context.ToFormat}.");
        }
    }

    private static string Commit(string produced, ConversionContext context, string extension)
    {
        using var output = context.Output.NewFile(context.BaseName, extension);
        File.Copy(produced, output.TempPath, overwrite: true);
        return output.Commit();
    }
}
