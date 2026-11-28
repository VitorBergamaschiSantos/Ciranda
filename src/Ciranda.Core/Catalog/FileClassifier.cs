namespace Ciranda.Core.Catalog;

/// <summary>Result of classifying one dropped item.</summary>
/// <param name="Path">Full path (or the virtual file name for virtual drops).</param>
/// <param name="IsDirectory">True for folders (directory bundles like RTFD are reported as files of their format).</param>
/// <param name="Format">Detected format, or null when the extension is not in the catalog.</param>
/// <param name="Category">Input category, or null when the format is unknown or target-only.</param>
public sealed record ClassifiedItem(string Path, bool IsDirectory, FileFormat? Format, Category? Category);

/// <summary>Maps paths to catalog formats by extension (compound extensions such as ".tar.gz" win over ".gz").</summary>
public static class FileClassifier
{
    // Longest extensions first so "tar.gz" is tested before "gz".
    private static readonly (string Suffix, FileFormat Format)[] SuffixTable =
        FormatCatalog.Formats
            .SelectMany(f => f.Extensions.Select(e => ("." + e, f)))
            .OrderByDescending(t => t.Item1.Length)
            .ToArray();

    /// <summary>Finds the format of a file name purely by its extension.</summary>
    public static FileFormat? FormatOf(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return null;
        }

        string name = System.IO.Path.GetFileName(fileName.TrimEnd('\\', '/'));
        foreach (var (suffix, format) in SuffixTable)
        {
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return format;
            }
        }

        return null;
    }

    /// <summary>Classifies a path that exists on disk (checks whether it is a directory).</summary>
    public static ClassifiedItem Classify(string path)
    {
        bool isDir = Directory.Exists(path);
        return Classify(path, isDir);
    }

    /// <summary>Classifies a path when the caller already knows whether it is a directory (virtual files, tests).</summary>
    public static ClassifiedItem Classify(string path, bool isDirectory)
    {
        var format = FormatOf(path);
        if (isDirectory)
        {
            // Only directory bundles (e.g. RTFD) are files from the user's point of view.
            if (format is { IsDirectoryBundle: true })
            {
                return new ClassifiedItem(path, false, format, FormatCatalog.CategoryOfInput(format.Id));
            }

            return new ClassifiedItem(path, true, null, null);
        }

        if (format is { IsDirectoryBundle: true })
        {
            // A plain file named "*.rtfd" is not a bundle.
            return new ClassifiedItem(path, false, null, null);
        }

        return new ClassifiedItem(path, false, format, format is null ? null : FormatCatalog.CategoryOfInput(format.Id));
    }

    /// <summary>
    /// Strips the catalog extension from a file name ("backup.tar.gz" → "backup", "foto.JPG" → "foto").
    /// Unknown extensions fall back to <see cref="System.IO.Path.GetFileNameWithoutExtension(string)"/>.
    /// </summary>
    public static string BaseName(string path)
    {
        string name = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
        foreach (var (suffix, _) in SuffixTable)
        {
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return name[..^suffix.Length];
            }
        }

        return System.IO.Path.GetFileNameWithoutExtension(name);
    }
}
