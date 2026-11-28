using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Output;
using Ciranda.Engines.Conversion;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Ciranda.Engines.Tools;

/// <summary>PDF Split: every page becomes its own PDF inside a new folder "base (páginas)".</summary>
public sealed class PdfSplitTool : IToolRunner
{
    public bool Supports(Category category, string toolId) => category == Category.Pdf && toolId == FormatCatalog.ToolIds.Split;

    public Task<JobResult> RunAsync(ToolRequest request, CancellationToken ct) => Task.Run(() =>
    {
        var outputs = new List<string>();
        foreach (var input in request.Inputs)
        {
            using var source = PdfOpen.ForImport(input);
            string baseName = FileClassifier.BaseName(input);
            using var folder = request.PlanFor(input).NewDirectory(OutputNamer.WithSuffix(baseName, L.Get("Folder_pages")));
            int count = source.PageCount;
            string digits = count >= 100 ? "000" : count >= 10 ? "00" : "0";
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                using var single = new PdfDocument();
                single.Info.Title = $"{source.Info.Title} ({i + 1})".Trim();
                single.AddPage(source.Pages[i]);
                string name = OutputNamer.WithSuffix(baseName, L.Format("Suffix_page", (i + 1).ToString(digits, System.Globalization.CultureInfo.InvariantCulture)));
                using var stream = File.Create(Path.Combine(folder.TempPath, name + ".pdf"));
                single.Save(stream);
                request.Report((i + 1.0) / count, null);
            }

            outputs.Add(folder.Commit());
        }

        return new JobResult(outputs);
    }, ct);
}

/// <summary>Opening PDFs with PDFsharp with human errors for corrupt and protected files.</summary>
public static class PdfOpen
{
    public static PdfDocument ForImport(string path) => Open(path, PdfDocumentOpenMode.Import);

    public static PdfDocument ForModify(string path) => Open(path, PdfDocumentOpenMode.Modify);

    private static PdfDocument Open(string path, PdfDocumentOpenMode mode)
    {
        try
        {
            using var stream = new MemoryStream(File.ReadAllBytes(path));
            return PdfReader.Open(stream, mode);
        }
        catch (PdfReaderException ex) when (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            throw new CirandaException(L.Format("Error_Password", Path.GetFileName(path)), ex.Message, path, ex);
        }
        catch (Exception ex) when (ex is not CirandaException and not OperationCanceledException)
        {
            throw new CirandaException(L.Format("Error_Corrupt", Path.GetFileName(path), "PDF"), ex.Message, path, ex);
        }
    }
}
