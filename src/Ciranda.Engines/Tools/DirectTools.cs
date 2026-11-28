using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Output;
using Ciranda.Engines.Archives;
using Ciranda.Engines.Conversion;
using Ciranda.Engines.Images;
using Ciranda.Engines.Media;

namespace Ciranda.Engines.Tools;

/// <summary>Video Mute (stream copy without audio) and Audio Channels (mono ↔ stereo).</summary>
public sealed class MediaDirectTools : IToolRunner
{
    private readonly Ffmpeg _ffmpeg;

    public MediaDirectTools(Ffmpeg ffmpeg) => _ffmpeg = ffmpeg;

    public bool Supports(Category category, string toolId) =>
        (category == Category.Video && toolId == FormatCatalog.ToolIds.Mute) || (category == Category.Audio && toolId == FormatCatalog.ToolIds.Channels);

    public async Task<JobResult> RunAsync(ToolRequest request, CancellationToken ct)
    {
        var outputs = new List<string>();
        int n = request.Inputs.Count;
        for (int i = 0; i < n; i++)
        {
            string input = request.Inputs[i];
            int index = i;
            void Report(double? p) => request.Report((index + (p ?? 0)) / n, Path.GetFileName(input));
            var info = await _ffmpeg.ProbeAsync(input, ct).ConfigureAwait(false);
            var format = FileClassifier.FormatOf(input)!;
            var plan = request.PlanFor(input);
            string baseName = FileClassifier.BaseName(input);
            List<string> args;
            string suffix;
            if (request.Operation.ToolId == FormatCatalog.ToolIds.Mute)
            {
                if (info.Video is null)
                {
                    throw new CirandaException(L.Get("Error_NoVideo"), filePath: input);
                }

                // No re-encode: copy the video bitstream, drop every audio track.
                args = ["-i", input, "-map", "0:v:0", "-map", "0:s?", "-c", "copy", "-an", "-map_metadata", "0"];
                suffix = OutputNamer.ToolSuffix(FormatCatalog.ToolIds.Mute, request.Category);
            }
            else
            {
                if (info.Audio is null)
                {
                    throw new CirandaException(L.Get("Error_NoAudio"), filePath: input);
                }

                bool toStereo = info.Audio.Channels == 1;
                args = ["-i", input];
                args.AddRange(MediaArgs.Encode(format.Id, info, request.Settings.Quality));
                // Mono → stereo duplicates the channel on both sides; stereo → mono averages them.
                args.InsertRange(args.IndexOf("-map_metadata"), ["-ac", toStereo ? "2" : "1"]);
                suffix = L.Get(toStereo ? "Suffix_stereo" : "Suffix_mono");
            }

            using var output = plan.NewFile(OutputNamer.WithSuffix(baseName, suffix), format.PrimaryExtension);
            args.Add(output.TempPath);
            await _ffmpeg.RunAsync(args, info.Duration, Report, input, ct).ConfigureAwait(false);
            outputs.Add(output.Commit());
        }

        return new JobResult(outputs);
    }
}

/// <summary>Archive Extract: into a folder next to the archive, with zip-slip and zip-bomb protection.</summary>
public sealed class ArchiveExtractTool : IToolRunner
{
    public bool Supports(Category category, string toolId) => category == Category.Archive && toolId == FormatCatalog.ToolIds.Extract;

    public Task<JobResult> RunAsync(ToolRequest request, CancellationToken ct) => Task.Run(() =>
    {
        var outputs = new List<string>();
        long limit = request.Settings.Performance.ArchiveMaxUncompressedMegabytes * 1024 * 1024;
        foreach (var input in request.Inputs)
        {
            var format = FileClassifier.FormatOf(input)!;
            var plan = request.PlanFor(input);
            using var folder = plan.NewDirectory(FileClassifier.BaseName(input));
            string root = Path.GetFullPath(folder.TempPath) + Path.DirectorySeparatorChar;
            ArchiveIO.Read(input, format.Id, limit, (item, data) =>
            {
                string target = Path.GetFullPath(Path.Combine(root, item.Name.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    throw new CirandaException(L.Format("Error_ZipSlip", Path.GetFileName(input)), $"Entry escapes destination: {item.Name}");
                }

                if (item.IsDirectory)
                {
                    Directory.CreateDirectory(target);
                    return;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    data!.CopyTo(file);
                }

                if (item.Modified is { } m)
                {
                    File.SetLastWriteTime(target, m);
                }

                request.Report(null, item.Name);
            }, ct);
            outputs.Add(folder.Commit());
        }

        return new JobResult(outputs);
    }, ct);
}

/// <summary>Images → one PDF (Create PDF, multi-file).</summary>
public sealed class CreatePdfTool : IToolRunner
{
    public bool Supports(Category category, string toolId) => category == Category.Image && toolId == FormatCatalog.ToolIds.CreatePdf;

    public Task<JobResult> RunAsync(ToolRequest request, CancellationToken ct) => Task.Run(() =>
    {
        var plan = request.PlanFor(request.Inputs[0]);
        using var output = plan.NewFile(OutputNamer.MultiBaseName(request.Inputs), "pdf");
        ImagePdf.Write(request.Inputs, output.TempPath, request.Settings.Quality, p => request.Report(p, null), ct);
        return new JobResult([output.Commit()]);
    }, ct);
}
