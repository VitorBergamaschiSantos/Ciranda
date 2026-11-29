using Ciranda.Core.Settings;
using Ciranda.Engines.Archives;
using Ciranda.Engines.Conversion;
using Ciranda.Engines.Documents;
using Ciranda.Engines.Images;
using Ciranda.Engines.Media;
using Ciranda.Engines.Subtitles;
using Ciranda.Engines.Tools;

namespace Ciranda.Engines;

/// <summary>Builds every converter and tool runner once, for both the app and the tests.</summary>
public sealed class EngineSet
{
    public EngineSet(EngineLocator locator, Func<CirandaSettings> settings)
    {
        Locator = locator;
        Ffmpeg = new Ffmpeg(locator);
        Documents = new DocumentServices(locator);
        var pdf = new PdfConverter(Documents);
        Converters =
        [
            new ImageConverter(),
            new MediaConverter(Ffmpeg),
            new SubtitleConverter(),
            new ArchiveConverter(() => settings().Performance.ArchiveMaxUncompressedMegabytes * 1024 * 1024),
            pdf,
            new DocumentConverter(Documents, pdf),
            new PresentationConverter(Documents),
            new SpreadsheetConverter(Documents),
            new EpubConverter(Documents),
        ];
        MediaTools = new MediaToolRunner(Ffmpeg);
        Tools =
        [
            new MediaDirectTools(Ffmpeg),
            new ArchiveExtractTool(),
            new CreatePdfTool(),
            new PdfSplitTool(),
            new ImageToolRunner(),
            MediaTools,
            new PdfToolRunner(locator),
        ];
    }

    public EngineLocator Locator { get; }

    public Ffmpeg Ffmpeg { get; }

    public DocumentServices Documents { get; }

    /// <summary>Also used directly by the tool windows (frame previews).</summary>
    public MediaToolRunner MediaTools { get; }

    public IReadOnlyList<IConverter> Converters { get; }

    public IReadOnlyList<IToolRunner> Tools { get; }
}
