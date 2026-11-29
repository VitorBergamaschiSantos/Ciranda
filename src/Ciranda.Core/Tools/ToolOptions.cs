namespace Ciranda.Core.Tools;

// Options chosen in the tool windows and executed by the tool runners. Plain records so they serialise to
// settings.json ("last choice remembered per tool") and can be built directly in tests.

public enum CompressMode
{
    Preset,
    TargetSize,
    Percent,
}

public enum CompressPreset
{
    High,
    Balanced,
    Small,
}

/// <summary>Images: a preset, a size goal ("até 500 KB", solved by binary search on quality) or a percentage.</summary>
public sealed record CompressImageOptions(
    CompressMode Mode = CompressMode.Preset,
    CompressPreset Preset = CompressPreset.Balanced,
    long TargetBytes = 500 * 1024,
    int ReducePercent = 50,
    int? MaxDimension = null);

/// <summary>Video: a size goal (two-pass bitrate) or a CRF quality, optionally capped to a height.</summary>
public sealed record CompressVideoOptions(
    CompressMode Mode = CompressMode.Preset,
    CompressPreset Preset = CompressPreset.Balanced,
    long TargetBytes = 25L * 1024 * 1024,
    int? MaxHeight = null);

public sealed record CompressAudioOptions(int BitrateKbps = 128, bool Mono = false);

public sealed record CompressPdfOptions(CompressPreset Preset = CompressPreset.Balanced);

/// <summary>Metadata: strip everything, or set the given fields (null = leave as is, "" = clear).</summary>
public sealed record MetadataOptions(bool StripAll, IReadOnlyDictionary<string, string?> Fields, string? CoverImagePath = null)
{
    public static MetadataOptions Strip { get; } = new(true, new Dictionary<string, string?>());
}

/// <summary>Well-known metadata keys shared by the windows and the runners.</summary>
public static class MetadataKeys
{
    public const string Title = "title";
    public const string Artist = "artist";
    public const string Album = "album";
    public const string Author = "author";
    public const string Comment = "comment";
    public const string Subject = "subject";
    public const string Keywords = "keywords";
    public const string Creator = "creator";
    public const string CameraMake = "camera-make";
    public const string CameraModel = "camera-model";
    public const string DateTaken = "date-taken";
    public const string Latitude = "latitude";
    public const string Longitude = "longitude";
    public const string Year = "year";
    public const string Genre = "genre";
}

/// <summary>Trim to [Start, End]. For audio, optionally strip silence at both ends.</summary>
public sealed record TrimOptions(TimeSpan Start, TimeSpan End, bool RemoveEdgeSilence = false);

/// <summary>A rectangle in source pixels.</summary>
public sealed record PixelBox(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public enum CropMode
{
    /// <summary>The rectangle drawn by the user (single image / video).</summary>
    Rectangle,

    /// <summary>Largest centred area with this aspect ratio (works for a selection).</summary>
    Aspect,

    /// <summary>Exact pixel size, centred (works for a selection).</summary>
    Exact,
}

public sealed record CropOptions(CropMode Mode, PixelBox? Box = null, double AspectWidth = 1, double AspectHeight = 1, int ExactWidth = 1080, int ExactHeight = 1080);

public sealed record SpeedOptions(double Factor);

public sealed record FrameOptions(IReadOnlyList<TimeSpan> Times);

public sealed record SplitOptions(IReadOnlyList<TimeSpan> CutPoints);

public enum RedactStyle
{
    Solid,
    Blur,
}

/// <summary>An area to hide; for video, only between Start and End (null = whole video).</summary>
public sealed record RedactRegion(PixelBox Box, TimeSpan? Start = null, TimeSpan? End = null);

public sealed record RedactOptions(IReadOnlyList<RedactRegion> Regions, RedactStyle Style = RedactStyle.Solid, string Color = "#000000");

/// <summary>Two-pass loudnorm to an integrated loudness target.</summary>
public sealed record NormalizeOptions(double TargetLufs = -14);

public enum VisualizeLayout
{
    Landscape,
    Portrait,
    Square,
}

public sealed record VisualizeOptions(VisualizeLayout Layout = VisualizeLayout.Landscape, string WaveColor = "#0067C0", string? BackgroundImagePath = null);

public sealed record TimeRange(TimeSpan Start, TimeSpan End);

/// <summary>Replace each range with a 1 kHz tone.</summary>
public sealed record BeepOptions(IReadOnlyList<TimeRange> Ranges);

public enum ImageFilter
{
    None,
    Mono,
    Sepia,
    Vivid,
    Fade,
    Noir,
    Warm,
    Cool,
}

/// <summary>Photo adjustments, each in −100…100 (0 = unchanged).</summary>
public sealed record EditImageOptions(
    int Exposure = 0,
    int Contrast = 0,
    int Saturation = 0,
    int Temperature = 0,
    int Sharpness = 0,
    int Vignette = 0,
    ImageFilter Filter = ImageFilter.None)
{
    public bool IsIdentity => this == new EditImageOptions();
}

public enum AnnotationKind
{
    Arrow,
    Rectangle,
    Ellipse,
    Line,
    Text,
    Number,
    Highlight,
}

/// <summary>One annotation in source pixels. Rectangle-like shapes use (X1,Y1)-(X2,Y2).</summary>
public sealed record Annotation(AnnotationKind Kind, double X1, double Y1, double X2, double Y2, string Color = "#FF3B30", double Thickness = 6, string? Text = null, int Number = 0);

public sealed record AnnotateOptions(IReadOnlyList<Annotation> Items);

public enum BackgroundKind
{
    Color,
    Gradient,
    Image,
}

/// <summary>Place the photo on a backdrop of a given aspect ratio, with padding, rounded corners and a shadow.</summary>
public sealed record BackgroundOptions(
    BackgroundKind Kind = BackgroundKind.Gradient,
    string Color1 = "#FF9A8B",
    string Color2 = "#8E6CEF",
    string? ImagePath = null,
    double AspectWidth = 1,
    double AspectHeight = 1,
    double PaddingPercent = 8,
    double CornerPercent = 4,
    bool Shadow = true);

/// <summary>Output pages of an organised PDF, in order; the same source page may appear more than once.</summary>
public sealed record OrganizedPage(int SourceIndex, int Rotation);

public sealed record OrganizePdfOptions(IReadOnlyList<OrganizedPage> Pages);

/// <summary>Multi-file tools take their inputs in the order chosen in the window.</summary>
public sealed record OrderOptions(IReadOnlyList<string> Order);

public enum CollageLayout
{
    Grid,
    Row,
    Column,
    Featured,
}

public sealed record CollageOptions(
    IReadOnlyList<string> Order,
    CollageLayout Layout = CollageLayout.Grid,
    int Spacing = 16,
    int CornerRadius = 12,
    string Background = "#FFFFFF",
    int Width = 2400);
