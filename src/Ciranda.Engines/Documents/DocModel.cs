namespace Ciranda.Engines.Documents;

/// <summary>A structural block recovered from a PDF (or any source) for the DOCX/MD/TXT/EPUB/HTML writers.</summary>
public abstract record DocBlock;

public sealed record HeadingBlock(int Level, string Text) : DocBlock;

public sealed record ParagraphBlock(string Text) : DocBlock;

public sealed record ListItemBlock(string Text, bool Ordered) : DocBlock;

/// <summary>A table; the first row is treated as the header by writers that have one.</summary>
public sealed record TableBlock(IReadOnlyList<IReadOnlyList<string>> Rows) : DocBlock;

public sealed record PageBreakBlock : DocBlock;

/// <summary>One positioned text line on a page (PDF points, origin top-left).</summary>
public sealed record PageLine(string Text, double Left, double Top, double Width, double Height, double FontSize, bool Bold);

/// <summary>What one PDF page contains.</summary>
public sealed record PageContent(int Number, double Width, double Height, IReadOnlyList<PageLine> Lines, IReadOnlyList<TableBlock> Tables, bool FromOcr);

/// <summary>The recovered structure of a document.</summary>
public sealed class DocModel
{
    public string Title { get; set; } = string.Empty;

    public List<DocBlock> Blocks { get; } = [];

    public List<PageContent> Pages { get; } = [];

    /// <summary>True when at least one page had no text layer and was read with OCR.</summary>
    public bool UsedOcr => Pages.Any(p => p.FromOcr);

    public IEnumerable<TableBlock> Tables => Blocks.OfType<TableBlock>();
}
