using System.Globalization;
using Ciranda.Core.Catalog;
using Ciranda.Core.Localization;

namespace Ciranda.Core.Output;

public enum ConflictStyle
{
    /// <summary>foto (2).png</summary>
    Parenthesized,

    /// <summary>foto_2.png</summary>
    Underscore,

    /// <summary>foto 2026-11-28 17.59.03.png</summary>
    Timestamp,
}

/// <summary>Builds output names next to the original and resolves name conflicts. Never returns an existing path.</summary>
public static class OutputNamer
{
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    /// <summary>"foto" + "comprimida" → "foto (comprimida)".</summary>
    public static string WithSuffix(string baseName, string? suffix) =>
        string.IsNullOrWhiteSpace(suffix) ? baseName : $"{baseName} ({suffix})";

    /// <summary>The gendered suffix of a tool for a category ("comprimida" for images, "comprimido" for videos).</summary>
    public static string ToolSuffix(string toolId, Category category)
    {
        var gender = FormatCatalog.GetCategory(category).Gender;
        string gendered = $"Suffix_{toolId}_{(gender == Gender.Feminine ? "F" : "M")}";
        return L.TryGet(gendered) ?? L.Get($"Suffix_{toolId}");
    }

    /// <summary>Returns a file path in <paramref name="directory"/> that does not exist yet.</summary>
    /// <param name="extension">Extension without the dot (may be compound, e.g. "tar.gz").</param>
    public static string ResolveFile(string directory, string baseName, string extension, ConflictStyle style = ConflictStyle.Parenthesized,
        Func<string, bool>? exists = null, DateTime? now = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        baseName = SanitizeFileName(baseName);
        string ext = string.IsNullOrEmpty(extension) ? string.Empty : "." + extension.TrimStart('.');
        string candidate = Path.Combine(directory, baseName + ext);
        if (!exists(candidate))
        {
            return candidate;
        }

        if (style == ConflictStyle.Timestamp)
        {
            string stamp = (now ?? DateTime.Now).ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture);
            candidate = Path.Combine(directory, $"{baseName} {stamp}{ext}");
            if (!exists(candidate))
            {
                return candidate;
            }
        }

        for (int n = 2; n < 100_000; n++)
        {
            string numbered = style == ConflictStyle.Underscore ? $"{baseName}_{n}" : $"{baseName} ({n})";
            candidate = Path.Combine(directory, numbered + ext);
            if (!exists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException($"Could not find a free name for '{baseName}{ext}' in '{directory}'.");
    }

    /// <summary>Returns a directory path in <paramref name="parent"/> that does not exist yet.</summary>
    public static string ResolveDirectory(string parent, string name, ConflictStyle style = ConflictStyle.Parenthesized,
        Func<string, bool>? exists = null) =>
        ResolveFile(parent, name, string.Empty, style, exists);

    /// <summary>Replaces characters that are invalid in file names and trims trailing dots/spaces (invalid on Windows).</summary>
    public static string SanitizeFileName(string name)
    {
        var chars = name.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(InvalidNameChars, chars[i]) >= 0)
            {
                chars[i] = '_';
            }
        }

        string result = new string(chars).TrimEnd('.', ' ');
        return result.Length == 0 ? "_" : result;
    }

    /// <summary>Name for outputs built from several inputs: "foto (e mais 3)".</summary>
    public static string MultiBaseName(IReadOnlyList<string> inputs)
    {
        string first = FileClassifier.BaseName(inputs[0]);
        return inputs.Count == 1 ? first : WithSuffix(first, L.Format("Suffix_andMore", inputs.Count - 1));
    }
}
