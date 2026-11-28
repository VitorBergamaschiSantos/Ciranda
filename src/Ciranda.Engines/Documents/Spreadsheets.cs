using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Output;
using Ciranda.Engines.Conversion;
using CsvHelper;
using CsvHelper.Configuration;
using ExcelDataReader;

namespace Ciranda.Engines.Documents;

/// <summary>A worksheet as rows of typed values (double, DateTime, bool, string or null).</summary>
public sealed record Sheet(string Name, List<List<object?>> Rows);

/// <summary>Reading and writing tabular data.</summary>
public static class Tabular
{
    static Tabular() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static List<Sheet> Load(string path, string formatId) => formatId switch
    {
        "xlsx" => LoadXlsx(path),
        "xls" => LoadXls(path),
        "csv" or "tsv" => [LoadDelimited(path, formatId)],
        _ => throw new NotSupportedException(formatId),
    };

    public static List<Sheet> LoadXlsx(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var book = new XLWorkbook(stream);
            var sheets = new List<Sheet>();
            foreach (var ws in book.Worksheets)
            {
                var rows = new List<List<object?>>();
                var used = ws.RangeUsed();
                if (used is not null)
                {
                    int lastColumn = used.LastColumn().ColumnNumber();
                    for (int r = 1; r <= used.LastRow().RowNumber(); r++)
                    {
                        var row = new List<object?>();
                        for (int c = 1; c <= lastColumn; c++)
                        {
                            var value = ws.Cell(r, c).Value;
                            row.Add(value.Type switch
                            {
                                XLDataType.Number => value.GetNumber(),
                                XLDataType.DateTime => value.GetDateTime(),
                                XLDataType.Boolean => value.GetBoolean(),
                                XLDataType.Text => value.GetText(),
                                XLDataType.TimeSpan => value.GetTimeSpan().ToString(),
                                _ => null,
                            });
                        }

                        rows.Add(row);
                    }
                }

                sheets.Add(new Sheet(ws.Name, rows));
            }

            return sheets;
        }
        catch (Exception ex) when (ex is not CirandaException and not OperationCanceledException)
        {
            throw new CirandaException(L.Format("Error_Corrupt", Path.GetFileName(path), "XLSX"), ex.Message, path, ex);
        }
    }

    public static List<Sheet> LoadXls(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = ExcelReaderFactory.CreateReader(stream);
            var sheets = new List<Sheet>();
            do
            {
                var rows = new List<List<object?>>();
                while (reader.Read())
                {
                    var row = new List<object?>(reader.FieldCount);
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        row.Add(reader.GetValue(i) switch
                        {
                            null or DBNull => null,
                            double d => d,
                            int n => (double)n,
                            DateTime dt => dt,
                            bool b => b,
                            var other => Convert.ToString(other, CultureInfo.InvariantCulture),
                        });
                    }

                    rows.Add(row);
                }

                TrimTrailing(rows);
                sheets.Add(new Sheet(reader.Name, rows));
            }
            while (reader.NextResult());
            return sheets;
        }
        catch (Exception ex) when (ex is not CirandaException and not OperationCanceledException)
        {
            throw new CirandaException(L.Format("Error_Corrupt", Path.GetFileName(path), "XLS"), ex.Message, path, ex);
        }
    }

    /// <summary>CSV/TSV with automatic encoding (BOM, UTF-8, else Windows-1252) and delimiter detection.</summary>
    public static Sheet LoadDelimited(string path, string formatId)
    {
        string text = Subtitles.SubtitleFormat.ReadText(path);
        string delimiter = formatId == "tsv" ? "\t" : DetectDelimiter(text);
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            Delimiter = delimiter,
            HasHeaderRecord = false,
            BadDataFound = null,
            MissingFieldFound = null,
            DetectColumnCountChanges = false,
            TrimOptions = TrimOptions.None,
        };
        using var reader = new StringReader(text);
        using var csv = new CsvParser(reader, config);
        var rows = new List<List<object?>>();
        while (csv.Read())
        {
            rows.Add(csv.Record!.Select(f => (object?)f).ToList());
        }

        return new Sheet(FileClassifier.BaseName(path), rows);
    }

    public static string DetectDelimiter(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(20).ToList();
        string best = ",";
        double bestScore = 0;
        foreach (var candidate in new[] { ";", ",", "\t", "|" })
        {
            var counts = lines.Select(l => l.Split(candidate[0]).Length - 1).ToList();
            if (counts.Count == 0 || counts[0] == 0)
            {
                continue;
            }

            // Prefer delimiters that appear the same number of times on every line.
            double consistency = counts.Count(c => c == counts[0]) / (double)counts.Count;
            double score = counts[0] * consistency;
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        return best;
    }

    public static void WriteXlsx(IReadOnlyList<Sheet> sheets, Stream output)
    {
        using var book = new XLWorkbook();
        foreach (var sheet in sheets)
        {
            var ws = book.Worksheets.Add(SafeSheetName(sheet.Name, book));
            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                for (int c = 0; c < sheet.Rows[r].Count; c++)
                {
                    var cell = ws.Cell(r + 1, c + 1);
                    switch (sheet.Rows[r][c])
                    {
                        case double d:
                            cell.Value = d;
                            break;
                        case DateTime dt:
                            cell.Value = dt;
                            break;
                        case bool b:
                            cell.Value = b;
                            break;
                        case string s when XlsxWriter.TryNumber(s, out double n) && !s.StartsWith('0') || s == "0":
                            cell.Value = XlsxWriter.TryNumber(s, out double parsed) ? parsed : s;
                            break;
                        case string s:
                            cell.Value = s;
                            break;
                    }
                }
            }

            if (sheet.Rows.Count > 0)
            {
                ws.Columns().AdjustToContents(1, Math.Min(sheet.Rows.Count, 200));
            }
        }

        if (sheets.Count == 0)
        {
            book.Worksheets.Add("Planilha1");
        }

        book.SaveAs(output);
    }

    /// <summary>
    /// UTF-8 with BOM so Excel detects the encoding. CSV uses the regional list separator (";" in pt-BR, ","
    /// in en-US) and regional numbers, which is what Excel expects when the file is double-clicked.
    /// </summary>
    public static void WriteDelimited(Sheet sheet, string path, string formatId, CultureInfo culture)
    {
        string delimiter = formatId == "tsv" ? "\t" : culture.TextInfo.ListSeparator;
        if (string.IsNullOrEmpty(delimiter))
        {
            delimiter = ",";
        }

        var config = new CsvConfiguration(culture) { Delimiter = delimiter, HasHeaderRecord = false };
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        using var csv = new CsvWriter(writer, config);
        foreach (var row in sheet.Rows)
        {
            foreach (var value in row)
            {
                csv.WriteField(value switch
                {
                    null => string.Empty,
                    double d => d.ToString(culture),
                    DateTime dt => dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("d", culture) : dt.ToString("g", culture),
                    bool b => b ? "TRUE" : "FALSE",
                    var other => Convert.ToString(other, culture) ?? string.Empty,
                });
            }

            csv.NextRecord();
        }
    }

    public static string ToHtml(IReadOnlyList<Sheet> sheets, string title)
    {
        var sb = new StringBuilder();
        foreach (var sheet in sheets)
        {
            if (sheets.Count > 1)
            {
                sb.Append("<h2>").Append(TextWriters.E(sheet.Name)).Append("</h2>\n");
            }

            sb.Append("<table>\n");
            foreach (var row in sheet.Rows)
            {
                sb.Append("<tr>");
                foreach (var value in row)
                {
                    string text = value switch
                    {
                        null => string.Empty,
                        double d => d.ToString(CultureInfo.CurrentCulture),
                        DateTime dt => dt.ToString("g", CultureInfo.CurrentCulture),
                        _ => Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty,
                    };
                    sb.Append(value is double ? "<td style=\"text-align:right\">" : "<td>").Append(TextWriters.E(text)).Append("</td>");
                }

                sb.Append("</tr>\n");
            }

            sb.Append("</table>\n");
        }

        return DocumentServices.HtmlPage(title, sb.ToString()).Replace("max-width: 46em;", "max-width: none;", StringComparison.Ordinal);
    }

    private static void TrimTrailing(List<List<object?>> rows)
    {
        while (rows.Count > 0 && rows[^1].All(v => v is null || (v is string s && s.Length == 0)))
        {
            rows.RemoveAt(rows.Count - 1);
        }

        if (rows.Count == 0)
        {
            return;
        }

        int width = rows.Max(r => r.FindLastIndex(v => v is not null && !(v is string s && s.Length == 0)) + 1);
        foreach (var row in rows)
        {
            if (row.Count > width)
            {
                row.RemoveRange(width, row.Count - width);
            }
        }
    }

    private static string SafeSheetName(string name, XLWorkbook book)
    {
        var invalid = new[] { ':', '\\', '/', '?', '*', '[', ']' };
        string safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim('\'');
        safe = string.IsNullOrWhiteSpace(safe) ? "Planilha" : safe[..Math.Min(31, safe.Length)];
        string candidate = safe;
        for (int i = 2; book.Worksheets.Contains(candidate); i++)
        {
            string suffix = $" ({i})";
            candidate = safe[..Math.Min(31 - suffix.Length, safe.Length)] + suffix;
        }

        return candidate;
    }
}

