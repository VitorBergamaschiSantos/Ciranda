using System.Globalization;
using System.Net;
using System.Text;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace Ciranda.Engines.Documents;

/// <summary>DOCX from a <see cref="DocModel"/>: real Heading styles, bullet/number lists and tables (all editable).</summary>
public static class DocxWriter
{
    private const int BulletNumbering = 1;
    private const int OrderedNumbering = 2;

    public static void Write(DocModel model, Stream output, string language = "pt-BR")
    {
        using var document = WordprocessingDocument.Create(output, DocumentFormat.OpenXml.WordprocessingDocumentType.Document);
        document.PackageProperties.Title = model.Title;
        document.PackageProperties.Creator = "Ciranda";
        var main = document.AddMainDocumentPart();
        var styles = main.AddNewPart<StyleDefinitionsPart>();
        styles.Styles = Styles(language);
        var numbering = main.AddNewPart<NumberingDefinitionsPart>();
        numbering.Numbering = Numbering();

        var body = new Body();
        int orderedRestart = 0;
        DocBlock? previous = null;
        foreach (var block in model.Blocks)
        {
            switch (block)
            {
                case HeadingBlock h:
                    body.Append(Para(h.Text, $"Heading{Math.Clamp(h.Level, 1, 3)}"));
                    break;
                case ParagraphBlock p:
                    body.Append(Para(p.Text, null));
                    break;
                case ListItemBlock li:
                    if (li.Ordered && previous is not ListItemBlock { Ordered: true })
                    {
                        orderedRestart++;
                        numbering.Numbering.Append(new NumberingInstance(
                            new AbstractNumId { Val = OrderedNumbering },
                            new LevelOverride(new StartOverrideNumberingValue { Val = 1 }) { LevelIndex = 0 }) { NumberID = 100 + orderedRestart });
                    }

                    var item = Para(li.Text, "ListParagraph");
                    item.ParagraphProperties!.Append(new NumberingProperties(
                        new NumberingLevelReference { Val = 0 },
                        new NumberingId { Val = li.Ordered ? 100 + orderedRestart : BulletNumbering }));
                    body.Append(item);
                    break;
                case TableBlock t:
                    body.Append(Table(t));
                    body.Append(new Paragraph());
                    break;
                case PageBreakBlock:
                    body.Append(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
                    break;
            }

            previous = block;
        }

        body.Append(new SectionProperties(
            new PageSize { Width = 11906U, Height = 16838U },
            new PageMargin { Top = 1417, Right = 1417U, Bottom = 1417, Left = 1417U, Header = 708U, Footer = 708U, Gutter = 0U }));
        main.Document = new Document(body);
        main.Document.Save();
    }

    private static Paragraph Para(string text, string? style)
    {
        var properties = new ParagraphProperties();
        if (style is not null)
        {
            properties.Append(new ParagraphStyleId { Val = style });
        }

        return new Paragraph(properties, new Run(new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
    }

    private static Table Table(TableBlock table)
    {
        int columns = table.Rows.Max(r => r.Count);
        var result = new Table(new TableProperties(
            new TableStyle { Val = "TableGrid" },
            new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
            new TableLook { Val = "04A0", FirstRow = true }));
        var grid = new TableGrid();
        for (int c = 0; c < columns; c++)
        {
            grid.Append(new GridColumn { Width = (9000 / columns).ToString(CultureInfo.InvariantCulture) });
        }

        result.Append(grid);
        for (int r = 0; r < table.Rows.Count; r++)
        {
            var row = new TableRow();
            if (r == 0)
            {
                row.Append(new TableRowProperties(new TableHeader()));
            }

            for (int c = 0; c < columns; c++)
            {
                string text = c < table.Rows[r].Count ? table.Rows[r][c] : string.Empty;
                var run = new Run(new Text(text) { Space = SpaceProcessingModeValues.Preserve });
                if (r == 0)
                {
                    run.PrependChild(new RunProperties(new Bold()));
                }

                row.Append(new TableCell(
                    new TableCellProperties(new TableCellWidth { Width = (5000 / columns).ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Pct }),
                    new Paragraph(run)));
            }

            result.Append(row);
        }

        return result;
    }

    private static Styles Styles(string language)
    {
        var styles = new Styles(
            new DocDefaults(
                new RunPropertiesDefault(new RunPropertiesBaseStyle(
                    new RunFonts { Ascii = "Calibri", HighAnsi = "Calibri", ComplexScript = "Calibri", EastAsia = "Calibri" },
                    new FontSize { Val = "22" },
                    new Languages { Val = language })),
                new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(new SpacingBetweenLines { After = "160", Line = "259", LineRule = LineSpacingRuleValues.Auto }))));
        styles.Append(new Style(new StyleName { Val = "Normal" }, new PrimaryStyle()) { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true });
        foreach (var (level, size) in new[] { (1, "32"), (2, "28"), (3, "24") })
        {
            styles.Append(new Style(
                new StyleName { Val = $"heading {level}" },
                new BasedOn { Val = "Normal" },
                new NextParagraphStyle { Val = "Normal" },
                new PrimaryStyle(),
                new StyleParagraphProperties(new KeepNext(), new SpacingBetweenLines { Before = level == 1 ? "360" : "240", After = "120" }, new OutlineLevel { Val = level - 1 }),
                new StyleRunProperties(new Bold(), new Color { Val = "1F3864" }, new FontSize { Val = size }))
            { Type = StyleValues.Paragraph, StyleId = $"Heading{level}" });
        }

        styles.Append(new Style(
            new StyleName { Val = "List Paragraph" },
            new BasedOn { Val = "Normal" },
            new StyleParagraphProperties(new Indentation { Left = "720" }, new ContextualSpacing()))
        { Type = StyleValues.Paragraph, StyleId = "ListParagraph" });
        styles.Append(new Style(
            new StyleName { Val = "Table Grid" },
            new StyleTableProperties(new TableBorders(
                new TopBorder { Val = BorderValues.Single, Size = 4U, Color = "A6A6A6" },
                new LeftBorder { Val = BorderValues.Single, Size = 4U, Color = "A6A6A6" },
                new BottomBorder { Val = BorderValues.Single, Size = 4U, Color = "A6A6A6" },
                new RightBorder { Val = BorderValues.Single, Size = 4U, Color = "A6A6A6" },
                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4U, Color = "A6A6A6" },
                new InsideVerticalBorder { Val = BorderValues.Single, Size = 4U, Color = "A6A6A6" })))
        { Type = StyleValues.Table, StyleId = "TableGrid" });
        return styles;
    }

    private static Numbering Numbering() => new(
        new AbstractNum(
            new Level(
                new StartNumberingValue { Val = 1 },
                new NumberingFormat { Val = NumberFormatValues.Bullet },
                new LevelText { Val = "•" },
                new LevelJustification { Val = LevelJustificationValues.Left },
                new PreviousParagraphProperties(new Indentation { Left = "720", Hanging = "360" }))
            { LevelIndex = 0 })
        { AbstractNumberId = BulletNumbering },
        new AbstractNum(
            new Level(
                new StartNumberingValue { Val = 1 },
                new NumberingFormat { Val = NumberFormatValues.Decimal },
                new LevelText { Val = "%1." },
                new LevelJustification { Val = LevelJustificationValues.Left },
                new PreviousParagraphProperties(new Indentation { Left = "720", Hanging = "360" }))
            { LevelIndex = 0 })
        { AbstractNumberId = OrderedNumbering },
        new NumberingInstance(new AbstractNumId { Val = BulletNumbering }) { NumberID = BulletNumbering });
}

/// <summary>Markdown, plain text and HTML renderings of a <see cref="DocModel"/>.</summary>
public static class TextWriters
{
    public static string Markdown(DocModel model)
    {
        var sb = new StringBuilder();
        int number = 0;
        DocBlock? previous = null;
        foreach (var block in model.Blocks)
        {
            if (block is not ListItemBlock && previous is ListItemBlock)
            {
                sb.Append('\n');
            }

            switch (block)
            {
                case HeadingBlock h:
                    sb.Append(new string('#', Math.Clamp(h.Level, 1, 6))).Append(' ').Append(EscapeInline(h.Text)).Append("\n\n");
                    break;
                case ParagraphBlock p:
                    sb.Append(EscapeLineStart(EscapeInline(p.Text))).Append("\n\n");
                    break;
                case ListItemBlock li:
                    number = previous is ListItemBlock { Ordered: true } && li.Ordered ? number + 1 : 1;
                    sb.Append(li.Ordered ? $"{number}. " : "- ").Append(EscapeInline(li.Text)).Append('\n');
                    break;
                case TableBlock t:
                    int columns = t.Rows.Max(r => r.Count);
                    for (int r = 0; r < t.Rows.Count; r++)
                    {
                        sb.Append('|');
                        for (int c = 0; c < columns; c++)
                        {
                            string cell = c < t.Rows[r].Count ? t.Rows[r][c] : string.Empty;
                            sb.Append(' ').Append(cell.Replace("|", "\\|", StringComparison.Ordinal)).Append(" |");
                        }

                        sb.Append('\n');
                        if (r == 0)
                        {
                            sb.Append('|').Append(string.Concat(Enumerable.Repeat(" --- |", columns))).Append('\n');
                        }
                    }

                    sb.Append('\n');
                    break;
            }

            previous = block;
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    public static string PlainText(DocModel model)
    {
        var sb = new StringBuilder();
        foreach (var block in model.Blocks)
        {
            switch (block)
            {
                case HeadingBlock h:
                    sb.Append(h.Text).Append("\r\n\r\n");
                    break;
                case ParagraphBlock p:
                    sb.Append(p.Text).Append("\r\n\r\n");
                    break;
                case ListItemBlock li:
                    sb.Append("• ").Append(li.Text).Append("\r\n");
                    break;
                case TableBlock t:
                    foreach (var row in t.Rows)
                    {
                        sb.Append(string.Join('\t', row)).Append("\r\n");
                    }

                    sb.Append("\r\n");
                    break;
                case PageBreakBlock:
                    sb.Append('\f');
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>XHTML body content (no html/head), used by the EPUB and HTML writers.</summary>
    public static string HtmlBody(IEnumerable<DocBlock> blocks)
    {
        var sb = new StringBuilder();
        string? openList = null;
        void CloseList()
        {
            if (openList is not null)
            {
                sb.Append("</").Append(openList).Append(">\n");
                openList = null;
            }
        }

        foreach (var block in blocks)
        {
            if (block is ListItemBlock li)
            {
                string tag = li.Ordered ? "ol" : "ul";
                if (openList != tag)
                {
                    CloseList();
                    sb.Append('<').Append(tag).Append(">\n");
                    openList = tag;
                }

                sb.Append("  <li>").Append(E(li.Text)).Append("</li>\n");
                continue;
            }

            CloseList();
            switch (block)
            {
                case HeadingBlock h:
                    int level = Math.Clamp(h.Level, 1, 6);
                    sb.Append($"<h{level}>").Append(E(h.Text)).Append($"</h{level}>\n");
                    break;
                case ParagraphBlock p:
                    sb.Append("<p>").Append(E(p.Text)).Append("</p>\n");
                    break;
                case TableBlock t:
                    sb.Append("<table>\n");
                    for (int r = 0; r < t.Rows.Count; r++)
                    {
                        string cell = r == 0 ? "th" : "td";
                        sb.Append("  <tr>").Append(string.Concat(t.Rows[r].Select(c => $"<{cell}>{E(c)}</{cell}>"))).Append("</tr>\n");
                    }

                    sb.Append("</table>\n");
                    break;
            }
        }

        CloseList();
        return sb.ToString();
    }

    public static string E(string text) => WebUtility.HtmlEncode(text);

    private static string EscapeInline(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("*", "\\*", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal).Replace("`", "\\`", StringComparison.Ordinal);

    /// <summary>A paragraph starting with "#", "-", "1." etc. would be read as a heading or list.</summary>
    private static string EscapeLineStart(string text) =>
        text.Length > 0 && ("#>+-".Contains(text[0]) || (char.IsDigit(text[0]) && text.Contains(". ", StringComparison.Ordinal) && text.IndexOf(". ", StringComparison.Ordinal) < 4))
            ? "\\" + text
            : text;
}

/// <summary>One worksheet per detected table (ClosedXML). Without tables, one sheet with the text lines.</summary>
public static class XlsxWriter
{
    public static void Write(DocModel model, Stream output)
    {
        using var workbook = new XLWorkbook();
        var tables = model.Tables.ToList();
        if (tables.Count == 0)
        {
            var sheet = workbook.Worksheets.Add("Texto");
            int row = 1;
            foreach (var block in model.Blocks)
            {
                string? text = block switch
                {
                    HeadingBlock h => h.Text,
                    ParagraphBlock p => p.Text,
                    ListItemBlock li => li.Text,
                    _ => null,
                };
                if (text is not null)
                {
                    sheet.Cell(row++, 1).Value = text;
                }
            }

            sheet.Column(1).Width = 100;
        }

        for (int i = 0; i < tables.Count; i++)
        {
            var sheet = workbook.Worksheets.Add($"Tabela {i + 1}");
            var rows = tables[i].Rows;
            for (int r = 0; r < rows.Count; r++)
            {
                for (int c = 0; c < rows[r].Count; c++)
                {
                    var cell = sheet.Cell(r + 1, c + 1);
                    string text = rows[r][c];
                    if (r > 0 && TryNumber(text, out double number))
                    {
                        cell.Value = number;
                    }
                    else
                    {
                        cell.Value = text;
                    }
                }
            }

            sheet.Row(1).Style.Font.Bold = true;
            sheet.SheetView.FreezeRows(1);
            sheet.Columns().AdjustToContents(1, Math.Min(rows.Count, 200));
        }

        workbook.SaveAs(output);
    }

    /// <summary>Accepts "1.234,56" (pt-BR), "1,234.56" (en) and plain numbers.</summary>
    public static bool TryNumber(string text, out double value)
    {
        text = text.Trim().Replace("R$", string.Empty, StringComparison.Ordinal).Replace("%", string.Empty, StringComparison.Ordinal).Trim();
        if (text.Length == 0 || text.Any(char.IsLetter))
        {
            value = 0;
            return false;
        }

        int comma = text.LastIndexOf(',');
        int dot = text.LastIndexOf('.');
        var culture = comma > dot ? CultureInfo.GetCultureInfo("pt-BR") : CultureInfo.InvariantCulture;
        return double.TryParse(text, NumberStyles.Number, culture, out value);
    }
}
