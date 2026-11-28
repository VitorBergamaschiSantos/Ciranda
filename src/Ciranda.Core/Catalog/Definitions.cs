namespace Ciranda.Core.Catalog;

/// <summary>A file format. Ids are unique across the whole catalog (e.g. "mp3" is shared by the video and audio wheels).</summary>
/// <param name="Id">Stable lowercase id.</param>
/// <param name="Label">Uppercase label shown on the wheel.</param>
/// <param name="Extensions">Extensions without the dot, primary first. May contain compound extensions such as "tar.gz".</param>
/// <param name="IsDirectoryBundle">True for formats stored as folders (RTFD).</param>
public sealed record FileFormat(string Id, string Label, IReadOnlyList<string> Extensions, bool IsDirectoryBundle = false)
{
    public string PrimaryExtension => Extensions[0];
}

/// <summary>A tool slice inside a category wheel.</summary>
/// <param name="Id">Tool id (shared ids across categories have category-specific behaviour).</param>
/// <param name="Mode">Direct or Window.</param>
/// <param name="SupportsMultiple">True when the tool can run over a multi-file selection.</param>
/// <param name="Engines">All engines required by the tool.</param>
/// <param name="AllowedInputs">Optional restriction on the source formats (e.g. Join only for MP4/MOV/MKV).</param>
public sealed record ToolEntry(
    string Id,
    ToolMode Mode,
    bool SupportsMultiple,
    IReadOnlyList<EngineId> Engines,
    IReadOnlyList<string>? AllowedInputs = null);

/// <summary>
/// One way of producing <paramref name="To"/> from <paramref name="From"/>. Routes are tried in declaration
/// order and the first one whose engines are all available wins.
/// </summary>
/// <param name="From">Source format ids; empty means any input of the category.</param>
/// <param name="To">Target format ids; empty means any target of the category.</param>
/// <param name="Engines">Engines that must all be available.</param>
/// <param name="Name">Diagnostic name used in logs and tests ("word", "libreoffice", "pandoc+webview2").</param>
public sealed record ConversionRoute(
    IReadOnlyList<string> From,
    IReadOnlyList<string> To,
    IReadOnlyList<EngineId> Engines,
    string Name)
{
    public bool Matches(string from, string to) =>
        (From.Count == 0 || From.Contains(from)) && (To.Count == 0 || To.Contains(to));
}

/// <summary>Everything the wheel needs to know about one category.</summary>
public sealed record CategoryDefinition(
    Category Category,
    Gender Gender,
    IReadOnlyList<string> Inputs,
    IReadOnlyList<string> ConvertTargets,
    IReadOnlyList<ToolEntry> Tools,
    IReadOnlyList<ToolEntry> MultiTools,
    IReadOnlyList<ConversionRoute> Routes)
{
    /// <summary>Targets offered for a given source format, in wheel order. The source format itself is never a target.</summary>
    public IEnumerable<string> TargetsFor(string sourceFormatId) => ConvertTargets.Where(t => t != sourceFormatId);

    /// <summary>All routes that can convert <paramref name="from"/> to <paramref name="to"/>, in priority order.</summary>
    public IEnumerable<ConversionRoute> RoutesFor(string from, string to) => Routes.Where(r => r.Matches(from, to));
}

/// <summary>An entry of the Actions wheel (Alt), valid for any file, folder or mixed selection.</summary>
public sealed record ActionEntry(string Id);
