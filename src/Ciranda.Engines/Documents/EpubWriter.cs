using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Ciranda.Engines.Documents;

/// <summary>
/// EPUB 3 writer. Reflowable books split chapters at level-1 headings; fixed-layout books carry one page
/// image per spine item (rendition:layout pre-paginated). The mimetype entry is first and stored.
/// </summary>
public static class EpubWriter
{
    private const string Css = """
        body { font-family: serif; line-height: 1.5; margin: 0 5%; }
        h1, h2, h3 { font-family: sans-serif; line-height: 1.2; }
        table { border-collapse: collapse; margin: 1em 0; }
        th, td { border: 1px solid #999; padding: 0.25em 0.5em; }
        img.page { width: 100%; height: auto; display: block; }
        """;

    public static void WriteReflowable(Stream output, DocModel model, string title, string language)
    {
        var chapters = new List<(string Title, string Body)>();
        var current = new List<DocBlock>();
        string currentTitle = title;
        foreach (var block in model.Blocks.Where(b => b is not PageBreakBlock))
        {
            if (block is HeadingBlock { Level: 1 } h && current.Count > 0)
            {
                chapters.Add((currentTitle, TextWriters.HtmlBody(current)));
                current = [];
                currentTitle = h.Text;
            }
            else if (block is HeadingBlock { Level: 1 } first && current.Count == 0)
            {
                currentTitle = first.Text;
            }

            current.Add(block);
        }

        if (current.Count > 0 || chapters.Count == 0)
        {
            chapters.Add((currentTitle, TextWriters.HtmlBody(current)));
        }

        using var zip = Begin(output);
        var items = new List<(string Id, string Href, string Media, string? Properties)>();
        for (int i = 0; i < chapters.Count; i++)
        {
            string href = $"chapter-{i + 1:000}.xhtml";
            Add(zip, $"OEBPS/{href}", Xhtml(chapters[i].Title, chapters[i].Body, language, fixedLayout: null));
            items.Add(($"c{i + 1}", href, "application/xhtml+xml", null));
        }

        Finish(zip, title, language, items, chapters.Select((c, i) => (c.Title, $"chapter-{i + 1:000}.xhtml")).ToList(), fixedLayout: false);
    }

    public static void WriteFixedLayout(Stream output, IReadOnlyList<(byte[] Jpeg, int Width, int Height)> pages, string title, string language)
    {
        using var zip = Begin(output);
        var items = new List<(string Id, string Href, string Media, string? Properties)>();
        var toc = new List<(string, string)>();
        for (int i = 0; i < pages.Count; i++)
        {
            var (jpeg, w, h) = pages[i];
            string image = $"images/page-{i + 1:000}.jpg";
            string href = $"page-{i + 1:000}.xhtml";
            var entry = zip.CreateEntry($"OEBPS/{image}", CompressionLevel.NoCompression);
            using (var s = entry.Open())
            {
                s.Write(jpeg);
            }

            string body = $"<img class=\"page\" src=\"{image}\" alt=\"{i + 1}\" />";
            Add(zip, $"OEBPS/{href}", Xhtml($"{title} — {i + 1}", body, language, (w, h)));
            items.Add(($"img{i + 1}", image, "image/jpeg", i == 0 ? "cover-image" : null));
            items.Add(($"p{i + 1}", href, "application/xhtml+xml", null));
            toc.Add(((i + 1).ToString(CultureInfo.InvariantCulture), href));
        }

        Finish(zip, title, language, items, toc, fixedLayout: true);
    }

    private static ZipArchive Begin(Stream output)
    {
        var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        // The mimetype must be the first entry and stored (not compressed) so readers can sniff it.
        var mimetype = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
        using (var s = mimetype.Open())
        {
            s.Write("application/epub+zip"u8);
        }

        Add(zip, "META-INF/container.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
            </container>
            """);
        Add(zip, "OEBPS/style.css", Css);
        return zip;
    }

    private static void Finish(ZipArchive zip, string title, string language, List<(string Id, string Href, string Media, string? Properties)> items,
        List<(string Title, string Href)> toc, bool fixedLayout)
    {
        string nav = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE html>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="{language}" lang="{language}">
            <head><meta charset="utf-8"/><title>{TextWriters.E(title)}</title></head>
            <body><nav epub:type="toc" id="toc"><h1>{TextWriters.E(title)}</h1><ol>
            {string.Concat(toc.Select(t => $"<li><a href=\"{t.Href}\">{TextWriters.E(t.Title)}</a></li>\n"))}</ol></nav></body>
            </html>
            """;
        Add(zip, "OEBPS/nav.xhtml", nav);
        string id = "urn:uuid:" + Guid.NewGuid().ToString("D");
        var opf = new StringBuilder();
        opf.Append($"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="bookid" xml:lang="{language}"{(fixedLayout ? " prefix=\"rendition: http://www.idpf.org/vocab/rendition/#\"" : string.Empty)}>
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="bookid">{id}</dc:identifier>
                <dc:title>{TextWriters.E(title)}</dc:title>
                <dc:language>{language}</dc:language>
                <meta property="dcterms:modified">{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}</meta>
            """);
        if (fixedLayout)
        {
            opf.Append("    <meta property=\"rendition:layout\">pre-paginated</meta>\n    <meta property=\"rendition:spread\">none</meta>\n");
        }

        opf.Append("  </metadata>\n  <manifest>\n");
        opf.Append("    <item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>\n");
        opf.Append("    <item id=\"css\" href=\"style.css\" media-type=\"text/css\"/>\n");
        foreach (var (itemId, href, media, properties) in items)
        {
            opf.Append($"    <item id=\"{itemId}\" href=\"{href}\" media-type=\"{media}\"{(properties is null ? string.Empty : $" properties=\"{properties}\"")}/>\n");
        }

        opf.Append("  </manifest>\n  <spine>\n");
        foreach (var item in items.Where(i => i.Media == "application/xhtml+xml"))
        {
            opf.Append($"    <itemref idref=\"{item.Id}\"/>\n");
        }

        opf.Append("  </spine>\n</package>\n");
        Add(zip, "OEBPS/content.opf", opf.ToString());
    }

    private static string Xhtml(string title, string body, string language, (int Width, int Height)? fixedLayout)
    {
        string viewport = fixedLayout is { } size ? $"<meta name=\"viewport\" content=\"width={size.Width}, height={size.Height}\"/>" : string.Empty;
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE html>
            <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="{language}" lang="{language}">
            <head><meta charset="utf-8"/>{viewport}<title>{TextWriters.E(title)}</title><link rel="stylesheet" type="text/css" href="style.css"/></head>
            <body>
            {body}
            </body>
            </html>
            """;
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content.Replace("\r\n", "\n", StringComparison.Ordinal));
    }
}
