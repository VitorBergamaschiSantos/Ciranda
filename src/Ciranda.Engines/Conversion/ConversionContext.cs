using Ciranda.Core.Catalog;
using Ciranda.Core.Localization;
using Ciranda.Core.Output;
using Ciranda.Core.Settings;

namespace Ciranda.Engines.Conversion;

/// <summary>Where outputs go and how they are named. Creates atomic outputs that are cleaned up on failure.</summary>
public sealed class OutputPlan
{
    public OutputPlan(string directory, ConflictStyle style, string? note = null)
    {
        Directory = directory;
        Style = style;
        Note = note;
    }

    public string Directory { get; }

    public ConflictStyle Style { get; }

    /// <summary>Message for the user when the plan deviates (e.g. fell back to Downloads).</summary>
    public string? Note { get; }

    /// <summary>Reserves "name.ext" (or "name (2).ext") in the output folder and returns its atomic writer.</summary>
    public AtomicFile NewFile(string baseName, string extension) =>
        AtomicFile.Create(OutputNamer.ResolveFile(Directory, baseName, extension, Style), Style);

    public AtomicDirectory NewDirectory(string name) =>
        AtomicDirectory.Create(OutputNamer.ResolveDirectory(Directory, name, Style), Style);

    /// <summary>
    /// Picks the output folder: the explicit one, else the input's folder. If that folder is not writable
    /// (read-only media, protected folder) the result goes to Downloads and <see cref="Note"/> says so.
    /// </summary>
    public static OutputPlan For(string inputPath, string? explicitDirectory, ConflictStyle style)
    {
        string preferred = explicitDirectory ?? Path.GetDirectoryName(Path.GetFullPath(inputPath.TrimEnd('\\', '/')))!;
        if (IsWritable(preferred))
        {
            return new OutputPlan(preferred, style);
        }

        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        System.IO.Directory.CreateDirectory(downloads);
        return new OutputPlan(downloads, style, L.Format("Note_ReadOnlyFallback", downloads));
    }

    private static bool IsWritable(string directory)
    {
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            string probe = Path.Combine(directory, $".ciranda-probe-{Guid.NewGuid():N}");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}

/// <summary>Everything a converter needs for one input file.</summary>
public sealed class ConversionContext
{
    public required string InputPath { get; init; }

    public required string FromFormat { get; init; }

    public required string ToFormat { get; init; }

    public required Category Category { get; init; }

    public required ConversionRoute Route { get; init; }

    public required OutputPlan Output { get; init; }

    public required QualitySettings Quality { get; init; }

    /// <summary>Progress of this file in [0,1].</summary>
    public required Action<double?, string?> Report { get; init; }

    /// <summary>Options chosen for this conversion (see <see cref="Core.Jobs.ConvertOperation.Options"/>).</summary>
    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();

    /// <summary>Messages for the user that do not stop the job ("o layout pode mudar").</summary>
    public List<string> Notes { get; } = [];

    public string Option(string key, string fallback) => Options.TryGetValue(key, out var v) ? v : fallback;

    public string BaseName => FileClassifier.BaseName(InputPath);

    public string TargetExtension => FormatCatalog.GetFormat(ToFormat).PrimaryExtension;

    public string FileName => Path.GetFileName(InputPath.TrimEnd('\\', '/'));
}

/// <summary>Implements one or more catalog routes for a category.</summary>
public interface IConverter
{
    /// <summary>True when this converter implements <paramref name="routeName"/> of <paramref name="category"/>.</summary>
    bool Supports(Category category, string routeName);

    /// <summary>Converts one input and returns the committed output path(s).</summary>
    Task<IReadOnlyList<string>> ConvertAsync(ConversionContext context, CancellationToken cancellationToken);
}
