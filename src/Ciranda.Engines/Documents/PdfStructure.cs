using System.Text;
using System.Text.RegularExpressions;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace Ciranda.Engines.Documents;

/// <summary>
/// Recovers paragraphs, headings, lists and tables from a PDF with PdfPig:
/// words → Docstrum blocks in reading order → lines; headings by font size relative to the body text;
/// list items by bullet/number prefixes; tables by rows whose cells align in columns. Pages without a text
/// layer are read with OCR when an OCR delegate is given.
/// </summary>
public static partial class PdfStructure
{
    public delegate Task<IReadOnlyList<PageLine>> OcrPage(int pageNumber, double pageWidth, double pageHeight, CancellationToken ct);

    public static async Task<DocModel> ExtractAsync(string path, OcrPage? ocr, Action<double>? progress, CancellationToken ct)
    {
        using var document = OpenPdf(path);
        var pages = new List<PageContent>();
        int count = document.NumberOfPages;
        for (int n = 1; n <= count; n++)
        {
            ct.ThrowIfCancellationRequested();
            var page = document.GetPage(n);
            var content = ReadPage(page);
            if (content.Lines.Count == 0 && ocr is not null)
            {
                var lines = await ocr(n, page.Width, page.Height, ct).ConfigureAwait(false);
                content = content with { Lines = lines, FromOcr = lines.Count > 0 };
            }

            pages.Add(content);
            progress?.Invoke((double)n / count);
        }

        var model = new DocModel { Title = document.Information?.Title?.Trim() ?? string.Empty };
        model.Pages.AddRange(pages);
        Classify(model);
        return model;
    }

    public static PdfDocument OpenPdf(string path)
    {
        try
        {
            return PdfDocument.Open(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex.GetType().FullName?.Contains("Password", StringComparison.OrdinalIgnoreCase) == true)
        {
            throw new CirandaException(L.Format("Error_Password", Path.GetFileName(path)), ex.Message, path, ex);
        }
        catch (Exception ex) when (ex is not CirandaException and not OperationCanceledException)
        {
            throw new CirandaException(L.Format("Error_Corrupt", Path.GetFileName(path), "PDF"), ex.Message, path, ex);
        }
    }

    // ------------------------------------------------------------------ one page
    private static PageContent ReadPage(Page page)
    {
        var words = NearestNeighbourWordExtractor.Instance.GetWords(page.Letters)
            .Where(w => !string.IsNullOrWhiteSpace(w.Text))
            .ToList();
        if (words.Count == 0)
        {
            return new PageContent(page.Number, page.Width, page.Height, [], [], false);
        }

        // 1) Tables: rows of words sharing a baseline whose cells line up in columns.
        var rows = GroupRows(words);
        var (tables, tableWords) = DetectTables(rows);

        // 2) Everything else: Docstrum blocks in reading order.
        var flowWords = words.Where(w => !tableWords.Contains(w)).ToList();
        var lines = new List<PageLine>();
        if (flowWords.Count > 0)
        {
            var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(flowWords);
            var ordered = UnsupervisedReadingOrderDetector.Instance.Get(blocks);
            foreach (var block in ordered)
            {
                foreach (var line in block.TextLines)
                {
                    lines.Add(ToLine(line.Words, page.Height));
                }

                // Marker between blocks so paragraphs break where Docstrum split them.
                lines.Add(new PageLine(string.Empty, 0, 0, 0, 0, 0, false));
            }
        }

        return new PageContent(page.Number, page.Width, page.Height, lines, tables.Select(t => t.Table).ToList(), false);
    }

    private static PageLine ToLine(IReadOnlyList<Word> words, double pageHeight)
    {
        var letters = words.SelectMany(w => w.Letters).ToList();
        double size = letters.Count > 0 ? Median(letters.Select(l => l.PointSize).Where(s => s > 0)) : 10;
        bool bold = letters.Count > 0 && letters.Count(l => l.FontName?.Contains("Bold", StringComparison.OrdinalIgnoreCase) == true) > letters.Count / 2;
        double left = words.Min(w => w.BoundingBox.Left);
        double right = words.Max(w => w.BoundingBox.Right);
        double top = words.Max(w => w.BoundingBox.Top);
        double bottom = words.Min(w => w.BoundingBox.Bottom);
        string text = string.Join(' ', words.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text));
        return new PageLine(text, left, pageHeight - top, right - left, top - bottom, size, bold);
    }

