using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Output;
using Ciranda.Core.Settings;
using Ciranda.Core.Tools;
using Ciranda.Engines.Conversion;
using Ciranda.Engines.Documents;
using Ciranda.Engines.Media;

namespace Ciranda.Engines.Tools;

/// <summary>
/// Video and audio tools on FFmpeg: Compress, Metadata, Trim, Crop, Speed, Frame, Split, Redact, Normalize,
/// Visualize, Beep and Join. (Mute and Channels are in <see cref="MediaDirectTools"/>.)
/// </summary>
public sealed partial class MediaToolRunner : IToolRunner
{
    private static readonly HashSet<string> VideoTools =
    [
        FormatCatalog.ToolIds.Compress, FormatCatalog.ToolIds.Metadata, FormatCatalog.ToolIds.Trim, FormatCatalog.ToolIds.Crop,
        FormatCatalog.ToolIds.Speed, FormatCatalog.ToolIds.Frame, FormatCatalog.ToolIds.Split, FormatCatalog.ToolIds.Redact,
        FormatCatalog.ToolIds.JoinVideos,
    ];

    private static readonly HashSet<string> AudioTools =
    [
        FormatCatalog.ToolIds.Compress, FormatCatalog.ToolIds.Metadata, FormatCatalog.ToolIds.Trim, FormatCatalog.ToolIds.Normalize,
        FormatCatalog.ToolIds.Visualize, FormatCatalog.ToolIds.Beep,
    ];

    private readonly Ffmpeg _ffmpeg;

    public MediaToolRunner(Ffmpeg ffmpeg) => _ffmpeg = ffmpeg;

    public bool Supports(Category category, string toolId) =>
        (category == Category.Video && VideoTools.Contains(toolId)) || (category == Category.Audio && AudioTools.Contains(toolId));

    public async Task<JobResult> RunAsync(ToolRequest request, CancellationToken ct)
    {
        var op = request.Operation;
        if (op.ToolId == FormatCatalog.ToolIds.JoinVideos)
        {
            return new JobResult([await JoinAsync(request, ct).ConfigureAwait(false)]);
        }

        var outputs = new List<string>();
        int n = request.Inputs.Count;
        for (int i = 0; i < n; i++)
        {
            string input = request.Inputs[i];
            int index = i;
            void Report(double? p) => request.Report((index + (p ?? 0)) / n, Path.GetFileName(input));
            var info = await _ffmpeg.ProbeAsync(input, ct).ConfigureAwait(false);
            var job = new MediaJob(input, FileClassifier.FormatOf(input)!.Id, info, request, Report);
            outputs.Add(op.ToolId switch
            {
                FormatCatalog.ToolIds.Compress => request.Category == Category.Video
                    ? await CompressVideoAsync(job, op.Options as CompressVideoOptions ?? new CompressVideoOptions(), ct).ConfigureAwait(false)
                    : await CompressAudioAsync(job, op.Options as CompressAudioOptions ?? new CompressAudioOptions(), ct).ConfigureAwait(false),
                FormatCatalog.ToolIds.Metadata => await MetadataAsync(job, op.Options as MetadataOptions ?? MetadataOptions.Strip, ct).ConfigureAwait(false),
                FormatCatalog.ToolIds.Trim => await TrimAsync(job, Required<TrimOptions>(op), ct).ConfigureAwait(false),
                FormatCatalog.ToolIds.Crop => await CropAsync(job, Required<CropOptions>(op), ct).ConfigureAwait(false),
                FormatCatalog.ToolIds.Speed => await SpeedAsync(job, Required<SpeedOptions>(op), ct).ConfigureAwait(false),
                FormatCatalog.ToolIds.Frame => await FramesAsync(job, Required<FrameOptions>(op), ct).ConfigureAwait(false),
                FormatCatalog.ToolIds.Split => await SplitAsync(job, Required<SplitOptions>(op), ct).ConfigureAwait(false),
                FormatCatalog.ToolIds.Redact => await RedactAsync(job, Required<RedactOptions>(op), ct).ConfigureAwait(false),
                FormatCatalog.ToolIds.Normalize => await NormalizeAsync(job, op.Options as NormalizeOptions ?? new NormalizeOptions(), ct).ConfigureAwait(false),
                FormatCatalog.ToolIds.Visualize => await VisualizeAsync(job, op.Options as VisualizeOptions ?? new VisualizeOptions(), ct).ConfigureAwait(false),
                FormatCatalog.ToolIds.Beep => await BeepAsync(job, Required<BeepOptions>(op), ct).ConfigureAwait(false),
                _ => throw new NotSupportedException(op.ToolId),
            });
        }

        return new JobResult(outputs);
    }

