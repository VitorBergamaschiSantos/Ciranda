using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using Ciranda.Core.Settings;
using Ciranda.Engines.Documents;
using Ciranda.Engines.Images;
using ImageMagick;
using ImageMagick.Drawing;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Ciranda.Fixtures;

public static partial class SampleFiles
{
    private static readonly Lazy<DocumentServices> Documents = new(() => new DocumentServices(Locator));

    /// <summary>The structure every word-processing fixture contains.</summary>
    public static DocModel SampleDocument()
    {
        var model = new DocModel { Title = "Ciranda" };
        model.Blocks.Add(new HeadingBlock(1, "Relatório da Ciranda"));
        model.Blocks.Add(new ParagraphBlock($"{ControlText}, vamos todos cirandar. Este parágrafo tem acentuação: ação, emoção, coração."));
        model.Blocks.Add(new HeadingBlock(2, "Lista de passos"));
        model.Blocks.Add(new ListItemBlock("Formar a roda", false));
        model.Blocks.Add(new ListItemBlock("Dar as mãos", false));
        model.Blocks.Add(new ListItemBlock("Girar devagar", false));
        model.Blocks.Add(new HeadingBlock(2, "Tabela"));
        model.Blocks.Add(new TableBlock([["Cidade", "Pessoas", "Voltas"], ["Recife", "120", "8"], ["Olinda", "85", "5"], ["Itamaracá", "40", "3"]]));
        model.Blocks.Add(new ParagraphBlock("Fim do relatório."));
        return model;
    }

