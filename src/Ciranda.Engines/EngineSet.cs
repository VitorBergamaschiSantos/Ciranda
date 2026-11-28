using Ciranda.Core.Settings;
using Ciranda.Engines.Archives;
using Ciranda.Engines.Conversion;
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
        Converters =
        [
            new ImageConverter(),
            new MediaConverter(Ffmpeg),
            new SubtitleConverter(),
            new ArchiveConverter(() => settings().Performance.ArchiveMaxUncompressedMegabytes * 1024 * 1024),
        ];
        Tools =
        [
            new MediaDirectTools(Ffmpeg),
            new ArchiveExtractTool(),
            new CreatePdfTool(),
        ];
    }

    public EngineLocator Locator { get; }

    public Ffmpeg Ffmpeg { get; }

    public IReadOnlyList<IConverter> Converters { get; }

    public IReadOnlyList<IToolRunner> Tools { get; }
}