    private static T Required<T>(ToolOperation op)
        where T : class => op.Options as T ?? throw new ArgumentException($"{op.ToolId} needs {typeof(T).Name}.");

    private sealed record MediaJob(string Input, string Format, MediaInfo Info, ToolRequest Request, Action<double?> Report)
    {
        public string BaseName => FileClassifier.BaseName(Input);

        public QualitySettings Quality => Request.Settings.Quality;

        public OutputPlan Plan => Request.PlanFor(Input);

        public Category Category => Request.Category;

        public double Duration => Info.Duration ?? 0;

        public string Suffix(string toolId) => OutputNamer.ToolSuffix(toolId, Category);
    }

    private async Task<string> EncodeAsync(MediaJob job, string suffix, string extension, IEnumerable<string> args, double? duration, CancellationToken ct, string logLevel = "error")
    {
        using var output = job.Plan.NewFile(OutputNamer.WithSuffix(job.BaseName, suffix), extension);
        var list = args.ToList();
        list.Add(output.TempPath);
        await _ffmpeg.RunAsync(list, duration ?? job.Info.Duration, job.Report, job.Input, ct, logLevel).ConfigureAwait(false);
        return output.Commit();
    }

    private static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------ Compress
    private async Task<string> CompressVideoAsync(MediaJob job, CompressVideoOptions o, CancellationToken ct)
    {
        if (job.Info.Video is null)
        {
            throw new CirandaException(L.Get("Error_NoVideo"), filePath: job.Input);
        }

        MediaArgs.EnsureFreeSpace(job.Plan.Directory, job.Input, job.Info);
        int? maxHeight = o.MaxHeight ?? (o.Mode == CompressMode.Preset ? o.Preset switch { CompressPreset.High => null, CompressPreset.Balanced => 1080, _ => 720 } : null);
        string scale = maxHeight is { } mh && (job.Info.DisplaySize?.Height ?? 0) > mh ? $"scale=-2:{mh}," : string.Empty;
        string vf = scale + "scale=trunc(iw/2)*2:trunc(ih/2)*2";
        string suffix = job.Suffix(FormatCatalog.ToolIds.Compress);
        int audioKbps = o.Preset == CompressPreset.Small ? 96 : 128;
        var common = new List<string> { "-map", "0:v:0", "-map", "0:a:0?", "-map_metadata", "0", "-vf", vf, "-pix_fmt", "yuv420p" };

        if (o.Mode == CompressMode.Preset)
        {
            string crf = o.Preset switch { CompressPreset.High => "21", CompressPreset.Balanced => "26", _ => "30" };
            var args = new List<string> { "-i", job.Input };
            args.AddRange(common);
            args.AddRange(["-c:v", "libx264", "-preset", "medium", "-crf", crf, "-c:a", "aac", "-b:a", $"{audioKbps}k", "-movflags", "+faststart"]);
            return await EncodeAsync(job, suffix, "mp4", args, null, ct).ConfigureAwait(false);
        }

        double target = o.Mode == CompressMode.TargetSize ? o.TargetBytes : new FileInfo(job.Input).Length * (100 - 50) / 100.0;
        double seconds = Math.Max(0.5, job.Duration);
        double totalKbps = target * 8 * 0.96 / seconds / 1000; // ~4 % container overhead
        double videoKbps = totalKbps - (job.Info.Audio is null ? 0 : audioKbps);
        if (videoKbps < 80)
        {
            long minimum = (long)((80 + audioKbps) * 1000 * seconds / 8 / 0.96);
            throw new CirandaException(L.Format("Error_Impossible", MediaArgs.FormatSize(minimum)));
        }

        using var work = new WorkDir();
        string log = work.File("pass");
        string bitrate = $"{(int)videoKbps}k";
        var pass1 = new List<string> { "-i", job.Input };
        pass1.AddRange(common);
        pass1.AddRange(["-c:v", "libx264", "-preset", "medium", "-b:v", bitrate, "-pass", "1", "-passlogfile", log, "-an", "-f", "null", "NUL"]);
        await _ffmpeg.RunAsync(pass1, job.Duration, p => job.Report(p * 0.45), job.Input, ct).ConfigureAwait(false);
        var pass2 = new List<string> { "-i", job.Input };
        pass2.AddRange(common);
        pass2.AddRange(["-c:v", "libx264", "-preset", "medium", "-b:v", bitrate, "-maxrate", $"{(int)(videoKbps * 1.5)}k", "-bufsize", $"{(int)(videoKbps * 2)}k",
            "-pass", "2", "-passlogfile", log, "-c:a", "aac", "-b:a", $"{audioKbps}k", "-movflags", "+faststart"]);
        using var output = job.Plan.NewFile(OutputNamer.WithSuffix(job.BaseName, suffix), "mp4");
        pass2.Add(output.TempPath);
        await _ffmpeg.RunAsync(pass2, job.Duration, p => job.Report(0.45 + (p * 0.55)), job.Input, ct).ConfigureAwait(false);
        return output.Commit();
    }

