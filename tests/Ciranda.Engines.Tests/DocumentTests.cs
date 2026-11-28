using System.IO.Compression;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Engines.Documents;
using Ciranda.Fixtures;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Ciranda.Engines.Tests;

public class DocumentTests
{
    private static string Copy(string format, TempDir dir, string name)
    {
        string target = dir.Combine(name);
        ConversionMatrixTests.CopyItem(SampleFiles.For(format) ?? SampleFiles.Variant(format)!, target);
        return target;
    }

    /// <summary>Without Word and LibreOffice, DOCX still converts through Pandoc (+ WebView2 for PDF/images).</summary>
    [SkippableTheory]
    [InlineData("pdf")]
    [InlineData("html")]
    [InlineData("txt")]
    [InlineData("md")]
    [InlineData("odt")]
    [InlineData("epub")]
    [InlineData("png")]
    public async Task Docx_converts_without_office(string target)
    {
        Skip.IfNot(Engines.Locator.IsAvailable(EngineId.Pandoc), "Pandoc missing");
        Skip.If(target is "pdf" or "png" && !Engines.Locator.IsAvailable(EngineId.WebView2), "WebView2 missing");
        using var dir = new TempDir();
        string input = Copy("docx", dir, "relatorio.docx");
        var noOffice = new FakeEngines(EngineId.Word, EngineId.LibreOffice);

        var job = await Engines.RunAsync(new JobRequest([input], new ConvertOperation(target)), noOffice);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        DocumentValidator.Validate(Category.Document, "docx", target, input, job.Result!.Outputs[0]);
    }

    [SkippableTheory]
    [InlineData("xlsx", "pdf")]
    [InlineData("csv", "pdf")]
    [InlineData("xls", "pdf")]
    public async Task Spreadsheets_print_to_pdf_without_office(string from, string to)
    {
        Skip.IfNot(Engines.Locator.IsAvailable(EngineId.WebView2), "WebView2 missing");
        Skip.If(SampleFiles.For(from) is null, $"No {from} sample on this machine (needs Excel to create it)");
        using var dir = new TempDir();
        string input = Copy(from, dir, "planilha." + from);

        var job = await Engines.RunAsync(new JobRequest([input], new ConvertOperation(to)), new FakeEngines(EngineId.Excel, EngineId.LibreOffice));

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(job.Result!.Outputs[0]);
        string.Join(' ', pdf.GetPages().Select(p => p.Text)).Should().Contain("irandinha");
    }

    [Fact]
    public async Task Csv_with_several_sheets_goes_to_a_folder_with_one_file_per_sheet()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string input = Copy("xlsx", dir, "dados.xlsx");