    private static List<List<Word>> GroupRows(List<Word> words)
    {
        var rows = new List<List<Word>>();
        foreach (var word in words.OrderByDescending(w => w.BoundingBox.Bottom))
        {
            double tolerance = Math.Max(2, word.BoundingBox.Height * 0.45);
            var row = rows.FirstOrDefault(r => Math.Abs(r[0].BoundingBox.Bottom - word.BoundingBox.Bottom) <= tolerance);
            if (row is null)
            {
                rows.Add([word]);
            }
            else
            {
                row.Add(word);
            }
        }

        foreach (var row in rows)
        {
            row.Sort((a, b) => a.BoundingBox.Left.CompareTo(b.BoundingBox.Left));
        }

        return rows;
    }

    private sealed record Cell(string Text, double Left, double Right);

    /// <summary>Splits a row into cells at gaps wider than ~1.5 × the font size.</summary>
    private static List<Cell> Cells(List<Word> row)
    {
        var cells = new List<Cell>();
        var current = new List<Word>();
        foreach (var word in row)
        {
            if (current.Count > 0)
            {
                double gap = word.BoundingBox.Left - current[^1].BoundingBox.Right;
                double size = Math.Max(4, word.BoundingBox.Height);
                if (gap > Math.Max(10, size * 1.5))
                {
                    cells.Add(new Cell(string.Join(' ', current.Select(w => w.Text)), current[0].BoundingBox.Left, current[^1].BoundingBox.Right));
                    current = [];
                }
            }

            current.Add(word);
        }

        if (current.Count > 0)
        {
            cells.Add(new Cell(string.Join(' ', current.Select(w => w.Text)), current[0].BoundingBox.Left, current[^1].BoundingBox.Right));
        }

        return cells;
    }

    private static (List<(double Top, TableBlock Table)> Tables, HashSet<Word> Words) DetectTables(List<List<Word>> rows)
    {
        var tables = new List<(double, TableBlock)>();
        var used = new HashSet<Word>();
        var cells = rows.Select(Cells).ToList();
        int i = 0;
        while (i < rows.Count)
        {
            int j = i;
            while (j < rows.Count && cells[j].Count >= 2 && (j == i || Aligned(cells[j - 1], cells[j])))
            {
                j++;
            }

            if (j - i >= 2)
            {
                var tableRows = cells.Skip(i).Take(j - i).Select(r => (IReadOnlyList<string>)r.Select(c => c.Text).ToList()).ToList();
                tables.Add((rows[i][0].BoundingBox.Top, new TableBlock(Normalize(tableRows))));
                foreach (var row in rows.Skip(i).Take(j - i))
                {
                    used.UnionWith(row);
                }

                i = j;
            }
            else
            {
                i++;
            }
        }

        return (tables, used);
    }

    /// <summary>Two rows belong to the same table when they have the same number of cells and the cells start at the same x (±8 pt).</summary>
    private static bool Aligned(List<Cell> a, List<Cell> b) =>
        a.Count == b.Count && a.Zip(b).All(p => Math.Abs(p.First.Left - p.Second.Left) <= 8 || Math.Abs(p.First.Right - p.Second.Right) <= 8);

    private static List<IReadOnlyList<string>> Normalize(List<IReadOnlyList<string>> rows)
    {
        int width = rows.Max(r => r.Count);
        return rows.Select(r => (IReadOnlyList<string>)r.Concat(Enumerable.Repeat(string.Empty, width - r.Count)).ToList()).ToList();
    }

