using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using Ciranda.Core.Catalog;
using Ciranda.Engines.Documents;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using ImageMagick;
using UglyToad.PdfPig;

namespace Ciranda.Engines.Tests;

/// <summary>Validation of document-like outputs (PDF, Office Open XML, OpenDocument, EPUB, text).</summary>
internal static class DocumentValidator
{
    /// <summary>Fragment every text-bearing fixture contains (accent-free so OCR and hyphenation cannot break it).</summary>
    private const string Needle = "irandinha";

    public static void Validate(Category category, string from, string to, string input, string output)
    {
        bool textual = category != Category.Presentation && !(category == Category.Spreadsheet && to == "pdf");
        switch (to)
        {
            case "pdf":
                using (var pdf = PdfDocument.Open(output))
                {
                    pdf.NumberOfPages.Should().BeGreaterThan(0);
                    if (textual)
                    {
                        string text = string.Join(' ', pdf.GetPages().Select(p => p.Text));
                        text.Should().Contain(Needle, $"{from} → pdf keeps the text");
                    }

                    if (category == Category.Presentation)
                    {
                        pdf.NumberOfPages.Should().Be(2, "one page per slide");
                    }
                }

                break;
            case "docx":
                ValidateOpenXml(WordprocessingDocument.Open(output, false));
                using (var word = WordprocessingDocument.Open(output, false))
                {
                    word.MainDocumentPart!.Document!.InnerText.Should().Contain(Needle);
                }

                break;
            case "pptx":
                ValidateOpenXml(PresentationDocument.Open(output, false));
                using (var ppt = PresentationDocument.Open(output, false))
                {
                    int slides = ppt.PresentationPart!.SlideParts.Count();
                    slides.Should().Be(PdfPageCount(input), "one slide per PDF page");
                    string all = string.Concat(ppt.PresentationPart.SlideParts.Select(s => s.Slide!.InnerText));
                    all.Should().Contain(Needle);
                }

                break;
            case "xlsx":
                ValidateOpenXml(SpreadsheetDocument.Open(output, false));
                using (var book = new XLWorkbook(output))
                {
                    string cells = string.Join(' ', book.Worksheets.SelectMany(w => w.CellsUsed()).Select(c => c.GetFormattedString()));
                    if (category == Category.Pdf)
                    {
                        cells.Should().Contain("Recife").And.Contain("Olinda", "the table rows are recovered");
                        book.Worksheets.First().Cell(1, 1).GetString().Should().Be("Cidade");
                    }
                    else
                    {
                        cells.Should().Contain(Needle);
                    }
                }

                break;
            case "odt":
            case "ods":
                ValidateOpenDocument(output, to == "odt" ? "application/vnd.oasis.opendocument.text" : "application/vnd.oasis.opendocument.spreadsheet");
                break;
            case "epub":
                using (var zip = ZipFile.OpenRead(output))
                {
                    zip.Entries[0].FullName.Should().Be("mimetype", "the mimetype entry comes first");
                    zip.Entries[0].CompressedLength.Should().Be(zip.Entries[0].Length, "the mimetype entry is stored");
                    ReadEntry(zip.Entries[0]).Should().Be("application/epub+zip");
                    string xhtml = string.Concat(zip.Entries.Where(e => e.FullName.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase)).Select(ReadEntry));
                    xhtml.Should().Contain(Needle);
                }

                break;
            case "txt" or "md" or "html":
                File.ReadAllText(output).Should().Contain(Needle);
                break;
            case "csv" or "tsv":
                ValidateDelimited(output, to);
                break;
            case "png" or "jpg":
                var images = Directory.Exists(output) ? Directory.GetFiles(output) : [output];
                images.Should().NotBeEmpty();
                foreach (var file in images)
                {
                    using var stream = File.OpenRead(file);
                    using var image = new MagickImage(stream);
                    image.Format.Should().Be(to == "png" ? MagickFormat.Png : MagickFormat.Jpeg);
                    image.Width.Should().BeGreaterThan(500);
                }

                if (category == Category.Presentation)
                {
                    Directory.Exists(output).Should().BeTrue("slides always go to a folder");
                    images.Should().HaveCount(2);
                }

                break;
            default:
                throw new InvalidOperationException($"No document validator for {to}.");
        }
    }

    private static void ValidateOpenXml(OpenXmlPackage package)
    {
        using (package)
        {
            var errors = new OpenXmlValidator(FileFormatVersions.Office2019).Validate(package).ToList();
            errors.Should().BeEmpty(string.Join("\n", errors.Take(5).Select(e => $"{e.Path?.XPath}: {e.Description}")));
        }
    }

    private static void ValidateOpenDocument(string path, string mimetype)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("mimetype");
        entry.Should().NotBeNull();
        ReadEntry(entry!).Should().Be(mimetype);
        ReadEntry(zip.GetEntry("content.xml")!).Should().Contain(Needle);
    }

    private static void ValidateDelimited(string path, string format)
    {
        var files = Directory.Exists(path) ? Directory.GetFiles(path) : [path];
        var bytes = File.ReadAllBytes(files[0]);
        bytes.Take(3).Should().Equal([0xEF, 0xBB, 0xBF], "UTF-8 with BOM so Excel detects the encoding");
        string all = string.Concat(files.Select(f => File.ReadAllText(f, Encoding.UTF8)));
        all.Should().Contain(Needle);
        if (format == "tsv")
        {
            all.Should().Contain("\t");
        }
    }

    private static int PdfPageCount(string path)
    {
        using var pdf = PdfDocument.Open(path);
        return pdf.NumberOfPages;
    }

    private static string ReadEntry(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
