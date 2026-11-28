using static Ciranda.Core.Catalog.EngineId;

namespace Ciranda.Core.Catalog;

/// <summary>
/// The single source of truth for formats, wheels, tools and engine routes. The wheel, the Formats
/// settings page and the conversion test matrix are all generated from this class; never duplicate
/// format lists elsewhere.
/// </summary>
/// <remarks>List order is wheel order: the first slice is centred at the top (−90°), the rest follow clockwise.</remarks>
public static class FormatCatalog
{
    // ---------------------------------------------------------------- tool ids
    public static class ToolIds
    {
        public const string Compress = "compress";
        public const string Metadata = "metadata";
        public const string Edit = "edit";
        public const string Annotate = "annotate";
        public const string Background = "background";
        public const string Crop = "crop";
        public const string Redact = "redact";
        public const string Mute = "mute";
        public const string Trim = "trim";
        public const string Speed = "speed";
        public const string Frame = "frame";
        public const string Split = "split";
        public const string Normalize = "normalize";
        public const string Visualize = "visualize";
        public const string Channels = "channels";
        public const string Beep = "beep";
        public const string Organize = "organize";
        public const string Extract = "extract";
        public const string CreatePdf = "create-pdf";
        public const string Collage = "collage";
        public const string JoinVideos = "join-videos";
        public const string MergePdfs = "merge-pdfs";
    }

    public static class ActionIds
    {
        public const string Share = "share";
        public const string Float = "float";
        public const string Copy = "copy";
        public const string Move = "move";
        public const string CopyPath = "copy-path";
        public const string Terminal = "terminal";
    }

    // ---------------------------------------------------------------- formats
    public static IReadOnlyList<FileFormat> Formats { get; } =
    [
        // Images
        new("jpg", "JPG", ["jpg", "jpeg", "jpe", "jfif"]),
        new("png", "PNG", ["png"]),
        new("webp", "WEBP", ["webp"]),
        new("heic", "HEIC", ["heic", "heif", "hif"]),
        new("tiff", "TIFF", ["tiff", "tif"]),
        new("avif", "AVIF", ["avif"]),
        new("bmp", "BMP", ["bmp", "dib"]),
        new("svg", "SVG", ["svg"]),
        // PDF
        new("pdf", "PDF", ["pdf"]),
        // Video
        new("mp4", "MP4", ["mp4", "m4v"]),
        new("mov", "MOV", ["mov", "qt"]),
        new("mkv", "MKV", ["mkv"]),
        new("webm", "WEBM", ["webm"]),
        new("avi", "AVI", ["avi"]),
        new("wmv", "WMV", ["wmv"]),
        new("gif", "GIF", ["gif"]),
        // Audio
        new("mp3", "MP3", ["mp3"]),
        new("m4a", "M4A", ["m4a"]),
        new("wav", "WAV", ["wav", "wave"]),
        new("flac", "FLAC", ["flac"]),
        new("ogg", "OGG", ["ogg", "oga"]),
        new("opus", "OPUS", ["opus"]),
        new("aiff", "AIFF", ["aiff", "aif", "aifc"]),
        new("wma", "WMA", ["wma"]),
        // Documents
        new("docx", "DOCX", ["docx"]),
        new("doc", "DOC", ["doc"]),
        new("odt", "ODT", ["odt"]),
        new("pages", "PAGES", ["pages"]),
        new("md", "MD", ["md", "markdown", "mdown", "mkd"]),
        new("txt", "TXT", ["txt", "text"]),
        new("rtf", "RTF", ["rtf"]),
        new("rtfd", "RTFD", ["rtfd"], IsDirectoryBundle: true),
        new("html", "HTML", ["html", "htm", "xhtml"]),
        // Presentations
        new("pptx", "PPTX", ["pptx"]),
        new("ppt", "PPT", ["ppt"]),
        new("odp", "ODP", ["odp"]),
        // Spreadsheets
        new("xlsx", "XLSX", ["xlsx", "xlsm"]),
        new("xls", "XLS", ["xls"]),
        new("ods", "ODS", ["ods"]),
        new("csv", "CSV", ["csv"]),
        new("tsv", "TSV", ["tsv", "tab"]),
        // EPUB
        new("epub", "EPUB", ["epub"]),
        // Subtitles
        new("srt", "SRT", ["srt"]),
        new("vtt", "VTT", ["vtt"]),
        // Archives
        new("zip", "ZIP", ["zip"]),
        new("tar", "TAR", ["tar"]),
        new("gzip", "GZIP", ["tar.gz", "tgz", "gz"]),
        new("rar", "RAR", ["rar"]),
        new("7z", "7Z", ["7z"]),
    ];