    private static partial bool GenerateDocument(string key, string path, string fileName)
    {
        switch (key)
        {
            case "pdf":
                WriteTextPdf(path);
                return true;
            case "scanned.pdf":
                WriteScannedPdf(path);
                return true;
            case "docx":
                using (var stream = File.Create(path))
                {
                    DocxWriter.Write(SampleDocument(), stream);
                }

                return true;
            case "doc":
                return ViaWord(For("docx")!, path, "doc");
            case "odt":
                Documents.Value.Pandoc.ConvertAsync(For("docx")!, "docx", path, "odt", null, "Ciranda", CancellationToken.None).GetAwaiter().GetResult();
                return true;
            case "pages":
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    zip.CreateEntryFromFile(For("pdf")!, "QuickLook/Preview.pdf");
                    using var w = new StreamWriter(zip.CreateEntry("Index/Document.iwa").Open());
                    w.Write("not a real iwa stream");
                }

                return true;
            case "md":
                File.WriteAllText(path, $"""
                    # Relatório da Ciranda

                    {ControlText}, vamos todos cirandar. Acentuação: ação, emoção, coração.

                    ## Lista de passos

                    - Formar a roda
                    - Dar as mãos
                    - Girar devagar

                    | Cidade | Pessoas | Voltas |
                    | --- | --- | --- |
                    | Recife | 120 | 8 |
                    | Olinda | 85 | 5 |

                    Fim do relatório.
                    """, new UTF8Encoding(false));
                return true;
            case "txt":
                File.WriteAllText(path, $"{ControlText}\r\nvamos todos cirandar\r\n\r\nação, emoção, coração\r\nFim.\r\n", new UTF8Encoding(true));
                return true;
            case "rtf":
                File.WriteAllText(path, Rtf, Encoding.ASCII);
                return true;
            case "rtfd":
                Directory.CreateDirectory(path);
                File.WriteAllText(Path.Combine(path, "TXT.rtf"), Rtf, Encoding.ASCII);
                return true;
            case "html":
                File.WriteAllText(path, $"""
                    <!DOCTYPE html>
                    <html lang="pt-BR"><head><meta charset="utf-8"><title>Ciranda</title></head>
                    <body>
                    <h1>Relatório da Ciranda</h1>
                    <p>{ControlText}, vamos todos cirandar. Acentuação: ação, emoção, coração.</p>
                    <ul><li>Formar a roda</li><li>Dar as mãos</li></ul>
                    <table><tr><th>Cidade</th><th>Pessoas</th></tr><tr><td>Recife</td><td>120</td></tr></table>
                    </body></html>
                    """, new UTF8Encoding(false));
                return true;
            case "pptx":
                WritePptx(path);
                return true;
            case "ppt":
                return ViaPowerPoint(For("pptx")!, path, 1);
            case "odp":
                return ViaPowerPoint(For("pptx")!, path, 35);
            case "xlsx":
                WriteXlsx(path);
                return true;
            case "xls":
                return ViaExcel(For("xlsx")!, path, 56);
            case "ods":
                return ViaExcel(For("xlsx")!, path, 60);
            case "csv":
                File.WriteAllText(path, $"nome;valor;data\r\n{ControlText};1,5;24/06/2024\r\nOlinda;85;25/06/2024\r\n", new UTF8Encoding(true));
                return true;
            case "tsv":
                File.WriteAllText(path, $"nome\tvalor\r\n{ControlText}\t1.5\r\nOlinda\t85\r\n", new UTF8Encoding(false));
                return true;
            case "epub":
                Documents.Value.Pandoc.ConvertAsync(For("md")!, "md", path, "epub", null, "Ciranda", CancellationToken.None).GetAwaiter().GetResult();
                return true;
            default:
                return false;
        }
    }

    private const string Rtf = @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fswiss Arial;}}\f0\fs24{\b Relat\'f3rio da Ciranda}\par Ciranda cirandinha, vamos todos cirandar.\par A\'e7\'e3o, emo\'e7\'e3o, cora\'e7\'e3o.\par }";

    /// <summary>Two pages: heading, paragraphs, a bullet list and an aligned table (PdfPig must find it).</summary>
    private static void WriteTextPdf(string path)
    {
        GlobalFontSettings.UseWindowsFontsUnderWindows = true;
        using var document = new PdfDocument();
        document.Info.Title = "Relatório da Ciranda";
        var title = new XFont("Arial", 22, XFontStyleEx.Bold);
        var h2 = new XFont("Arial", 15, XFontStyleEx.Bold);
        var body = new XFont("Arial", 11, XFontStyleEx.Regular);
        var page = document.AddPage();
        using (var g = XGraphics.FromPdfPage(page))
        {
            double y = 72;
            g.DrawString("Relatório da Ciranda", title, XBrushes.Black, 72, y);
            y += 36;
            g.DrawString($"{ControlText}, vamos todos cirandar.", body, XBrushes.Black, 72, y);
            y += 16;
            g.DrawString("Este parágrafo tem acentuação: ação, emoção, coração.", body, XBrushes.Black, 72, y);
            y += 32;
            g.DrawString("Lista de passos", h2, XBrushes.Black, 72, y);
            foreach (var item in new[] { "Formar a roda", "Dar as mãos", "Girar devagar" })
            {
                y += 18;
                g.DrawString("• " + item, body, XBrushes.Black, 84, y);
            }

            y += 36;
            g.DrawString("Tabela", h2, XBrushes.Black, 72, y);
            string[][] rows = [["Cidade", "Pessoas", "Voltas"], ["Recife", "120", "8"], ["Olinda", "85", "5"], ["Itamaracá", "40", "3"]];
            foreach (var row in rows)
            {
                y += 20;
                for (int c = 0; c < row.Length; c++)
                {
                    g.DrawString(row[c], body, XBrushes.Black, 72 + (c * 150), y);
                }
            }
        }

        var second = document.AddPage();
        using (var g = XGraphics.FromPdfPage(second))
        {
            g.DrawString("Segunda página", h2, XBrushes.Black, 72, 72);
            g.DrawString("Fim do relatório.", body, XBrushes.Black, 72, 100);
        }

        using var stream = File.Create(path);
        document.Save(stream);
    }

    /// <summary>A page that is only a picture of text (no text layer) — exercises OCR.</summary>
    private static void WriteScannedPdf(string path)
    {
        string png = Path.Combine(Root, ".scan.png");
        using (var image = new MagickImage(MagickColors.White, 1240, 1754))
        {
            new Drawables().FontPointSize(64).Font("Arial").FillColor(MagickColors.Black)
                .Text(120, 260, "Ciranda cirandinha")
                .Text(120, 380, "vamos todos cirandar")
                .Draw(image);
            image.Density = new Density(150);
            using var s = File.Create(png);
            image.Write(s, MagickFormat.Png);
        }

        ImagePdf.Write([png], path, new QualitySettings(), _ => { }, CancellationToken.None);
        File.Delete(png);
    }

    private static void WritePptx(string path)
    {
        var slides = new List<SlidePage>();
        foreach (var text in new[] { "Ciranda cirandinha", "Segundo slide" })
        {
            using var image = new MagickImage(new MagickColor("#3DCCC7"), 960, 540);
            new Drawables().FontPointSize(48).Font("Arial").FillColor(MagickColors.White).Text(80, 280, text).Draw(image);
            using var ms = new MemoryStream();
            image.Write(ms, MagickFormat.Jpeg);
            slides.Add(new SlidePage(ms.ToArray(), 960, 540, [new PageLine(text, 80, 230, 600, 60, 48, true)]));
        }

        using var stream = File.Create(path);
        PptxWriter.Write(stream, slides, "Ciranda");
    }

    private static void WriteXlsx(string path)
    {
        using var book = new XLWorkbook();
        var sales = book.Worksheets.Add("Vendas");
        sales.Cell(1, 1).Value = ControlText;
        sales.Cell(1, 2).Value = "Valor";
        sales.Cell(1, 3).Value = "Data";
        sales.Cell(2, 1).Value = "Recife";
        sales.Cell(2, 2).Value = 1.5;
        sales.Cell(2, 3).Value = new DateTime(2024, 6, 24);
        sales.Cell(3, 1).Value = "Olinda";
        sales.Cell(3, 2).Value = 85;
        sales.Cell(3, 3).Value = new DateTime(2024, 6, 25);
        var notes = book.Worksheets.Add("Notas");
        notes.Cell(1, 1).Value = "Notas da roda";
        notes.Cell(2, 1).Value = "ação, emoção";
        book.SaveAs(path);
    }

    private static bool ViaWord(string source, string path, string target)
    {
        if (!Locator.IsAvailable(Core.Catalog.EngineId.Word))
        {
            return false;
        }

        int format = target == "doc" ? 0 : throw new NotSupportedException(target);
        new Office().RunAsync(Office.App.Word, word =>
        {
            dynamic doc = word.Documents.Open(FileName: source, ReadOnly: true, AddToRecentFiles: false, Visible: false);
            doc.SaveAs2(FileName: path, FileFormat: format, AddToRecentFiles: false);
            doc.Close(SaveChanges: 0);
        }, TimeSpan.FromMinutes(3), source, CancellationToken.None).GetAwaiter().GetResult();
        return File.Exists(path);
    }

    private static bool ViaPowerPoint(string source, string path, int format)
    {
        if (!Locator.IsAvailable(Core.Catalog.EngineId.PowerPoint))
        {
            return false;
        }

        new Office().RunAsync(Office.App.PowerPoint, ppt =>
        {
            dynamic pres = ppt.Presentations.Open(FileName: source, ReadOnly: -1, Untitled: 0, WithWindow: 0);
            pres.SaveAs(path, format);
            pres.Close();
        }, TimeSpan.FromMinutes(3), source, CancellationToken.None).GetAwaiter().GetResult();
        return File.Exists(path);
    }

    private static bool ViaExcel(string source, string path, int format)
    {
        if (!Locator.IsAvailable(Core.Catalog.EngineId.Excel))
        {
            return false;
        }

        new Office().RunAsync(Office.App.Excel, excel =>
        {
            dynamic book = excel.Workbooks.Open(Filename: source, ReadOnly: true);
            book.SaveAs(Filename: path, FileFormat: format);
            book.Close(SaveChanges: false);
        }, TimeSpan.FromMinutes(3), source, CancellationToken.None).GetAwaiter().GetResult();
        return File.Exists(path);
    }
}
