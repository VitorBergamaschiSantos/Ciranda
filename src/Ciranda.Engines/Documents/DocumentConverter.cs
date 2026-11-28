using System.Text;
using System.Text.RegularExpressions;
using Ciranda.Core.Catalog;
using Ciranda.Engines.Conversion;
using Ciranda.Engines.Subtitles;

namespace Ciranda.Engines.Documents;

/// <summary>
/// Documents (DOCX, DOC, ODT, PAGES, MD, TXT, RTF, RTFD, HTML) → DOCX, ODT, PDF, TXT, MD, HTML, EPUB, PNG, JPG,
/// following the catalog route: Word (COM) → LibreOffice → Pandoc + WebView2, Markdig for Markdown, built-in
/// writers for plain text and the QuickLook preview for Apple Pages.
/// </summary>
public sealed partial class DocumentConverter : IConverter
{
    private readonly DocumentServices _services;
    private readonly PdfConverter _pdf;

    public DocumentConverter(DocumentServices services, PdfConverter pdf)
    {
        _services = services;
        _pdf = pdf;
    }

    public bool Supports(Category category, string routeName) => category == Category.Document;

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionContext context, CancellationToken ct)
    {
        string route = context.Route.Name;
        string from = context.FromFormat;
        string to = context.ToFormat;
        using var work = new WorkDir();

        // Apple Pages: everything goes through the embedded preview PDF.
        if (route.StartsWith("pages-preview", StringComparison.Ordinal))
        {
            string preview = DocumentServices.ExtractPagesPreview(context.InputPath, work, context.Quality);
            if (to == "pdf")
            {
                return [CommitCopy(preview, context, "pdf")];
            }

            if (to == "html")
            {
                var model = await _services.PdfModelAsync(preview, context, 0, 0.9, ct).ConfigureAwait(false);
                return [await WriteTextAsync(context, DocumentServices.MarkdownToHtmlPage(TextWriters.Markdown(model), model.Title), "html", ct).ConfigureAwait(false)];
            }

            return await _pdf.ConvertPdfAsync(preview, context, ct).ConfigureAwait(false);
        }

        // Anything that ends in images goes through a PDF first.
        if (to is "png" or "jpg")
        {
            string pdf = await ToPdfAsync(context, work, route.Replace("+pdfium", string.Empty, StringComparison.Ordinal), ct).ConfigureAwait(false);
            return await Task.Run(() => DocumentServices.PdfToImages(pdf, context, "pages", alwaysFolder: false, ct), ct).ConfigureAwait(false);
        }

        if (to == "pdf")
        {
            string pdf = await ToPdfAsync(context, work, route, ct).ConfigureAwait(false);
            return [CommitCopy(pdf, context, "pdf")];
        }

        switch (route)
        {
            case "markdig":
            {
                string md = await File.ReadAllTextAsync(context.InputPath, ct).ConfigureAwait(false);
                return [await WriteTextAsync(context, DocumentServices.MarkdownToHtmlPage(md, context.BaseName), "html", ct).ConfigureAwait(false)];
            }

            case "builtin":
            {
                string text = SubtitleFormat.ReadText(context.InputPath);
                var model = DocumentServices.FromPlainText(text, context.BaseName);
                string content = to == "md" ? TextWriters.Markdown(model) : DocumentServices.HtmlPage(context.BaseName, TextWriters.HtmlBody(model.Blocks));
                return [await WriteTextAsync(context, content, to, ct).ConfigureAwait(false)];
            }

            case "openxml":
            {
                var model = DocumentServices.FromPlainText(SubtitleFormat.ReadText(context.InputPath), context.BaseName);
                using var output = context.Output.NewFile(context.BaseName, "docx");
                await using (var stream = File.Create(output.TempPath))
                {
                    DocxWriter.Write(model, stream);
                }

                return [output.Commit()];
            }

            case "word":
            {
                string staged = Stage(context, work);
                string produced = work.File("out." + Extension(to));
                await _services.Office.WordSaveAsAsync(staged, produced, to, ct).ConfigureAwait(false);
                if (to == "html")
                {
                    InlineImages(produced);
                }

                return [CommitCopy(produced, context, to)];
            }

            case "libreoffice":
            {
                string staged = Stage(context, work);
                string outDir = Directory.CreateDirectory(Path.Combine(work.Path, "out")).FullName;
                string produced = await _services.LibreOffice.ConvertAsync(staged, to, outDir, ct).ConfigureAwait(false);
                return [CommitCopy(produced, context, to)];
            }

            case "word+pandoc":
            case "libreoffice+pandoc":
            {
                string staged = Stage(context, work);
                string docx = work.File("mid.docx");
                if (route.StartsWith("word", StringComparison.Ordinal))
                {
                    await _services.Office.WordSaveAsAsync(staged, docx, "docx", ct).ConfigureAwait(false);
                }
                else
                {
                    docx = await _services.LibreOffice.ConvertAsync(staged, "docx", Directory.CreateDirectory(Path.Combine(work.Path, "lo")).FullName, ct).ConfigureAwait(false);
                }

                string produced = work.File("out." + Extension(to));
                await _services.Pandoc.ConvertAsync(docx, "docx", produced, to, null, context.BaseName, ct).ConfigureAwait(false);
                return [CommitCopy(produced, context, to)];
            }

            case "pandoc":
                return [await PandocAsync(context, work, to, ct).ConfigureAwait(false)];

            default:
                throw new NotSupportedException($"Document route {route}.");
        }
    }

    /// <summary>Produces a PDF in the work folder with the first half of the route (word / libreoffice / pandoc+webview2 / markdig+webview2 / webview2).</summary>
    private async Task<string> ToPdfAsync(ConversionContext context, WorkDir work, string route, CancellationToken ct)
    {
        string pdf = work.File("out.pdf");
        switch (route)
        {
            case "word":
                await _services.Office.WordSaveAsAsync(Stage(context, work), pdf, "pdf", ct).ConfigureAwait(false);
                return pdf;
            case "libreoffice":
                return await _services.LibreOffice.ConvertAsync(Stage(context, work), "pdf", Directory.CreateDirectory(Path.Combine(work.Path, "lo")).FullName, ct).ConfigureAwait(false);
            case "markdig+webview2":
            {
                string md = await File.ReadAllTextAsync(context.InputPath, ct).ConfigureAwait(false);
                // Written next to the original so relative images in the Markdown resolve.
                string html = work.File("page.html");
                await File.WriteAllTextAsync(html, InjectBase(DocumentServices.MarkdownToHtmlPage(md, context.BaseName), context.InputPath), Encoding.UTF8, ct).ConfigureAwait(false);
                await _services.HtmlToPdfAsync(html, pdf, ct).ConfigureAwait(false);
                return pdf;
            }

            case "webview2":
                if (context.FromFormat == "html")
                {
                    await _services.HtmlToPdfAsync(Path.GetFullPath(context.InputPath), pdf, ct).ConfigureAwait(false);
                }
                else
                {
                    string text = SubtitleFormat.ReadText(context.InputPath);
                    string html = work.File("page.html");
                    string body = $"<pre style=\"white-space: pre-wrap; font-family: Consolas, monospace; background: none;\">{TextWriters.E(text)}</pre>";
                    await File.WriteAllTextAsync(html, DocumentServices.HtmlPage(context.BaseName, body), Encoding.UTF8, ct).ConfigureAwait(false);
                    await _services.HtmlToPdfAsync(html, pdf, ct).ConfigureAwait(false);
                }

                return pdf;
            case "pandoc+webview2":
            {
                string staged = Stage(context, work);
                string html = work.File("page.html");
                await _services.Pandoc.ConvertAsync(staged, context.FromFormat, html, "html", Path.GetDirectoryName(context.InputPath), context.BaseName, ct,
                    $"--css={WriteCss(work)}").ConfigureAwait(false);
                await _services.HtmlToPdfAsync(html, pdf, ct).ConfigureAwait(false);
                return pdf;
            }

            default:
                throw new NotSupportedException($"No PDF step for route {route}.");
        }
    }

    private async Task<string> PandocAsync(ConversionContext context, WorkDir work, string to, CancellationToken ct)
    {
        string from = context.FromFormat;
        string produced = work.File("out." + Extension(to));
        if (from == "txt")
        {
            // Pandoc has no plain-text reader: go through our own structure.
            var model = DocumentServices.FromPlainText(SubtitleFormat.ReadText(context.InputPath), context.BaseName);
            if (to == "epub")
            {
                await using (var stream = File.Create(produced))
                {
                    EpubWriter.WriteReflowable(stream, model, context.BaseName, "pt-BR");
                }

                return CommitCopy(produced, context, to);
            }

            string docx = work.File("mid.docx");
            await using (var stream = File.Create(docx))
            {
                DocxWriter.Write(model, stream);
            }

            await _services.Pandoc.ConvertAsync(docx, "docx", produced, to, null, context.BaseName, ct).ConfigureAwait(false);
            return CommitCopy(produced, context, to);
        }

        string staged = Stage(context, work);
        await _services.Pandoc.ConvertAsync(staged, from, produced, to, Path.GetDirectoryName(Path.GetFullPath(context.InputPath)), context.BaseName, ct).ConfigureAwait(false);
        return CommitCopy(produced, context, to);
    }

    /// <summary>Copies the input into the work folder (RTFD bundles resolve to their TXT.rtf).</summary>
    private static string Stage(ConversionContext context, WorkDir work)
    {
        if (context.FromFormat == "rtfd")
        {
            string rtf = Directory.EnumerateFiles(context.InputPath, "*.rtf").OrderBy(f => Path.GetFileName(f).Equals("TXT.rtf", StringComparison.OrdinalIgnoreCase) ? 0 : 1).FirstOrDefault()
                ?? throw new Core.Jobs.CirandaException(Core.Localization.L.Format("Error_Corrupt", Path.GetFileName(context.InputPath.TrimEnd('\\')), "RTFD"), filePath: context.InputPath);
            return work.Stage(rtf, "rtf");
        }

        return work.Stage(context.InputPath, FormatCatalog.GetFormat(context.FromFormat).PrimaryExtension);
    }

    private static string CommitCopy(string produced, ConversionContext context, string target)
    {
        using var output = context.Output.NewFile(context.BaseName, Extension(target));
        File.Copy(produced, output.TempPath, overwrite: true);
        return output.Commit();
    }

    private static async Task<string> WriteTextAsync(ConversionContext context, string content, string target, CancellationToken ct)
    {
        using var output = context.Output.NewFile(context.BaseName, Extension(target));
        await File.WriteAllTextAsync(output.TempPath, content, new UTF8Encoding(target == "txt"), ct).ConfigureAwait(false);
        return output.Commit();
    }

    private static string Extension(string target) => FormatCatalog.GetFormat(target).PrimaryExtension;

    private static string WriteCss(WorkDir work)
    {
        string css = work.File("style.css");
        File.WriteAllText(css, DocumentServices.Css);
        return css;
    }

    /// <summary>Adds a &lt;base&gt; so relative links in a generated page resolve against the original folder.</summary>
    private static string InjectBase(string html, string originalPath)
    {
        string folder = new Uri(Path.GetDirectoryName(Path.GetFullPath(originalPath)) + Path.DirectorySeparatorChar).AbsoluteUri;
        return html.Replace("<head>", $"<head><base href=\"{folder}\">", StringComparison.Ordinal);
    }

    /// <summary>Word's filtered HTML puts images in "name_files": inline them as data URIs so the result is one file.</summary>
    private static void InlineImages(string htmlPath)
    {
        string folder = Path.GetDirectoryName(htmlPath)!;
        string html = File.ReadAllText(htmlPath);
        html = ImageSource().Replace(html, m =>
        {
            string src = System.Net.WebUtility.UrlDecode(m.Groups["src"].Value);
            string file = Path.Combine(folder, src.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(file))
            {
                return m.Value;
            }

            string mime = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".gif" => "image/gif",
                ".svg" => "image/svg+xml",
                _ => "image/jpeg",
            };
            return $"src=\"data:{mime};base64,{Convert.ToBase64String(File.ReadAllBytes(file))}\"";
        });
        File.WriteAllText(htmlPath, html);
    }

    [GeneratedRegex("src=\"(?<src>[^\"]+_(files|arquivos)/[^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex ImageSource();
}
