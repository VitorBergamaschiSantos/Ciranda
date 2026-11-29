using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Output;

namespace Ciranda.Engines.Actions;

/// <summary>
/// "Mover": moves files and folders into a destination folder. Name conflicts get "nome (2)". Within a volume
/// it is a rename; across volumes it copies to a temporary name in the destination, renames it into place and
/// only then deletes the source, so a failure or cancellation never loses data.
/// </summary>
public static class FileMover
{
    private const int BufferSize = 1024 * 1024;

    /// <param name="forceCopy">Tests: behave as if the destination were on another volume.</param>
    public static async Task<IReadOnlyList<string>> MoveAsync(IReadOnlyList<string> inputs, string destination, IJobContext progress, CancellationToken ct,
        ConflictStyle conflicts = ConflictStyle.Parenthesized, bool forceCopy = false)
    {
        destination = Path.GetFullPath(destination);
        if (!Directory.Exists(destination))
        {
            throw new CirandaException(L.Format("Error_FolderMissing", destination), filePath: destination);
        }

        var sources = inputs.Select(i => Path.GetFullPath(i.TrimEnd('\\', '/'))).ToList();
        foreach (var source in sources)
        {
            if (!File.Exists(source) && !Directory.Exists(source))
            {
                throw new CirandaException(L.Format("Error_NotFound", Path.GetFileName(source)), filePath: source);
            }

            if (Directory.Exists(source) && IsSameOrInside(destination, source))
            {
                throw new CirandaException(L.Format("Error_MoveIntoItself", Path.GetFileName(source)), filePath: source);
            }
        }

        long total = Math.Max(1, sources.Sum(SizeOf));
        long done = 0;
        var outputs = new List<string>();
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            string parent = Path.GetDirectoryName(source)!;
            if (string.Equals(parent.TrimEnd('\\'), destination.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                outputs.Add(source); // already there
                done += SizeOf(source);
                continue;
            }

            bool isDirectory = Directory.Exists(source);
            string name = Path.GetFileName(source);
            string target = isDirectory
                ? OutputNamer.ResolveDirectory(destination, name, conflicts)
                : OutputNamer.ResolveFile(destination, Path.GetFileNameWithoutExtension(name), Path.GetExtension(name).TrimStart('.'), conflicts);
            bool sameVolume = !forceCopy && string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase);
            progress.Report((double)done / total, name);
            try
            {
                if (sameVolume)
                {
                    if (isDirectory)
                    {
                        Directory.Move(source, target);
                    }
                    else
                    {
                        File.Move(source, target);
                    }

                    done += SizeOf(target);
                }
                else
                {
                    long before = done;
                    await CopyThenDeleteAsync(source, target, isDirectory, copied =>
                    {
                        done = before + copied;
                        progress.Report((double)done / total, name);
                    }, ct).ConfigureAwait(false);
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new CirandaException(L.Format("Error_AccessDenied", name), ex.Message, source, ex);
            }
            catch (IOException ex) when (ex is not FileNotFoundException)
            {
                throw new CirandaException(L.Format("Error_InUse", name), ex.Message, source, ex);
            }

            outputs.Add(target);
        }

        progress.Report(1);
        return outputs;
    }

    private static bool IsSameOrInside(string path, string folder)
    {
        string a = path.TrimEnd('\\') + "\\";
        string b = folder.TrimEnd('\\') + "\\";
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
    }

    private static long SizeOf(string path) =>
        File.Exists(path) ? new FileInfo(path).Length
        : Directory.Exists(path) ? new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
        : 0;

    private static async Task CopyThenDeleteAsync(string source, string target, bool isDirectory, Action<long> copied, CancellationToken ct)
    {
        string temp = Path.Combine(Path.GetDirectoryName(target)!, $".ciranda-{Guid.NewGuid():N}" + (isDirectory ? string.Empty : ".tmp"));
        try
        {
            long count = 0;
            if (isDirectory)
            {
                Directory.CreateDirectory(temp);
                var root = new DirectoryInfo(source);
                foreach (var dir in root.EnumerateDirectories("*", SearchOption.AllDirectories))
                {
                    Directory.CreateDirectory(Path.Combine(temp, Path.GetRelativePath(source, dir.FullName)));
                }

                foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    long start = count;
                    await CopyFileAsync(file.FullName, Path.Combine(temp, Path.GetRelativePath(source, file.FullName)), n => copied(start + n), ct).ConfigureAwait(false);
                    count += file.Length;
                }

                Directory.Move(temp, target);
            }
            else
            {
                await CopyFileAsync(source, temp, copied, ct).ConfigureAwait(false);
                File.Move(temp, target);
            }
        }
        catch
        {
            Cleanup(temp);
            throw;
        }

        // The copy is complete and in place: only now remove the original.
        if (isDirectory)
        {
            Directory.Delete(source, recursive: true);
        }
        else
        {
            File.Delete(source);
        }
    }

    private static async Task CopyFileAsync(string from, string to, Action<long> copied, CancellationToken ct)
    {
        await using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan | FileOptions.Asynchronous))
        await using (var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous))
        {
            var buffer = new byte[BufferSize];
            long total = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                total += read;
                copied(total);
            }
        }

        var info = new FileInfo(from);
        File.SetCreationTimeUtc(to, info.CreationTimeUtc);
        File.SetLastWriteTimeUtc(to, info.LastWriteTimeUtc);
        File.SetAttributes(to, info.Attributes & ~FileAttributes.ReadOnly);
    }

    private static void Cleanup(string temp)
    {
        try
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, recursive: true);
            }
            else if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