/// <summary>Spreadsheets (XLSX, XLS, ODS, CSV, TSV) → XLSX, ODS, CSV, TSV, PDF.</summary>
public sealed class SpreadsheetConverter : IConverter
{
    private readonly DocumentServices _services;

    public SpreadsheetConverter(DocumentServices services) => _services = services;

    public bool Supports(Category category, string routeName) => category == Category.Spreadsheet;

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionContext context, CancellationToken ct)
    {
        using var work = new WorkDir();
        string from = context.FromFormat;
        string to = context.ToFormat;
        string route = context.Route.Name;
        context.Report(0.05, null);

        if (route is "excel" or "libreoffice")
        {
            // Office engines read xlsx/xls/ods natively; delimited text goes through our parser first (encoding + separator).
            string source = from is "csv" or "tsv" ? StageAsXlsx(context.InputPath, from, work) : work.Stage(context.InputPath, FormatCatalog.GetFormat(from).PrimaryExtension);
            if (to is "pdf" or "ods" or "xlsx")
            {
                string produced = await OfficeConvertAsync(route, source, to, work, ct).ConfigureAwait(false);
                if (to == "xlsx")
                {
                    OpenXmlFixups.FixSpreadsheet(produced);
                }

                return [Commit(produced, context, to)];
            }

            // ods → csv/tsv: Office makes an xlsx, then our writer handles sheets, separator and encoding.
            string xlsx = await OfficeConvertAsync(route, source, "xlsx", work, ct).ConfigureAwait(false);
            return WriteDelimited(Tabular.LoadXlsx(xlsx), context);
        }

        var sheets = Tabular.Load(context.InputPath, from);
        context.Report(0.5, null);
        switch (to)
        {
            case "xlsx":
            {
                using var output = context.Output.NewFile(context.BaseName, "xlsx");
                await using (var stream = File.Create(output.TempPath))
                {
                    Tabular.WriteXlsx(sheets, stream);
                }

                return [output.Commit()];
            }

            case "csv":
            case "tsv":
                return WriteDelimited(sheets, context);
            case "pdf":
            {
                string html = work.File("sheet.html");
                await File.WriteAllTextAsync(html, Tabular.ToHtml(sheets, context.BaseName), Encoding.UTF8, ct).ConfigureAwait(false);
                string pdf = work.File("sheet.pdf");
                await _services.HtmlToPdfAsync(html, pdf, ct).ConfigureAwait(false);
                return [Commit(pdf, context, "pdf")];
            }

            default:
                throw new NotSupportedException($"Spreadsheet route {route} → {to}.");
        }
    }

    private async Task<string> OfficeConvertAsync(string route, string source, string target, WorkDir work, CancellationToken ct)
    {
        if (route == "excel")
        {
            string produced = work.File("out." + target);
            await _services.Office.ExcelSaveAsAsync(source, produced, target, ct).ConfigureAwait(false);
            return produced;
        }

        return await _services.LibreOffice.ConvertAsync(source, target, Directory.CreateDirectory(Path.Combine(work.Path, "lo-" + target)).FullName, ct).ConfigureAwait(false);
    }

    private static string StageAsXlsx(string input, string from, WorkDir work)
    {
        string xlsx = work.File("in.xlsx");
        using var stream = File.Create(xlsx);
        Tabular.WriteXlsx(Tabular.Load(input, from), stream);
        return xlsx;
    }

    /// <summary>One sheet → one file; several sheets → a folder "base (abas)" with one file per sheet.</summary>
    private static IReadOnlyList<string> WriteDelimited(IReadOnlyList<Sheet> sheets, ConversionContext context)
    {
        string extension = context.TargetExtension;
        var culture = CultureInfo.CurrentCulture;
        var nonEmpty = sheets.Where(s => s.Rows.Count > 0).ToList();
        if (nonEmpty.Count == 0)
        {
            nonEmpty = sheets.Take(1).ToList();
        }

        if (nonEmpty.Count == 1)
        {
            using var output = context.Output.NewFile(context.BaseName, extension);
            Tabular.WriteDelimited(nonEmpty[0], output.TempPath, context.ToFormat, culture);
            return [output.Commit()];
        }

        using var folder = context.Output.NewDirectory(OutputNamer.WithSuffix(context.BaseName, L.Get("Folder_sheets")));
        foreach (var sheet in nonEmpty)
        {
            string name = OutputNamer.ResolveFile(folder.TempPath, OutputNamer.SanitizeFileName(sheet.Name), extension);
            Tabular.WriteDelimited(sheet, name, context.ToFormat, culture);
        }

        return [folder.Commit()];
    }

    private static string Commit(string produced, ConversionContext context, string extension)
    {
        using var output = context.Output.NewFile(context.BaseName, extension);
        File.Copy(produced, output.TempPath, overwrite: true);
        return output.Commit();
    }
}