    // ------------------------------------------------------------------ document-level classification
    private static void Classify(DocModel model)
    {
        var all = model.Pages.SelectMany(p => p.Lines).Where(l => l.Text.Length > 0).ToList();
        double body = all.Count == 0 ? 11 : WeightedMedian(all);
        for (int p = 0; p < model.Pages.Count; p++)
        {
            var page = model.Pages[p];
            if (p > 0)
            {
                model.Blocks.Add(new PageBreakBlock());
            }

            foreach (var table in page.Tables)
            {
                model.Blocks.Add(table);
            }

            var paragraph = new StringBuilder();
            void Flush()
            {
                if (paragraph.Length > 0)
                {
                    model.Blocks.Add(new ParagraphBlock(paragraph.ToString().Trim()));
                    paragraph.Clear();
                }
            }

            foreach (var line in page.Lines)
            {
                if (line.Text.Length == 0)
                {
                    Flush();
                    continue;
                }

                string text = line.Text.Trim();
                int level = HeadingLevel(line, body);
                if (level > 0)
                {
                    Flush();
                    if (model.Blocks.LastOrDefault() is HeadingBlock previous && previous.Level == level)
                    {
                        model.Blocks[^1] = previous with { Text = previous.Text + " " + text };
                    }
                    else
                    {
                        model.Blocks.Add(new HeadingBlock(level, text));
                    }

                    continue;
                }

                var bullet = Bullet().Match(text);
                if (bullet.Success)
                {
                    Flush();
                    model.Blocks.Add(new ListItemBlock(text[bullet.Length..].Trim(), Ordered: char.IsDigit(text[0]) || char.IsLetter(text[0])));
                    continue;
                }

                if (paragraph.Length > 0 && paragraph[^1] == '-' && paragraph.Length > 1 && char.IsLetter(paragraph[^2]) && text.Length > 0 && char.IsLower(text[0]))
                {
                    paragraph.Length--; // re-join a hyphenated word
                    paragraph.Append(text);
                }
                else if (model.Blocks.LastOrDefault() is ListItemBlock item && paragraph.Length == 0 && line.Left > 0 && !char.IsUpper(text[0]))
                {
                    model.Blocks[^1] = item with { Text = item.Text + " " + text }; // wrapped list item
                }
                else
                {
                    if (paragraph.Length > 0)
                    {
                        paragraph.Append(' ');
                    }

                    paragraph.Append(text);
                }
            }

            Flush();
        }

        if (string.IsNullOrEmpty(model.Title) && model.Blocks.OfType<HeadingBlock>().FirstOrDefault() is { } first)
        {
            // Title not in the metadata: use the first heading.
            model.Title = first.Text;
        }
    }

    private static int HeadingLevel(PageLine line, double body)
    {
        if (line.Text.Length > 140)
        {
            return 0;
        }

        double ratio = line.FontSize / body;
        if (ratio >= 1.6)
        {
            return 1;
        }

        if (ratio >= 1.3)
        {
            return 2;
        }

        if (ratio >= 1.12 || (line.Bold && line.Text.Length < 80 && !line.Text.TrimEnd().EndsWith('.') && ratio >= 0.98))
        {
            return 3;
        }

        return 0;
    }

    private static double WeightedMedian(List<PageLine> lines)
    {
        var sizes = lines.SelectMany(l => Enumerable.Repeat(Math.Round(l.FontSize, 1), Math.Max(1, l.Text.Length))).OrderBy(s => s).ToList();
        return sizes[sizes.Count / 2];
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count == 0 ? 10 : sorted[sorted.Count / 2];
    }

    [GeneratedRegex(@"^([•◦▪‣●○■□\-–—*]|\d{1,3}[.)]|[a-z][.)])\s+")]
    private static partial Regex Bullet();
}