    private async Task<string> CompressAudioAsync(MediaJob job, CompressAudioOptions o, CancellationToken ct)
    {
        if (job.Info.Audio is null)
        {
            throw new CirandaException(L.Get("Error_NoAudio"), filePath: job.Input);
        }

        // Lossless sources become AAC; lossy formats keep their codec at the new bitrate.
        string target = job.Format is "wav" or "flac" or "aiff" ? "m4a" : job.Format;
        var quality = new QualitySettings { AudioBitrateKbps = Math.Clamp(o.BitrateKbps, 32, 320) };
        var args = new List<string> { "-i", job.Input };
        args.AddRange(MediaArgs.Encode(target, job.Info, quality));
        if (target == "ogg")
        {
            int q = args.IndexOf("-q:a");
            args.RemoveRange(q, 2);
            args.AddRange(["-b:a", $"{quality.AudioBitrateKbps}k"]);
        }

        if (o.Mono)
        {
            args.AddRange(["-ac", "1"]);
        }

        return await EncodeAsync(job, job.Suffix(FormatCatalog.ToolIds.Compress), FormatCatalog.GetFormat(target).PrimaryExtension, args, null, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Metadata
    private async Task<string> MetadataAsync(MediaJob job, MetadataOptions o, CancellationToken ct)
    {
        var args = new List<string> { "-i", job.Input };
        string suffix = L.Get(o.StripAll ? "Suffix_metadata_strip" : "Suffix_metadata");
        if (o.StripAll)
        {
            args.AddRange(job.Category == Category.Audio ? ["-map", "0:a"] : ["-map", "0"]);
            args.AddRange(["-map_metadata", "-1", "-map_chapters", "-1", "-c", "copy", "-fflags", "+bitexact"]);
        }
        else
        {
            bool cover = o.CoverImagePath is not null && job.Category == Category.Audio && job.Format is "mp3" or "m4a" or "flac";
            if (cover)
            {
                args.AddRange(["-i", o.CoverImagePath!, "-map", "0:a", "-map", "1:v", "-c", "copy", "-disposition:v:0", "attached_pic"]);
            }
            else
            {
                args.AddRange(["-map", "0", "-c", "copy"]);
            }

            args.AddRange(["-map_metadata", "0"]);
            foreach (var (key, value) in o.Fields)
            {
                string? tag = key switch
                {
                    MetadataKeys.Title => "title",
                    MetadataKeys.Artist => "artist",
                    MetadataKeys.Album => "album",
                    MetadataKeys.Comment => "comment",
                    MetadataKeys.Year => "date",
                    MetadataKeys.Genre => "genre",
                    MetadataKeys.Author => "author",
                    _ => null,
                };
                if (tag is not null && value is not null)
                {
                    args.AddRange(["-metadata", $"{tag}={value}"]);
                }
            }

            if (job.Format == "mp3")
            {
                args.AddRange(["-id3v2_version", "3"]);
            }
        }

        return await EncodeAsync(job, suffix, FormatCatalog.GetFormat(job.Format).PrimaryExtension, args, null, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Trim
    private async Task<string> TrimAsync(MediaJob job, TrimOptions o, CancellationToken ct)
    {
        var start = TimeSpan.FromSeconds(Math.Clamp(o.Start.TotalSeconds, 0, job.Duration));
        var end = TimeSpan.FromSeconds(Math.Clamp(o.End.TotalSeconds, 0, job.Duration));
        if (end - start < TimeSpan.FromMilliseconds(40))
        {
            throw new CirandaException(L.Get("Error_EmptyRange"), filePath: job.Input);
        }

        var args = new List<string> { "-ss", Seconds(start), "-i", job.Input, "-t", Seconds(end - start) };
        string? af = null;
        if (o.RemoveEdgeSilence && job.Category == Category.Audio)
        {
            // Silence removal at the very start and, by reversing, at the very end only.
            const string trim = "silenceremove=start_periods=1:start_duration=0.05:start_threshold=-50dB:detection=peak";
            af = $"{trim},areverse,{trim},areverse";
        }

        args.AddRange(MediaArgs.Encode(job.Format, job.Info, job.Quality, extraAudioFilter: af));
        return await EncodeAsync(job, job.Suffix(FormatCatalog.ToolIds.Trim), FormatCatalog.GetFormat(job.Format).PrimaryExtension, args, (end - start).TotalSeconds, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Crop (video)
    private async Task<string> CropAsync(MediaJob job, CropOptions o, CancellationToken ct)
    {
        var size = job.Info.DisplaySize ?? throw new CirandaException(L.Get("Error_NoVideo"), filePath: job.Input);
        var box = Images.ImageEffects.CropBox(size.Width, size.Height, o);

        // 4:2:0 encoders need even dimensions.
        int w = Math.Max(2, box.Width & ~1), h = Math.Max(2, box.Height & ~1);
        string filter = $"crop={w}:{h}:{box.X}:{box.Y}";
        if (o.Mode == CropMode.Exact)
        {
            filter += $",scale={Math.Max(2, (o.ExactWidth + 1) & ~1)}:{Math.Max(2, (o.ExactHeight + 1) & ~1)},setsar=1";
        }

        var args = new List<string> { "-i", job.Input };
        args.AddRange(MediaArgs.Encode(job.Format, job.Info, job.Quality, extraVideoFilter: filter));
        return await EncodeAsync(job, job.Suffix(FormatCatalog.ToolIds.Crop), FormatCatalog.GetFormat(job.Format).PrimaryExtension, args, null, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Speed
    /// <summary>atempo accepts 0.5–2.0 per instance, so larger factors are chained (pitch is preserved).</summary>
    public static string Atempo(double factor)
    {
        var parts = new List<string>();
        double f = factor;
        while (f > 2.0)
        {
            parts.Add("atempo=2.0");
            f /= 2.0;
        }

        while (f < 0.5)
        {
            parts.Add("atempo=0.5");
            f /= 0.5;
        }

        parts.Add($"atempo={Num(f)}");
        return string.Join(',', parts);
    }

    private async Task<string> SpeedAsync(MediaJob job, SpeedOptions o, CancellationToken ct)
    {
        double factor = Math.Clamp(o.Factor, 0.25, 4.0);
        var args = new List<string> { "-i", job.Input };
        args.AddRange(MediaArgs.Encode(job.Format, job.Info, job.Quality, extraVideoFilter: $"setpts=PTS/{Num(factor)}", extraAudioFilter: job.Info.Audio is null ? null : Atempo(factor)));
        string suffix = L.Format("Suffix_speed", factor.ToString("0.##", CultureInfo.CurrentCulture));
        return await EncodeAsync(job, suffix, FormatCatalog.GetFormat(job.Format).PrimaryExtension, args, job.Duration / factor, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Frame
    private async Task<string> FramesAsync(MediaJob job, FrameOptions o, CancellationToken ct)
    {
        var times = o.Times.Select(t => TimeSpan.FromSeconds(Math.Clamp(t.TotalSeconds, 0, Math.Max(0, job.Duration - 0.01)))).Distinct().OrderBy(t => t).ToList();
        if (times.Count == 0)
        {
            throw new CirandaException(L.Get("Error_EmptyRange"), filePath: job.Input);
        }

        static string Stamp(TimeSpan t) => t.ToString(@"hh\-mm\-ss\.fff", CultureInfo.InvariantCulture);
        if (times.Count == 1)
        {
            using var single = job.Plan.NewFile(OutputNamer.WithSuffix(job.BaseName, L.Format("Suffix_frame", Stamp(times[0]))), "png");
            await ExtractFrameAsync(job.Input, times[0], single.TempPath, ct).ConfigureAwait(false);
            return single.Commit();
        }

        using var folder = job.Plan.NewDirectory(OutputNamer.WithSuffix(job.BaseName, L.Get("Folder_frames")));
        for (int i = 0; i < times.Count; i++)
        {
            string name = OutputNamer.WithSuffix(job.BaseName, L.Format("Suffix_frame", Stamp(times[i])));
            await ExtractFrameAsync(job.Input, times[i], Path.Combine(folder.TempPath, name + ".png"), ct).ConfigureAwait(false);
            job.Report((i + 1.0) / times.Count);
        }

        return folder.Commit();
    }

    /// <summary>One frame at full resolution (used by the Frame tool and the timeline previews).</summary>
    public async Task ExtractFrameAsync(string input, TimeSpan at, string outputPng, CancellationToken ct, int? maxWidth = null)
    {
        var args = new List<string> { "-ss", Seconds(at), "-i", input, "-frames:v", "1", "-update", "1" };
        if (maxWidth is { } w)
        {
            args.AddRange(["-vf", $"scale='min({w},iw)':-2"]);
        }

        args.Add(outputPng);
        await _ffmpeg.RunAsync(args, null, _ => { }, input, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Split
    private async Task<string> SplitAsync(MediaJob job, SplitOptions o, CancellationToken ct)
    {
        var cuts = o.CutPoints.Select(t => t.TotalSeconds).Where(s => s > 0.05 && s < job.Duration - 0.05).Distinct().OrderBy(s => s).ToList();
        if (cuts.Count == 0)
        {
            throw new CirandaException(L.Get("Error_EmptyRange"), filePath: job.Input);
        }

        var bounds = new List<double> { 0 };
        bounds.AddRange(cuts);
        bounds.Add(job.Duration);
        using var folder = job.Plan.NewDirectory(OutputNamer.WithSuffix(job.BaseName, L.Get("Folder_parts")));
        string extension = FormatCatalog.GetFormat(job.Format).PrimaryExtension;
        int parts = bounds.Count - 1;
        for (int i = 0; i < parts; i++)
        {
            double start = bounds[i], length = bounds[i + 1] - bounds[i];
            var args = new List<string> { "-ss", Num(start), "-i", job.Input, "-t", Num(length) };
            args.AddRange(MediaArgs.Encode(job.Format, job.Info, new QualitySettings { VideoCrf = Math.Min(job.Quality.VideoCrf, 18), AudioBitrateKbps = job.Quality.AudioBitrateKbps }));
            string name = OutputNamer.WithSuffix(job.BaseName, L.Format("Suffix_part", (i + 1).ToString(parts >= 10 ? "00" : "0", CultureInfo.InvariantCulture)));
            args.Add(Path.Combine(folder.TempPath, $"{name}.{extension}"));
            int index = i;
            await _ffmpeg.RunAsync(args, length, p => job.Report((index + (p ?? 0)) / parts), job.Input, ct).ConfigureAwait(false);
        }

        return folder.Commit();
    }

    // ------------------------------------------------------------ Redact (video)
    private async Task<string> RedactAsync(MediaJob job, RedactOptions o, CancellationToken ct)
    {
        var size = job.Info.DisplaySize ?? throw new CirandaException(L.Get("Error_NoVideo"), filePath: job.Input);
        var regions = o.Regions.Select(r => r with { Box = Images.ImageEffects.Clamp(r.Box, size.Width, size.Height) }).Where(r => !r.Box.IsEmpty).ToList();
        var graph = new StringBuilder("[0:v]null[v0]");
        string color = o.Color.TrimStart('#');
        for (int i = 0; i < regions.Count; i++)
        {
            var (b, start, end) = (regions[i].Box, regions[i].Start, regions[i].End);
            string enable = start is null && end is null ? string.Empty
                : $":enable='between(t,{Seconds(start ?? TimeSpan.Zero)},{Seconds(end ?? TimeSpan.FromSeconds(job.Duration + 1))})'";
            if (o.Style == RedactStyle.Solid)
            {
                graph.Append($";[v{i}]drawbox=x={b.X}:y={b.Y}:w={b.Width}:h={b.Height}:color=0x{color}@1:t=fill{enable}[v{i + 1}]");
            }
            else
            {
                // Pixelate, then blur: irreversible. boxblur needs radius < min(w,h)/4 because chroma is half-size.
                int radius = Math.Clamp((Math.Min(b.Width, b.Height) / 4) - 1, 1, 40);
                int small = Math.Max(2, b.Width / 12);
                graph.Append($";[v{i}]split[a{i}][b{i}];[b{i}]crop={b.Width}:{b.Height}:{b.X}:{b.Y},scale={small}:-2,scale={b.Width}:{b.Height}:flags=bilinear,boxblur={radius}:2[c{i}];[a{i}][c{i}]overlay={b.X}:{b.Y}{enable}[v{i + 1}]");
            }
        }

        var args = new List<string> { "-i", job.Input, "-filter_complex", graph.ToString() };
        var encode = MediaArgs.Encode(job.Format, job.Info, job.Quality);
        int map = encode.IndexOf("0:v:0");
        encode[map] = $"[v{regions.Count}]";
        int vf = encode.IndexOf("-vf");
        encode.RemoveRange(vf, 2);
        args.AddRange(encode);
        return await EncodeAsync(job, job.Suffix(FormatCatalog.ToolIds.Redact), FormatCatalog.GetFormat(job.Format).PrimaryExtension, args, null, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Normalize (two-pass loudnorm)
    private async Task<string> NormalizeAsync(MediaJob job, NormalizeOptions o, CancellationToken ct)
    {
        string target = $"I={Num(o.TargetLufs)}:TP=-1.5:LRA=11";
        var measure = await _ffmpeg.RunAsync(["-i", job.Input, "-af", $"loudnorm={target}:print_format=json", "-f", "null", "NUL"],
            job.Duration, p => job.Report(p * 0.5), job.Input, ct, logLevel: "info").ConfigureAwait(false);
        var match = JsonBlock().Match(measure.StderrTail);
        if (!match.Success)
        {
            throw new CirandaException(L.Format("Error_Engine", "FFmpeg", Path.GetFileName(job.Input)), measure.StderrTail, job.Input);
        }

        using var json = JsonDocument.Parse(match.Value);
        string Get(string name) => json.RootElement.GetProperty(name).GetString() ?? "0";
        string filter = $"loudnorm={target}:measured_I={Get("input_i")}:measured_TP={Get("input_tp")}:measured_LRA={Get("input_lra")}" +
            $":measured_thresh={Get("input_thresh")}:offset={Get("target_offset")}:linear=true";
        var args = new List<string> { "-i", job.Input };
        args.AddRange(MediaArgs.Encode(job.Format, job.Info, job.Quality, extraAudioFilter: filter));
        args.AddRange(["-ar", (job.Info.Audio?.SampleRate ?? 48000).ToString(CultureInfo.InvariantCulture)]);
        using var output = job.Plan.NewFile(OutputNamer.WithSuffix(job.BaseName, job.Suffix(FormatCatalog.ToolIds.Normalize)), FormatCatalog.GetFormat(job.Format).PrimaryExtension);
        args.Add(output.TempPath);
        await _ffmpeg.RunAsync(args, job.Duration, p => job.Report(0.5 + (p * 0.5)), job.Input, ct).ConfigureAwait(false);
        return output.Commit();
    }

    /// <summary>Integrated loudness (LUFS) of the input, for the Normalize window; null when it has no audio.</summary>
    public async Task<double?> MeasureLoudnessAsync(string input, CancellationToken ct)
    {
        var measure = await _ffmpeg.RunAsync(["-i", input, "-vn", "-af", "loudnorm=print_format=json", "-f", "null", "NUL"],
            null, _ => { }, input, ct, logLevel: "info").ConfigureAwait(false);
        var match = JsonBlock().Match(measure.StderrTail);
        if (!match.Success)
        {
            return null;
        }

        using var json = JsonDocument.Parse(match.Value);
        return double.TryParse(json.RootElement.GetProperty("input_i").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lufs) && !double.IsInfinity(lufs)
            ? lufs
            : null;
    }

    [GeneratedRegex(@"\{[^{}]*""input_i""[^{}]*\}", RegexOptions.Singleline)]
    private static partial Regex JsonBlock();

    // ------------------------------------------------------------ Visualize
    private async Task<string> VisualizeAsync(MediaJob job, VisualizeOptions o, CancellationToken ct)
    {
        if (job.Info.Audio is null)
        {
            throw new CirandaException(L.Get("Error_NoAudio"), filePath: job.Input);
        }

        var args = VisualizeArgs(job.Input, o, 1, null);
        args.AddRange(["-map", "0:a:0", "-c:v", "libx264", "-preset", "medium", "-crf", "23",
            "-c:a", "aac", "-b:a", "192k", "-shortest", "-movflags", "+faststart", "-t", Num(job.Duration)]);
        return await EncodeAsync(job, L.Get("Suffix_visualize"), "mp4", args, null, ct).ConfigureAwait(false);
    }

    /// <summary>Inputs and filter graph shared by Visualize and its preview (<paramref name="divisor"/> shrinks the frame).</summary>
    private static List<string> VisualizeArgs(string input, VisualizeOptions o, int divisor, TimeSpan? seek)
    {
        var (w, h) = o.Layout switch { VisualizeLayout.Portrait => (1080, 1920), VisualizeLayout.Square => (1080, 1080), _ => (1920, 1080) };
        w = (w / divisor) & ~1;
        h = (h / divisor) & ~1;
        string color = "0x" + o.WaveColor.TrimStart('#');
        int waveH = h / 3;
        var args = new List<string>();
        if (seek is { } at)
        {
            args.AddRange(["-ss", Seconds(at)]);
        }

        args.AddRange(["-i", input]);
        string background;
        if (o.BackgroundImagePath is not null && File.Exists(o.BackgroundImagePath))
        {
            args.AddRange(["-loop", "1", "-i", o.BackgroundImagePath]);
            background = $"[1:v]scale={w}:{h}:force_original_aspect_ratio=increase,crop={w}:{h},setsar=1,fps=30[bg]";
        }
        else
        {
            args.AddRange(["-f", "lavfi", "-i", $"color=c=black:s={w}x{h}:r=30"]);
            background = "[1:v]null[bg]";
        }

        string graph = $"{background};[0:a]showwaves=s={w}x{waveH}:mode=cline:rate=30:colors={color},format=rgba[wave];[bg][wave]overlay=0:(H-h)/2:shortest=1,format=yuv420p[v]";
        args.AddRange(["-filter_complex", graph, "-map", "[v]"]);
        return args;
    }

    /// <summary>One frame of the Visualize output at <paramref name="at"/>, a quarter of the final size.</summary>
    public async Task RenderVisualizePreviewAsync(string input, VisualizeOptions o, TimeSpan at, string outputPng, CancellationToken ct)
    {
        var args = VisualizeArgs(input, o, 4, at);
        args.AddRange(["-frames:v", "1", "-update", "1", outputPng]);
        await _ffmpeg.RunAsync(args, null, _ => { }, input, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Beep
    private async Task<string> BeepAsync(MediaJob job, BeepOptions o, CancellationToken ct)
    {
        var ranges = o.Ranges.Where(r => r.End > r.Start).ToList();
        if (ranges.Count == 0 || job.Info.Audio is null)
        {
            throw new CirandaException(L.Get("Error_EmptyRange"), filePath: job.Input);
        }

        string within = string.Join('+', ranges.Select(r => $"between(t,{Seconds(r.Start)},{Seconds(r.End)})"));
        string layout = job.Info.Audio.Channels == 1 ? "mono" : "stereo";
        int rate = job.Info.Audio.SampleRate;
        string graph = $"[0:a]aformat=channel_layouts={layout},volume=0:enable='{within}'[muted];" +
            $"sine=frequency=1000:sample_rate={rate}:duration={Num(job.Duration)},aformat=channel_layouts={layout},volume=0.35,volume=0:enable='not({within})'[tone];" +
            "[muted][tone]amix=inputs=2:duration=first:normalize=0[out]";
        var args = new List<string> { "-i", job.Input, "-filter_complex", graph };
        var encode = MediaArgs.Encode(job.Format, job.Info, job.Quality);
        encode[encode.IndexOf("0:a:0")] = "[out]";
        args.AddRange(encode);
        return await EncodeAsync(job, L.Get("Suffix_beep"), FormatCatalog.GetFormat(job.Format).PrimaryExtension, args, null, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Join
    private async Task<string> JoinAsync(ToolRequest request, CancellationToken ct)
    {
        var order = request.Operation.Options is OrderOptions { Order.Count: > 0 } oo ? oo.Order : request.Inputs;
        var infos = new List<MediaInfo>();
        foreach (var input in order)
        {
            infos.Add(await _ffmpeg.ProbeAsync(input, ct).ConfigureAwait(false));
        }

        if (infos.Any(i => i.Video is null))
        {
            throw new CirandaException(L.Get("Error_NoVideo"));
        }

        double total = infos.Sum(i => i.Duration ?? 0);
        var plan = request.PlanFor(order[0]);
        using var output = plan.NewFile(OutputNamer.WithSuffix(OutputNamer.MultiBaseName(order), L.Get("Suffix_join")), "mp4");
        using var work = new WorkDir();
        var first = infos[0];
        bool compatible = infos.All(i =>
            i.Video!.Codec == first.Video!.Codec && i.Video.Width == first.Video.Width && i.Video.Height == first.Video.Height
            && Math.Abs(i.Video.FrameRate - first.Video.FrameRate) < 0.01 && i.Video.Codec == "h264"
            && (i.Audio?.Codec, i.Audio?.SampleRate, i.Audio?.Channels) == (first.Audio?.Codec, first.Audio?.SampleRate, first.Audio?.Channels));
        if (compatible)
        {
            // Same codecs and parameters: lossless concat demuxer, no re-encode.
            string list = work.File("list.txt");
            await File.WriteAllLinesAsync(list, order.Select(p => $"file '{p.Replace("'", "'\\''", StringComparison.Ordinal)}'"), new UTF8Encoding(false), ct).ConfigureAwait(false);
            await _ffmpeg.RunAsync(["-f", "concat", "-safe", "0", "-i", list, "-c", "copy", "-movflags", "+faststart", output.TempPath],
                total, p => request.Report(p, null), order[0], ct).ConfigureAwait(false);
            return output.Commit();
        }

        // Normalise everything to the first clip's size and frame rate, then concat with re-encoding.
        var size = first.DisplaySize!.Value;
        int w = size.Width / 2 * 2, h = size.Height / 2 * 2;
        string fps = Num(Math.Clamp(first.Video!.FrameRate, 10, 60));
        var args = new List<string>();
        foreach (var input in order)
        {
            args.AddRange(["-i", input]);
        }

        var graph = new StringBuilder();
        for (int i = 0; i < order.Count; i++)
        {
            graph.Append($"[{i}:v]scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fps},format=yuv420p[v{i}];");
            if (infos[i].Audio is null)
            {
                graph.Append($"anullsrc=r=48000:cl=stereo,atrim=duration={Num(infos[i].Duration ?? 0)}[a{i}];");
            }
            else
            {
                graph.Append($"[{i}:a:0]aresample=48000,aformat=channel_layouts=stereo[a{i}];");
            }
        }

        for (int i = 0; i < order.Count; i++)
        {
            graph.Append($"[v{i}][a{i}]");
        }

        graph.Append($"concat=n={order.Count}:v=1:a=1[v][a]");
        args.AddRange(["-filter_complex", graph.ToString(), "-map", "[v]", "-map", "[a]", "-c:v", "libx264", "-preset", "medium",
            "-crf", request.Settings.Quality.VideoCrf.ToString(CultureInfo.InvariantCulture), "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", output.TempPath]);
        await _ffmpeg.RunAsync(args, total, p => request.Report(p, null), order[0], ct).ConfigureAwait(false);
        return output.Commit();
    }
}