        var job = await Engines.ConvertAsync(input, "csv");

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        string folder = job.Result!.Outputs.Should().ContainSingle().Subject;
        Directory.Exists(folder).Should().BeTrue();
        Directory.GetFiles(folder).Select(Path.GetFileName).Should().BeEquivalentTo(["Vendas.csv", "Notas.csv"]);
    }

    [Fact]
    public void Delimiter_detection_handles_semicolons_commas_and_tabs()
    {
        Tabular.DetectDelimiter("a;b;c\n1;2;3\n").Should().Be(";");
        Tabular.DetectDelimiter("a,b,c\n1,2,3\n").Should().Be(",");
        Tabular.DetectDelimiter("a\tb\n1\t2\n").Should().Be("\t");
        Tabular.DetectDelimiter("nome;valor\n\"Silva, João\";1,5\n").Should().Be(";");
    }

    [Fact]
    public async Task Pdf_to_docx_rebuilds_headings_lists_and_tables()
    {
        using var dir = new TempDir();
        string input = Copy("pdf", dir, "relatorio.pdf");

        var job = await Engines.ConvertAsync(input, "docx");

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        job.Result!.Note.Should().NotBeNullOrEmpty("the user is told the layout may change");
        using var word = WordprocessingDocument.Open(job.Result.Outputs[0], false);
        var body = word.MainDocumentPart!.Document!.Body!;
        var headings = body.Elements<W.Paragraph>().Where(p => p.ParagraphProperties?.ParagraphStyleId?.Val?.Value?.StartsWith("Heading", StringComparison.Ordinal) == true).Select(p => p.InnerText).ToList();
        headings.Should().Contain(h => h.Contains("Relatório da Ciranda"));
        body.Elements<W.Paragraph>().Count(p => p.ParagraphProperties?.NumberingProperties is not null).Should().Be(3, "the three bullets become a list");
        var table = body.Elements<W.Table>().Should().ContainSingle().Subject;
        table.Elements<W.TableRow>().Should().HaveCount(4);
        table.Elements<W.TableRow>().First().InnerText.Should().Contain("Cidade").And.Contain("Pessoas");
    }

    [SkippableFact]
    public async Task Scanned_pdf_is_read_with_ocr()
    {
        Skip.IfNot(Engines.Locator.IsAvailable(EngineId.WindowsOcr), "No Windows OCR language installed");
        using var dir = new TempDir();
        string input = dir.Combine("digitalizado.pdf");
        File.Copy(SampleFiles.Variant("scanned.pdf")!, input);

        var job = await Engines.ConvertAsync(input, "txt");

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        File.ReadAllText(job.Result!.Outputs[0]).Should().Contain("cirandinha").And.Contain("cirandar");
        job.Result.Note.Should().Contain("OCR");
    }

    [Fact]
    public async Task Pdf_to_fixed_layout_epub_keeps_one_image_per_page()
    {
        using var dir = new TempDir();
        string input = Copy("pdf", dir, "livro.pdf");

        var job = await Engines.RunAsync(new JobRequest([input], new ConvertOperation("epub", new Dictionary<string, string> { ["epub-layout"] = "fixed" })));

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        using var zip = ZipFile.OpenRead(job.Result!.Outputs[0]);
        zip.Entries.Count(e => e.FullName.StartsWith("OEBPS/images/", StringComparison.Ordinal)).Should().Be(2);
        using var opf = new StreamReader(zip.GetEntry("OEBPS/content.opf")!.Open());
        opf.ReadToEnd().Should().Contain("pre-paginated");
    }

    [Fact]
    public async Task Pdf_to_png_with_several_pages_goes_to_a_folder_at_300_dpi()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string input = Copy("pdf", dir, "relatorio.pdf");

        var job = await Engines.ConvertAsync(input, "png");

        string folder = job.Result!.Outputs.Should().ContainSingle().Subject;
        folder.Should().Be(dir.Combine("relatorio (páginas)"));
        var pages = Directory.GetFiles(folder).OrderBy(f => f).ToList();
        pages.Select(Path.GetFileName).Should().Equal("relatorio (página 1).png", "relatorio (página 2).png");
        using var image = new ImageMagick.MagickImage(pages[0]);
        image.Width.Should().BeInRange(2470u, 2490u, "A4 at 300 DPI is 2480 px wide");
    }

    [Fact]
    public async Task Pages_without_a_preview_explains_why()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string input = dir.Combine("documento.pages");
        using (var zip = ZipFile.Open(input, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(zip.CreateEntry("Index/Document.iwa").Open());
            w.Write("x");
        }

        var job = await Engines.ConvertAsync(input, "pdf");

        job.State.Should().Be(JobState.Failed);
        job.Error!.UserMessage.Should().Be("Arquivos do Pages sem prévia embutida não são suportados.");
    }

    [Fact]
    public async Task Split_pdf_writes_one_pdf_per_page()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string input = Copy("pdf", dir, "contrato.pdf");

        var job = await Engines.RunAsync(new JobRequest([input], new ToolOperation(FormatCatalog.ToolIds.Split)));

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        string folder = job.Result!.Outputs[0];
        var files = Directory.GetFiles(folder).OrderBy(f => f).ToList();
        files.Select(Path.GetFileName).Should().Equal("contrato (página 1).pdf", "contrato (página 2).pdf");
        foreach (var file in files)
        {
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(file);
            pdf.NumberOfPages.Should().Be(1);
        }
    }

    [Fact]
    public async Task Split_reports_a_corrupt_pdf_by_name()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string input = dir.Combine("quebrado.pdf");
        File.WriteAllText(input, "%PDF-1.7\nisto não é um pdf");

        var job = await Engines.RunAsync(new JobRequest([input], new ToolOperation(FormatCatalog.ToolIds.Split)));

        job.State.Should().Be(JobState.Failed);
        job.Error!.UserMessage.Should().Contain("quebrado.pdf").And.Contain("corrompido");
        Directory.GetFileSystemEntries(dir.Path).Should().ContainSingle();
    }
}
