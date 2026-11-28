using System.Security.Cryptography;

namespace Ciranda.Core.Output;

/// <summary>
/// Writes an output atomically: the engine writes to a hidden temporary file in the same folder and the
/// result is renamed to the final name only on <see cref="Commit"/>. Disposing without committing deletes
/// the temporary file, so errors and cancellations never leave partial outputs behind.
/// </summary>
/// <remarks>The temp name keeps the real extension last because FFmpeg and others infer the format from it.</remarks>
public sealed class AtomicFile : IDisposable
{
    private bool _committed;

    private AtomicFile(string finalPath, string tempPath, ConflictStyle style)
    {
        FinalPath = finalPath;
        TempPath = tempPath;
        Style = style;
    }

    /// <summary>The intended final path (may change at commit if another file appeared meanwhile).</summary>
    public string FinalPath { get; private set; }

    /// <summary>Path the engine must write to.</summary>
    public string TempPath { get; }

    public ConflictStyle Style { get; }

    public static AtomicFile Create(string finalPath, ConflictStyle style = ConflictStyle.Parenthesized)
    {
        string dir = Path.GetDirectoryName(finalPath) ?? throw new ArgumentException("Path has no directory.", nameof(finalPath));
        Directory.CreateDirectory(dir);
        string name = Path.GetFileName(finalPath);
        string ext = Path.GetExtension(name);
        string stem = name[..^ext.Length];
        string temp = Path.Combine(dir, $".{stem}.ciranda-{RandomToken()}.tmp{ext}");
        return new AtomicFile(finalPath, temp, style);
    }

    /// <summary>Moves the temp file to its final name, resolving a conflict that appeared during the conversion.</summary>
    /// <returns>The path actually written.</returns>
    public string Commit()
    {
        ObjectDisposedException.ThrowIf(_committed, this);
        if (!File.Exists(TempPath))
        {
            throw new FileNotFoundException("The engine did not produce an output file.", TempPath);
        }

        File.SetAttributes(TempPath, File.GetAttributes(TempPath) & ~FileAttributes.Hidden);
        string dir = Path.GetDirectoryName(FinalPath)!;
        string ext = OutputPathParts.Extension(FinalPath);
        string stem = OutputPathParts.Stem(FinalPath);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                File.Move(TempPath, FinalPath, overwrite: false);
                _committed = true;
                return FinalPath;
            }
            catch (IOException) when (File.Exists(FinalPath) || Directory.Exists(FinalPath))
            {
                FinalPath = OutputNamer.ResolveFile(dir, stem, ext, Style);
            }
        }

        throw new IOException($"Could not commit '{FinalPath}'.");
    }

    public void Dispose()
    {
        if (!_committed)
        {
            TempCleanup.DeleteFile(TempPath);
        }

        _committed = true;
    }

    internal static string RandomToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
}

/// <summary>Same as <see cref="AtomicFile"/> for outputs that are folders (pages, slides, extracted archives).</summary>
public sealed class AtomicDirectory : IDisposable
{
    private bool _committed;

    private AtomicDirectory(string finalPath, string tempPath, ConflictStyle style)
    {
        FinalPath = finalPath;
        TempPath = tempPath;
        Style = style;
    }

    public string FinalPath { get; private set; }

    public string TempPath { get; }

    public ConflictStyle Style { get; }

    public static AtomicDirectory Create(string finalPath, ConflictStyle style = ConflictStyle.Parenthesized)
    {
        string parent = Path.GetDirectoryName(finalPath) ?? throw new ArgumentException("Path has no parent.", nameof(finalPath));
        Directory.CreateDirectory(parent);
        string temp = Path.Combine(parent, $".{Path.GetFileName(finalPath)}.ciranda-{AtomicFile.RandomToken()}.tmp");
        var info = Directory.CreateDirectory(temp);
        info.Attributes |= FileAttributes.Hidden;
        return new AtomicDirectory(finalPath, temp, style);
    }

    public string Commit()
    {
        ObjectDisposedException.ThrowIf(_committed, this);
        var info = new DirectoryInfo(TempPath);
        info.Attributes &= ~FileAttributes.Hidden;
        string parent = Path.GetDirectoryName(FinalPath)!;
        string name = Path.GetFileName(FinalPath);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (File.Exists(FinalPath) || Directory.Exists(FinalPath))
            {
                FinalPath = OutputNamer.ResolveDirectory(parent, name, Style);
            }

            try
            {
                Directory.Move(TempPath, FinalPath);
                _committed = true;
                return FinalPath;
            }
            catch (IOException) when (File.Exists(FinalPath) || Directory.Exists(FinalPath))
            {
                // Lost a race with another writer; resolve again.
            }
        }

        throw new IOException($"Could not commit '{FinalPath}'.");
    }

    public void Dispose()
    {
        if (!_committed)
        {
            TempCleanup.DeleteDirectory(TempPath);
        }

        _committed = true;
    }
}

/// <summary>Splits output paths keeping compound extensions intact ("x.tar.gz" → "x" + "tar.gz").</summary>
public static class OutputPathParts
{
    public static string Extension(string path)
    {
        string name = Path.GetFileName(path);
        if (name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            return "tar.gz";
        }

        return Path.GetExtension(name).TrimStart('.');
    }

    public static string Stem(string path)
    {
        string name = Path.GetFileName(path);
        string ext = Extension(path);
        return ext.Length == 0 ? name : name[..^(ext.Length + 1)];
    }
}

internal static class TempCleanup
{
    public static void DeleteFile(string path)
    {
        for (int i = 0; i < 10; i++)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }

                return;
            }
            catch (IOException)
            {
                Thread.Sleep(50 * (i + 1)); // a just-killed child process may still hold the handle
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(50 * (i + 1));
            }
        }
    }

    public static void DeleteDirectory(string path)
    {
        for (int i = 0; i < 10; i++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    {
                        File.SetAttributes(f, FileAttributes.Normal);
                    }

                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (IOException)
            {
                Thread.Sleep(50 * (i + 1));
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(50 * (i + 1));
            }
        }
    }
}