    // ---------------------------------------------------------------- categories
    public static IReadOnlyList<CategoryDefinition> Categories { get; } =
    [
        new(Category.Image, Gender.Feminine,
            Inputs: ["jpg", "png", "webp", "heic", "tiff", "avif", "bmp", "svg"],
            ConvertTargets: ["jpg", "png", "webp", "heic", "tiff", "avif", "bmp", "pdf"],
            Tools:
            [
                Win(ToolIds.Compress, multi: true, Magick),
                Win(ToolIds.Metadata, multi: true, Magick),
                Win(ToolIds.Edit, multi: false, Magick),
                Win(ToolIds.Annotate, multi: false, Magick),
                Win(ToolIds.Background, multi: false, Magick),
                Win(ToolIds.Crop, multi: true, Magick),
                Win(ToolIds.Redact, multi: false, Magick),
            ],
            MultiTools:
            [
                Direct(ToolIds.CreatePdf, multi: true, Magick, PdfSharp),
                Win(ToolIds.Collage, multi: true, Magick),
            ],
            Routes:
            [
                Route([], ["heic"], "heif-encoder", HeifEncoder),
                Route([], ["avif"], "avif-encoder", AvifEncoder),
                Route([], ["pdf"], "magick+pdfsharp", Magick, PdfSharp),
                // HEIC/AVIF/PDF must not fall through to this route when their encoders are missing.
                Route([], ["jpg", "png", "webp", "tiff", "bmp"], "magick", Magick),
            ]),

        new(Category.Video, Gender.Masculine,
            Inputs: ["mp4", "mov", "mkv", "webm", "avi", "wmv"],
            ConvertTargets: ["mp4", "mov", "mkv", "webm", "avi", "wmv", "gif", "mp3"],
            Tools:
            [
                Win(ToolIds.Compress, multi: true, Ffmpeg),
                Win(ToolIds.Metadata, multi: true, Ffmpeg),
                Direct(ToolIds.Mute, multi: true, Ffmpeg),
                Win(ToolIds.Trim, multi: false, Ffmpeg),
                Win(ToolIds.Crop, multi: false, Ffmpeg),
                Win(ToolIds.Speed, multi: false, Ffmpeg),
                Win(ToolIds.Frame, multi: false, Ffmpeg),
                Win(ToolIds.Split, multi: false, Ffmpeg),
                Win(ToolIds.Redact, multi: false, Ffmpeg),
            ],
            MultiTools:
            [
                new ToolEntry(ToolIds.JoinVideos, ToolMode.Window, true, [Ffmpeg], AllowedInputs: ["mp4", "mov", "mkv"]),
            ],
            Routes:
            [
                Route([], [], "ffmpeg", Ffmpeg),
            ]),

        new(Category.Audio, Gender.Masculine,
            Inputs: ["mp3", "m4a", "wav", "flac", "ogg", "opus", "aiff", "wma"],
            ConvertTargets: ["mp3", "m4a", "wav", "flac", "ogg", "opus", "aiff", "wma"],
            Tools:
            [
                Win(ToolIds.Compress, multi: true, Ffmpeg),
                Win(ToolIds.Metadata, multi: true, Ffmpeg),
                Win(ToolIds.Normalize, multi: true, Ffmpeg),
                Win(ToolIds.Visualize, multi: false, Ffmpeg),
                Win(ToolIds.Trim, multi: false, Ffmpeg),
                Direct(ToolIds.Channels, multi: true, Ffmpeg),
                Win(ToolIds.Beep, multi: false, Ffmpeg),
            ],
            MultiTools: [],
            Routes:
            [
                Route([], [], "ffmpeg", Ffmpeg),
            ]),

        new(Category.Pdf, Gender.Masculine,
            Inputs: ["pdf"],
            ConvertTargets: ["docx", "odt", "pptx", "xlsx", "jpg", "png", "epub", "txt", "md"],
            Tools:
            [
                Win(ToolIds.Compress, multi: true, Qpdf, PdfSharp, Magick),
                Win(ToolIds.Metadata, multi: true, PdfSharp),
                Direct(ToolIds.Split, multi: true, PdfSharp),
                Win(ToolIds.Organize, multi: false, PdfSharp, Pdfium),
            ],
            MultiTools:
            [
                Win(ToolIds.MergePdfs, multi: true, PdfSharp, Pdfium),
            ],
            Routes:
            [
                Route(["pdf"], ["docx"], "pdfpig+openxml", PdfPig, OpenXml),
                Route(["pdf"], ["odt"], "pdfpig+openxml+pandoc", PdfPig, OpenXml, Pandoc),
                Route(["pdf"], ["odt"], "pdfpig+openxml+libreoffice", PdfPig, OpenXml, LibreOffice),
                Route(["pdf"], ["pptx"], "pdfium+pdfpig+openxml", Pdfium, PdfPig, OpenXml),
                Route(["pdf"], ["xlsx"], "pdfpig+closedxml", PdfPig, ClosedXml),
                Route(["pdf"], ["jpg", "png"], "pdfium", Pdfium),
                Route(["pdf"], ["epub"], "pdfpig+pdfium", PdfPig, Pdfium),
                Route(["pdf"], ["txt", "md"], "pdfpig", PdfPig),
            ]),

        new(Category.Document, Gender.Masculine,
            Inputs: ["docx", "doc", "odt", "pages", "md", "txt", "rtf", "rtfd", "html"],
            ConvertTargets: ["docx", "odt", "pdf", "txt", "md", "html", "epub", "png", "jpg"],
            Tools: [],
            MultiTools: [],
            Routes:
            [
                // Apple Pages: best effort through the embedded QuickLook preview.
                Route(["pages"], ["pdf"], "pages-preview", Builtin),
                Route(["pages"], ["png", "jpg"], "pages-preview+pdfium", Builtin, Pdfium),
                Route(["pages"], ["docx"], "pages-preview+pdfpig+openxml", Builtin, PdfPig, OpenXml),
                Route(["pages"], ["odt"], "pages-preview+pdfpig+openxml+pandoc", Builtin, PdfPig, OpenXml, Pandoc),
                Route(["pages"], ["txt", "md"], "pages-preview+pdfpig", Builtin, PdfPig),
                Route(["pages"], ["html"], "pages-preview+pdfpig+markdig", Builtin, PdfPig, Markdig),
                Route(["pages"], ["epub"], "pages-preview+pdfpig+pdfium", Builtin, PdfPig, Pdfium),

                // Markdown
                Route(["md"], ["html"], "markdig", Markdig),
                Route(["md"], ["pdf"], "markdig+webview2", Markdig, WebView2),
                Route(["md"], ["png", "jpg"], "markdig+webview2+pdfium", Markdig, WebView2, Pdfium),
                Route(["md"], ["docx", "odt", "epub", "txt"], "pandoc", Pandoc),

                // HTML
                Route(["html"], ["pdf"], "webview2", WebView2),
                Route(["html"], ["png", "jpg"], "webview2+pdfium", WebView2, Pdfium),
                Route(["html"], ["docx", "odt", "epub", "txt", "md"], "pandoc", Pandoc),

                // Plain text
                Route(["txt"], ["md", "html"], "builtin", Builtin),
                Route(["txt"], ["docx"], "openxml", OpenXml),
                Route(["txt"], ["pdf"], "webview2", WebView2),
                Route(["txt"], ["png", "jpg"], "webview2+pdfium", WebView2, Pdfium),
                Route(["txt"], ["odt", "epub"], "pandoc", Pandoc),

                // Word-processor formats: Word (COM) → LibreOffice → Pandoc/WebView2.
                Route(["docx", "doc", "odt", "rtf", "rtfd"], ["docx", "odt", "pdf", "txt", "html"], "word", Word),
                Route(["docx", "doc", "odt", "rtf", "rtfd"], ["png", "jpg"], "word+pdfium", Word, Pdfium),
                Route(["docx", "doc", "odt", "rtf", "rtfd"], ["docx", "odt", "pdf", "txt", "html"], "libreoffice", LibreOffice),
                Route(["docx", "doc", "odt", "rtf", "rtfd"], ["png", "jpg"], "libreoffice+pdfium", LibreOffice, Pdfium),
                Route(["docx", "odt", "rtf", "rtfd"], ["md", "epub"], "pandoc", Pandoc),
                Route(["doc"], ["md", "epub"], "word+pandoc", Word, Pandoc),
                Route(["doc"], ["md", "epub"], "libreoffice+pandoc", LibreOffice, Pandoc),
                Route(["docx", "odt", "rtf", "rtfd"], ["docx", "odt", "txt", "html"], "pandoc", Pandoc),
                Route(["docx", "odt", "rtf", "rtfd"], ["pdf"], "pandoc+webview2", Pandoc, WebView2),
                Route(["docx", "odt", "rtf", "rtfd"], ["png", "jpg"], "pandoc+webview2+pdfium", Pandoc, WebView2, Pdfium),
            ]),

        new(Category.Presentation, Gender.Feminine,
            Inputs: ["pptx", "ppt", "odp"],
            ConvertTargets: ["pdf", "jpg", "png"],
            Tools: [],
            MultiTools: [],
            Routes:
            [
                Route([], ["pdf", "jpg", "png"], "powerpoint", PowerPoint),
                Route([], ["pdf"], "libreoffice", LibreOffice),
                Route([], ["jpg", "png"], "libreoffice+pdfium", LibreOffice, Pdfium),
            ]),

        new(Category.Spreadsheet, Gender.Feminine,
            Inputs: ["xlsx", "xls", "ods", "csv", "tsv"],
            ConvertTargets: ["xlsx", "ods", "csv", "tsv", "pdf"],
            Tools: [],
            MultiTools: [],
            Routes:
            [
                Route(["ods"], [], "excel", Excel),
                Route(["ods"], [], "libreoffice", LibreOffice),
                Route([], ["ods"], "excel", Excel),
                Route([], ["ods"], "libreoffice", LibreOffice),
                Route([], ["pdf"], "excel", Excel),
                Route([], ["pdf"], "libreoffice", LibreOffice),
                Route(["xls"], ["pdf"], "exceldatareader+webview2", ExcelDataReader, WebView2),
                Route(["xlsx", "csv", "tsv"], ["pdf"], "closedxml+webview2", ClosedXml, CsvHelper, WebView2),
                Route(["xls"], ["xlsx", "csv", "tsv"], "exceldatareader+closedxml", ExcelDataReader, ClosedXml, CsvHelper),
                Route(["xlsx", "csv", "tsv"], ["xlsx", "csv", "tsv"], "closedxml+csvhelper", ClosedXml, CsvHelper),
            ]),

        new(Category.Epub, Gender.Masculine,
            Inputs: ["epub"],
            ConvertTargets: ["pdf", "docx", "odt", "txt", "md", "html"],
            Tools: [],
            MultiTools: [],
            Routes:
            [
                Route(["epub"], ["pdf"], "pandoc+webview2", Pandoc, WebView2),
                Route(["epub"], ["docx", "odt", "txt", "md", "html"], "pandoc", Pandoc),
            ]),

        new(Category.Subtitle, Gender.Feminine,
            Inputs: ["srt", "vtt"],
            ConvertTargets: ["srt", "vtt", "txt"],
            Tools: [],
            MultiTools: [],
            Routes:
            [
                Route([], [], "builtin", Builtin),
            ]),

        new(Category.Archive, Gender.Masculine,
            Inputs: ["zip", "tar", "gzip", "rar", "7z"],
            ConvertTargets: ["zip", "tar", "gzip"],
            Tools:
            [
                Direct(ToolIds.Extract, multi: true, SharpCompress),
            ],
            MultiTools: [],
            Routes:
            [
                Route([], [], "sharpcompress", SharpCompress),
            ]),
    ];