/// <summary>Repairs schema violations that Office itself writes, so every XLSX we hand out validates.</summary>
public static class OpenXmlFixups
{
    /// <summary>Excel writes pageSetup copies="0" when it imports ODS; the schema requires ≥ 1.</summary>
    public static void FixSpreadsheet(string path)
    {
        using var document = DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(path, true);
        foreach (var sheet in document.WorkbookPart?.WorksheetParts ?? [])
        {
            bool changed = false;
            foreach (var setup in sheet.Worksheet?.Descendants<DocumentFormat.OpenXml.Spreadsheet.PageSetup>() ?? [])
            {
                // Attributes with a schema minimum of 1 that Excel sometimes writes as 0: drop them (defaults apply).
                if (setup.Copies?.Value == 0)
                {
                    setup.Copies = null;
                    changed = true;
                }

                if (setup.HorizontalDpi?.Value == 0)
                {
                    setup.HorizontalDpi = null;
                    changed = true;
                }

                if (setup.VerticalDpi?.Value == 0)
                {
                    setup.VerticalDpi = null;
                    changed = true;
                }

                if (setup.PaperSize?.Value == 0)
                {
                    setup.PaperSize = null;
                    changed = true;
                }

                if (setup.Scale is { } scale && (scale.Value < 10 || scale.Value > 400))
                {
                    setup.Scale = null;
                    changed = true;
                }
            }

            if (changed)
            {
                sheet.Worksheet!.Save();
            }
        }
    }
}
