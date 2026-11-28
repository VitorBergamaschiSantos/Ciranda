using System.Text;
using Ciranda.Core.Catalog;
using Ciranda.Core.Localization;
using Ciranda.Engines.Conversion;
using ImageMagick;

namespace Ciranda.Engines.Documents;

/// <summary>PDF → DOCX, ODT, PPTX, XLSX, JPG, PNG, EPUB, TXT, MD.</summary>
public sealed class PdfConverter : IConverter
{
    private readonly DocumentServices _services;

    public PdfConverter(DocumentServices services) => _services = services;

    public bool Supports(Category category, string routeName) => category == Category.Pdf;

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionContext context, CancellationToken ct) =>
        ConvertPdfAsync(context.InputPath, context, ct);

    /// <summary>Converts <paramref name="pdfPath"/> (the input itself, or a PDF produced by an earlier step) to the context's target.</summary>
    public async Task<IReadOnlyList<string>> ConvertPdfAsync(string pdfPath, ConversionContext context, CancellationToken ct)
    {
        switch (context.ToFormat)
        {
            case "jpg":
            case "png":
                return await Task.Run(() => DocumentServices.PdfToImages(pdfPath, context, "pages", alwaysFolder: false, ct), ct).ConfigureAwait(false);

            case "txt":
            case "md":
            case "html":
            {
                var model = await _services.PdfModelAsync(pdfPath, context, 0, 0.9, ct).ConfigureAwait(false);
                string text = context.ToFormat switch
                {
                    "txt" => TextWriters.PlainText(model),
                    "md" => TextWriters.Markdown(model),
                    _ => DocumentServices.HtmlPage(model.Title, TextWriters.HtmlBody(model.Blocks)),
                };
                using var output = context.Output.NewFile(context.BaseName, context.TargetExtension);
                await File.WriteAllTextAsync(output.TempPath, text, new UTF8Encoding(context.ToFormat == "txt"), ct).ConfigureAwait(false);
                return [output.Commit()];
            }

            case "docx":
            {
                var model = await _services.PdfModelAsync(pdfPath, context, 0, 0.9, ct).ConfigureAwait(false);
                context.Notes.Add(L.Get("Note_LayoutMayChange"));
                using var output = context.Output.NewFile(context.BaseName, "docx");
                await using (var stream = File.Create(output.TempPath))
                {
                    DocxWriter.Write(model, stream);
                }

                return [output.Commit()];
            }

            case "odt":
            {
                var model = await _services.PdfModelAsync(pdfPath, context, 0, 0.7, ct).ConfigureAwait(false);
                context.Notes.Add(L.Get("Note_LayoutMayChange"));
                using var work = new WorkDir();
                string docx = work.File("in.docx");
                await using (var stream = File.Create(docx))
                {
                    DocxWriter.Write(model, stream);
                }

                using var output = context.Output.NewFile(context.BaseName, "odt");
                if (context.Route.Name.EndsWith("libreoffice", StringComparison.Ordinal))
                {
                    string produced = await _services.LibreOffice.ConvertAsync(docx, "odt", work.Path, ct).ConfigureAwait(false);
                    File.Copy(produced, output.TempPath, overwrite: true);
                }
                else
                {
                    string odt = work.File("out.odt");
                    await _services.Pandoc.ConvertAsync(docx, "docx", odt, "odt", null, model.Title, ct).ConfigureAwait(false);
                    File.Copy(odt, output.TempPath, overwrite: true);
                }

                return [output.Commit()];
            }

            case "xlsx":
            {
                var model = await _services.PdfModelAsync(pdfPath, context, 0, 0.9, ct).ConfigureAwait(false);
                using var output = context.Output.NewFile(context.BaseName, "xlsx");
                await using (var stream = File.Create(output.TempPath))
                {
                    XlsxWriter.Write(model, stream);
                }

                return [output.Commit()];
            }

            case "pptx":
            {
                var model = await _services.PdfModelAsync(pdfPath, context, 0, 0.5, ct).ConfigureAwait(false);
                var slides = new List<SlidePage>();
                for (int i = 0; i < model.Pages.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var page = model.Pages[i];
                    slides.Add(new SlidePage(Jpeg(pdfPath, i, 150, context.Quality.JpegQuality), page.Width, page.Height, page.Lines));
                    context.Report(0.5 + (0.45 * (i + 1) / model.Pages.Count), null);
                }

                using var output = context.Output.NewFile(context.BaseName, "pptx");
                await using (var stream = File.Create(output.TempPath))
                {
                    PptxWriter.Write(stream, slides, model.Title);
                }

                return [output.Commit()];
            }

            case "epub":
            {
                bool fixedLayout = context.Option("epub-layout", "reflow") == "fixed";
                using var output = context.Output.NewFile(context.BaseName, "epub");
                if (fixedLayout)
                {
                    int count = PdfRender.PageCount(pdfPath);
                    var pages = new List<(byte[], int, int)>();
                    for (int i = 0; i < count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        byte[] jpeg = Jpeg(pdfPath, i, 150, context.Quality.JpegQuality);
                        var info = new MagickImageInfo(jpeg);
                        pages.Add((jpeg, (int)info.Width, (int)info.Height));
                        context.Report((i + 1.0) / count, null);
                    }

                    await using var stream = File.Create(output.TempPath);
                    EpubWriter.WriteFixedLayout(stream, pages, context.BaseName, "pt-BR");
                }
                else
                {
                    var model = await _services.PdfModelAsync(pdfPath, context, 0, 0.9, ct).ConfigureAwait(false);
                    context.Notes.Add(L.Get("Note_LayoutMayChange"));
                    await using var stream = File.Create(output.TempPath);
                    EpubWriter.WriteReflowable(stream, model, model.Title, "pt-BR");
                }

                return [output.Commit()];
            }

            default:
                throw new NotSupportedException($"PDF → {context.ToFormat}");
        }
    }

    private static byte[] Jpeg(string pdfPath, int pageIndex, int dpi, int quality)
    {
        byte[] png = PdfRender.RenderPng(pdfPath, pageIndex, dpi);
        using var image = new MagickImage(png);
        image.Quality = (uint)Math.Clamp(quality, 60, 95);
        using var ms = new MemoryStream();
        image.Write(ms, MagickFormat.Jpeg);
        return ms.ToArray();
    }
}