    /// <summary>Actions wheel (Alt), in slice order.</summary>
    public static IReadOnlyList<ActionEntry> Actions { get; } =
    [
        new(ActionIds.Share),
        new(ActionIds.Float),
        new(ActionIds.Copy),
        new(ActionIds.Move),
        new(ActionIds.CopyPath),
        new(ActionIds.Terminal),
    ];

    /// <summary>The wheel can hold at most this many slices (geometry is designed for 1–10).</summary>
    public const int MaxSlices = 10;

    // ---------------------------------------------------------------- lookups
    private static readonly Dictionary<string, FileFormat> FormatsById = Formats.ToDictionary(f => f.Id, StringComparer.Ordinal);

    private static readonly Dictionary<Category, CategoryDefinition> CategoriesById = Categories.ToDictionary(c => c.Category);

    private static readonly Dictionary<string, Category> CategoryByInputFormat =
        Categories.SelectMany(c => c.Inputs.Select(i => (i, c.Category))).ToDictionary(t => t.i, t => t.Category, StringComparer.Ordinal);

    public static FileFormat GetFormat(string id) =>
        FormatsById.TryGetValue(id, out var f) ? f : throw new KeyNotFoundException($"Unknown format id '{id}'.");

    public static bool TryGetFormat(string id, out FileFormat format) => FormatsById.TryGetValue(id, out format!);

    public static CategoryDefinition GetCategory(Category category) => CategoriesById[category];

    /// <summary>The category whose input list contains the format, or null when the format is only a target.</summary>
    public static Category? CategoryOfInput(string formatId) =>
        CategoryByInputFormat.TryGetValue(formatId, out var c) ? c : null;

    /// <summary>All (category, from, to) pairs offered by the Convert wheel. Drives the conversion test matrix.</summary>
    public static IEnumerable<(Category Category, string From, string To)> AllConversionPairs() =>
        from c in Categories
        from input in c.Inputs
        from target in c.TargetsFor(input)
        select (c.Category, input, target);

    // ---------------------------------------------------------------- helpers
    private static ToolEntry Win(string id, bool multi, params EngineId[] engines) => new(id, ToolMode.Window, multi, engines);

    private static ToolEntry Direct(string id, bool multi, params EngineId[] engines) => new(id, ToolMode.Direct, multi, engines);

    private static ConversionRoute Route(string[] from, string[] to, string name, params EngineId[] engines) => new(from, to, engines, name);
}
