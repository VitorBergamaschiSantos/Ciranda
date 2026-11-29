using Ciranda.App.Tools.Editors;
using Ciranda.Core.Catalog;
using static Ciranda.Core.Catalog.FormatCatalog;

namespace Ciranda.App.Tools;

/// <summary>Which editor opens for each Window-mode tool of the catalog.</summary>
public static class ToolEditors
{
    public static ToolEditorRegistry CreateRegistry() => new ToolEditorRegistry()
        // Image
        .Register(Category.Image, ToolIds.Compress, () => new CompressImageEditor())
        .Register(Category.Image, ToolIds.Metadata, () => new MetadataEditor())
        .Register(Category.Image, ToolIds.Edit, () => new EditImageEditor())
        .Register(Category.Image, ToolIds.Annotate, () => new AnnotateEditor())
        .Register(Category.Image, ToolIds.Background, () => new BackgroundEditor())
        .Register(Category.Image, ToolIds.Crop, () => new CropEditor())
        .Register(Category.Image, ToolIds.Redact, () => new RedactImageEditor())
        .Register(Category.Image, ToolIds.Collage, () => new CollageEditor())

        // Video
        .Register(Category.Video, ToolIds.Compress, () => new CompressVideoEditor())
        .Register(Category.Video, ToolIds.Metadata, () => new MetadataEditor())
        .Register(Category.Video, ToolIds.Trim, () => new TrimEditor())
        .Register(Category.Video, ToolIds.Crop, () => new CropEditor())
        .Register(Category.Video, ToolIds.Speed, () => new SpeedEditor())
        .Register(Category.Video, ToolIds.Frame, () => new FrameEditor())
        .Register(Category.Video, ToolIds.Split, () => new SplitEditor())
        .Register(Category.Video, ToolIds.Redact, () => new RedactVideoEditor())
        .Register(Category.Video, ToolIds.JoinVideos, () => new JoinVideosEditor())

        // Audio
        .Register(Category.Audio, ToolIds.Compress, () => new CompressAudioEditor())
        .Register(Category.Audio, ToolIds.Metadata, () => new MetadataEditor())
        .Register(Category.Audio, ToolIds.Normalize, () => new NormalizeEditor())
        .Register(Category.Audio, ToolIds.Visualize, () => new VisualizeEditor())
        .Register(Category.Audio, ToolIds.Trim, () => new TrimEditor())
        .Register(Category.Audio, ToolIds.Beep, () => new BeepEditor())

        // PDF
        .Register(Category.Pdf, ToolIds.Compress, () => new CompressPdfEditor())
        .Register(Category.Pdf, ToolIds.Metadata, () => new MetadataEditor())
        .Register(Category.Pdf, ToolIds.Organize, () => new OrganizePdfEditor())
        .Register(Category.Pdf, ToolIds.MergePdfs, () => new MergePdfsEditor());
}
