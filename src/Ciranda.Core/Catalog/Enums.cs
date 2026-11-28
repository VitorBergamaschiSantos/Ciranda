namespace Ciranda.Core.Catalog;

/// <summary>File categories. Each one owns a wheel definition in <see cref="FormatCatalog"/>.</summary>
public enum Category
{
    Image,
    Video,
    Audio,
    Pdf,
    Document,
    Presentation,
    Spreadsheet,
    Epub,
    Subtitle,
    Archive,
}

/// <summary>The three wheels, each bound to a tap key (Shift/Ctrl/Alt by default).</summary>
public enum WheelKind
{
    Convert,
    Tools,
    Actions,
}

public enum SliceKind
{
    Format,
    Tool,
    MultiTool,
    Action,
}

/// <summary>How a tool runs once its slice is chosen.</summary>
public enum ToolMode
{
    /// <summary>Runs immediately with no options (e.g. Mute, Extract, Split PDF).</summary>
    Direct,

    /// <summary>Opens a compact tool window with live preview, Save and Cancel.</summary>
    Window,
}

/// <summary>Grammatical gender used for pt-BR output suffixes ("foto (comprimida)", "vídeo (comprimido)").</summary>
public enum Gender
{
    Masculine,
    Feminine,
}

/// <summary>
/// Every engine or capability a conversion route can depend on. Built-in engines ship as managed
/// libraries and are always available; the others are located at runtime by the EngineLocator.
/// </summary>
public enum EngineId
{
    /// <summary>Code written in Ciranda itself (subtitle parser, plain-text writers, Pages preview extraction).</summary>
    Builtin,
    Magick,
    /// <summary>Capability: some encoder can write HEIC (Magick.NET or the Windows HEIF/HEVC WIC encoder).</summary>
    HeifEncoder,
    /// <summary>Capability: some encoder can write AVIF (Magick.NET or FFmpeg).</summary>
    AvifEncoder,
    Pdfium,
    PdfPig,
    PdfSharp,
    Qpdf,
    OpenXml,
    ClosedXml,
    ExcelDataReader,
    CsvHelper,
    Markdig,
    Pandoc,
    WebView2,
    SharpCompress,
    Ffmpeg,
    Word,
    PowerPoint,
    Excel,
    LibreOffice,
    WindowsOcr,
    Tesseract,
    FaceDetector,
}

public static class EngineIdExtensions
{
    /// <summary>Engines that are compiled into the app (NuGet packages or our own code).</summary>
    public static bool IsBuiltIn(this EngineId id) => id is EngineId.Builtin or EngineId.Magick or EngineId.Pdfium
        or EngineId.PdfPig or EngineId.PdfSharp or EngineId.OpenXml or EngineId.ClosedXml or EngineId.ExcelDataReader
        or EngineId.CsvHelper or EngineId.Markdig or EngineId.SharpCompress;
}
