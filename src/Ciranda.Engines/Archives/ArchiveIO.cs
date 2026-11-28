using System.Formats.Tar;
using System.IO.Compression;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Engines.Conversion;
using SharpCompress.Archives;
using SharpCompress.Readers;

namespace Ciranda.Engines.Archives;

/// <summary>An archive member with a normalised, validated relative path ("dir/file.txt").</summary>
public sealed record ArchiveItem(string Name, bool IsDirectory, long Size, DateTime? Modified);

/// <summary>
/// Reads ZIP/TAR/GZIP/RAR/7Z (SharpCompress) and writes ZIP/TAR/TAR.GZ (BCL), streaming entry by entry.
/// Every name is checked against zip-slip (absolute paths, "..") and the total uncompressed size against a
/// configurable limit (zip bombs), before anything reaches the disk.
/// </summary>
public static class ArchiveIO
{
    public static void Read(string path, string formatId, long maxTotalBytes, Action<ArchiveItem, Stream?> onEntry, CancellationToken ct)
    {
        long total = 0;
        string fileName = Path.GetFileName(path);
        using var file = File.OpenRead(path);
        IReader reader;
        IArchive? archive = null;
        try
        {
            if (formatId == "7z")
            {
                archive = ArchiveFactory.OpenArchive(file, new ReaderOptions());
                reader = archive.ExtractAllEntries();
            }
            else
            {
                reader = ReaderFactory.OpenReader(file, new ReaderOptions());
            }
        }
        catch (Exception ex) when (ex is not CirandaException and not OperationCanceledException)
        {
            archive?.Dispose();
            throw Corrupt(path, formatId, ex);
        }

        using (archive)
        using (reader)
        {
            try
            {
                while (reader.MoveToNextEntry())
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = reader.Entry;
                    if (entry.IsEncrypted)
                    {
                        throw new CirandaException(L.Format("Error_Password", fileName), filePath: path);
                    }

                    string rawName = string.IsNullOrEmpty(entry.Key) ? DefaultInnerName(path) : entry.Key;
                    string name = NormalizeName(rawName, fileName);
                    if (entry.IsDirectory)
                    {
                        Consume(() => onEntry(new ArchiveItem(name.TrimEnd('/') + "/", true, 0, entry.LastModifiedTime), null));
                        continue;
                    }

                    if (entry.Size > 0 && total + entry.Size > maxTotalBytes)
                    {
                        throw Bomb(fileName, maxTotalBytes);
                    }

                    using var data = reader.OpenEntryStream();
                    using var counted = new LimitedReadStream(data, maxTotalBytes - total, () => Bomb(fileName, maxTotalBytes));
                    Consume(() => onEntry(new ArchiveItem(name, false, entry.Size, entry.LastModifiedTime), counted));
                    // Drain whatever the consumer did not read so the counter and the reader stay in sync.
                    counted.CopyTo(Stream.Null);
                    total += counted.BytesRead;
                }
            }
            catch (ConsumerException consumer)
            {
                // Failures while *writing* (disk full, access denied) keep their own meaning.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(consumer.InnerException!);
            }
            catch (Exception ex) when (ex is not CirandaException and not OperationCanceledException)
            {
                throw Corrupt(path, formatId, ex);
            }
        }
    }

    /// <summary>
    /// Runs the consumer callback. Its exceptions are wrapped so they are not mistaken for a corrupt archive,
    /// except our own errors (zip-bomb limit hit while the consumer reads) which pass through unchanged.
    /// </summary>
    private static void Consume(Action callback)
    {
        try
        {
            callback();
        }
        catch (Exception ex) when (ex is not CirandaException and not OperationCanceledException and not SourceReadException)
        {
            throw new ConsumerException(ex);
        }
    }

    private sealed class ConsumerException(Exception inner) : Exception(inner.Message, inner);

    /// <summary>A failure reading the archive itself (truncated or corrupt data), even when it surfaces inside the consumer.</summary>
    private sealed class SourceReadException(Exception inner) : Exception(inner.Message, inner);

    /// <summary>Writes a ZIP, TAR or TAR.GZ from entries produced by <paramref name="produce"/>.</summary>
    public static void Write(string outputPath, string targetFormat, Action<Action<ArchiveItem, Stream?>> produce)
    {
        using var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        switch (targetFormat)
        {
            case "zip":
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    produce((item, data) =>
                    {
                        var entry = zip.CreateEntry(item.Name, item.IsDirectory ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                        if (item.Modified is { } m && m.Year >= 1980)
                        {
                            entry.LastWriteTime = m;
                        }

                        if (data is not null)
                        {
                            using var target = entry.Open();
                            data.CopyTo(target);
                        }
                    });
                }

                break;
            case "tar":
                WriteTar(output, produce);
                break;
            case "gzip":
                using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
                {
                    WriteTar(gzip, produce);
                }

                break;
            default:
                throw new NotSupportedException($"Archive target '{targetFormat}'.");
        }
    }

    private static void WriteTar(Stream output, Action<Action<ArchiveItem, Stream?>> produce)
    {
        using var tar = new TarWriter(output, TarEntryFormat.Pax, leaveOpen: true);
        produce((item, data) =>
        {
            var entry = new PaxTarEntry(item.IsDirectory ? TarEntryType.Directory : TarEntryType.RegularFile, item.Name);
            if (item.Modified is { } m)
            {
                entry.ModificationTime = new DateTimeOffset(DateTime.SpecifyKind(m, m.Kind == DateTimeKind.Unspecified ? DateTimeKind.Local : m.Kind));
            }

            if (data is null)
            {
                tar.WriteEntry(entry);
                return;
            }

            // TarWriter needs a seekable stream to know the size; spill large entries to a temp file.
            using var buffer = SeekableCopy(data);
            entry.DataStream = buffer;
            tar.WriteEntry(entry);
        });
    }

    private static Stream SeekableCopy(Stream data)
    {
        var memory = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = data.Read(chunk, 0, chunk.Length)) > 0)
        {
            memory.Write(chunk, 0, read);
            if (memory.Length > 64L * 1024 * 1024)
            {
                string temp = Path.Combine(Path.GetTempPath(), $"ciranda-tar-{Guid.NewGuid():N}.tmp");
                var file = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
                memory.Position = 0;
                memory.CopyTo(file);
                memory.Dispose();
                data.CopyTo(file);
                file.Position = 0;
                return file;
            }
        }

        memory.Position = 0;
        return memory;
    }

    /// <summary>
    /// Normalises separators and rejects anything that could escape the destination folder
    /// (absolute paths, drive letters, UNC paths, "..") — the zip-slip guard.
    /// </summary>
    public static string NormalizeName(string raw, string archiveName)
    {
        string name = raw.Replace('\\', '/');
        while (name.StartsWith("./", StringComparison.Ordinal))
        {
            name = name[2..];
        }

        bool absolute = name.StartsWith('/') || (name.Length >= 2 && name[1] == ':');
        var segments = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (absolute || segments.Length == 0 || segments.Any(s => s is ".." or "."))
        {
            throw new CirandaException(L.Format("Error_ZipSlip", archiveName), $"Unsafe entry name: {raw}");
        }

        var invalid = Path.GetInvalidFileNameChars();
        return string.Join('/', segments.Select(s => new string(s.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray()).TrimEnd('.', ' ')))
            + (name.EndsWith('/') ? "/" : string.Empty);
    }

    /// <summary>A plain ".gz" holds one unnamed file: "log.txt.gz" → "log.txt".</summary>
    private static string DefaultInnerName(string path)
    {
        string name = Path.GetFileName(path);
        return name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name + ".data";
    }

    private static CirandaException Bomb(string fileName, long limit) =>
        new(L.Format("Error_ZipBomb", fileName, Media.MediaArgs.FormatSize(limit)));

    private static CirandaException Corrupt(string path, string formatId, Exception ex)
    {
        string label = FormatCatalog.TryGetFormat(formatId, out var f) ? f.Label : formatId.ToUpperInvariant();
        return new CirandaException(L.Format("Error_Corrupt", Path.GetFileName(path), label), ex.Message, path, ex);
    }

    /// <summary>Counts bytes and fails once the remaining budget is exceeded.</summary>
    private sealed class LimitedReadStream(Stream inner, long budget, Func<Exception> onExceeded) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read;
            try
            {
                read = inner.Read(buffer, offset, count);
            }
            catch (Exception ex) when (ex is not CirandaException and not OperationCanceledException)
            {
                throw new SourceReadException(ex);
            }

            BytesRead += read;
            if (BytesRead > budget)
            {
                throw onExceeded();
            }

            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>ZIP/TAR/GZIP/RAR/7Z → ZIP/TAR/GZIP (tar.gz), re-packed entry by entry.</summary>
public sealed class ArchiveConverter : IConverter
{
    private readonly Func<long> _maxBytes;

    public ArchiveConverter(Func<long> maxUncompressedBytes) => _maxBytes = maxUncompressedBytes;

    public bool Supports(Category category, string routeName) => category == Category.Archive && routeName == "sharpcompress";

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionContext context, CancellationToken ct) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            using var output = context.Output.NewFile(context.BaseName, context.TargetExtension);
            ArchiveIO.Write(output.TempPath, context.ToFormat, emit =>
                ArchiveIO.Read(context.InputPath, context.FromFormat, _maxBytes(), (item, data) =>
                {
                    emit(item, data);
                    context.Report(null, item.Name);
                }, ct));
            ct.ThrowIfCancellationRequested();
            context.Report(1, null);
            return [output.Commit()];
        }, ct);
}
