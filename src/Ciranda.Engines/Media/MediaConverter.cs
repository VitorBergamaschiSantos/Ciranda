using System.Globalization;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Settings;
using Ciranda.Engines.Conversion;

namespace Ciranda.Engines.Media;

/// <summary>Encoder settings per target format, shared by conversions and the media tools.</summary>
public static class MediaArgs
{
    private static readonly HashSet<string> VideoTargets = ["mp4", "mov", "mkv", "webm", "avi", "wmv"];

    public static bool IsVideoTarget(string format) => VideoTargets.Contains(format);

    /// <summary>Output arguments (after the inputs) for <paramref name="target"/>.</summary>
    public static List<string> Encode(string target, MediaInfo info, QualitySettings q, string? extraVideoFilter = null, string? extraAudioFilter = null)
    {
        var a = new List<string>();
        string ab = $"{Math.Clamp(q.AudioBitrateKbps, 32, 512)}k";
        if (IsVideoTarget(target))
        {
            if (info.Video is null)
            {
                throw new CirandaException(L.Get("Error_NoVideo"));
            }

            a.AddRange(["-map", "0:v:0", "-map", "0:a?", "-map_metadata", "0", "-map_chapters", "0", "-sn", "-dn"]);
            // 4:2:0 encoders need even dimensions; extra filters (crop, speed…) go first.
            string vf = (extraVideoFilter is null ? string.Empty : extraVideoFilter + ",") + "scale=trunc(iw/2)*2:trunc(ih/2)*2";
            a.AddRange(["-vf", vf]);
            if (extraAudioFilter is not null)
            {
                a.AddRange(["-af", extraAudioFilter]);
            }

            string crf = Math.Clamp(q.VideoCrf, 0, 51).ToString(CultureInfo.InvariantCulture);
            switch (target)
            {
                case "mp4":
                case "mov":
                    a.AddRange(["-c:v", "libx264", "-preset", "medium", "-crf", crf, "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", ab, "-movflags", "+faststart"]);
                    break;
                case "mkv":
                    a.AddRange(["-c:v", "libx264", "-preset", "medium", "-crf", crf, "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", ab]);
                    break;
                case "webm":
                    string vpxCrf = Math.Clamp(q.VideoCrf + 9, 4, 63).ToString(CultureInfo.InvariantCulture);
                    a.AddRange(["-c:v", "libvpx-vp9", "-crf", vpxCrf, "-b:v", "0", "-row-mt", "1", "-deadline", "good", "-cpu-used", "4", "-pix_fmt", "yuv420p",
                        "-c:a", "libopus", "-b:a", $"{Math.Min(q.AudioBitrateKbps, 192)}k"]);
                    break;
                case "avi":
                    // H.264 in AVI without B-frames plays everywhere; MP3 is the classic AVI audio codec.
                    a.AddRange(["-c:v", "libx264", "-preset", "medium", "-crf", crf, "-pix_fmt", "yuv420p", "-bf", "0", "-c:a", "libmp3lame", "-b:a", ab]);
                    break;
                case "wmv":
                    a.AddRange(["-c:v", "wmv2", "-b:v", WmvBitrate(info), "-c:a", "wmav2", "-b:a", ab]);
                    break;
            }

            return a;
        }

        if (info.Audio is null)
        {
            throw new CirandaException(L.Get("Error_NoAudio"));
        }

        bool keepCover = info.HasAttachedPicture && target is "mp3" or "m4a" or "flac";
        a.AddRange(["-map", "0:a:0"]);
        if (keepCover)
        {
            a.AddRange(["-map", "0:v:0?", "-c:v", "copy", "-disposition:v:0", "attached_pic"]);
        }
        else
        {
            a.Add("-vn");
        }

        a.AddRange(["-map_metadata", "0", "-sn", "-dn"]);
        if (extraAudioFilter is not null)
        {
            a.AddRange(["-af", extraAudioFilter]);
        }

        switch (target)
        {
            case "mp3":
                a.AddRange(["-c:a", "libmp3lame", "-b:a", ab, "-id3v2_version", "3"]);
                break;
            case "m4a":
                a.AddRange(["-c:a", "aac", "-b:a", ab, "-movflags", "+faststart"]);
                break;
            case "wav":
                a.AddRange(["-c:a", "pcm_s16le"]);
                break;
            case "flac":
                a.AddRange(["-c:a", "flac", "-compression_level", "8"]);
                break;
            case "ogg":
                a.AddRange(["-c:a", "libvorbis", "-q:a", "6"]);
                break;
            case "opus":
                a.AddRange(["-c:a", "libopus", "-b:a", $"{Math.Min(q.AudioBitrateKbps, 256)}k"]);
                break;
            case "aiff":
                a.AddRange(["-c:a", "pcm_s16be", "-write_id3v2", "1"]);
                break;
            case "wma":
                a.AddRange(["-c:a", "wmav2", "-b:a", ab]);
                break;
            default:
                throw new NotSupportedException($"Media target '{target}'.");
        }

        return a;
    }

    /// <summary>WMV2 has no CRF: pick a bitrate from the resolution (≈ 0.15 bits per pixel at 30 fps).</summary>
    private static string WmvBitrate(MediaInfo info)
    {
        double pixels = Math.Max(1, (info.Video?.Width ?? 1280) * (info.Video?.Height ?? 720));
        double fps = Math.Clamp(info.Video?.FrameRate ?? 30, 10, 60);
        int kbps = (int)Math.Clamp(pixels * fps * 0.15 / 1000, 400, 12000);
        return $"{kbps}k";
    }

    /// <summary>Refuses to start when the output drive clearly cannot hold the result.</summary>
    public static void EnsureFreeSpace(string outputDirectory, string input, MediaInfo info)
    {
        long inputSize = new FileInfo(input).Length;
        double seconds = info.Duration ?? 0;
        long estimate = (long)(Math.Max(inputSize, seconds * 1_250_000) * 1.2); // ≥ 10 Mbit/s headroom
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(outputDirectory))!);
            if (drive.IsReady && drive.AvailableFreeSpace < estimate)
            {
                throw new CirandaException(L.Format("Error_NoSpace", drive.Name, FormatSize(estimate), FormatSize(drive.AvailableFreeSpace)));
            }
        }
        catch (ArgumentException)
        {
            // UNC paths without a drive letter: let the write itself report problems.
        }
    }

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return string.Format(CultureInfo.CurrentCulture, unit == 0 ? "{0:0} {1}" : "{0:0.#} {1}", value, units[unit]);
    }
}

/// <summary>Video ↔ video, video → GIF/MP3, audio ↔ audio through FFmpeg.</summary>
public sealed class MediaConverter : IConverter
{
    private readonly Ffmpeg _ffmpeg;

    public MediaConverter(Ffmpeg ffmpeg) => _ffmpeg = ffmpeg;

    public bool Supports(Category category, string routeName) => category is Category.Video or Category.Audio && routeName == "ffmpeg";

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionContext context, CancellationToken ct)
    {
        context.Report(0, null);
        var info = await _ffmpeg.ProbeAsync(context.InputPath, ct).ConfigureAwait(false);
        if (context.Category == Category.Video)
        {
            MediaArgs.EnsureFreeSpace(context.Output.Directory, context.InputPath, info);
        }

        using var output = context.Output.NewFile(context.BaseName, context.TargetExtension);
        if (context.ToFormat == "gif")
        {
            await ToGifAsync(context, info, output.TempPath, ct).ConfigureAwait(false);
        }
        else
        {
            var args = new List<string> { "-i", context.InputPath };
            args.AddRange(MediaArgs.Encode(context.ToFormat, info, context.Quality));
            args.Add(output.TempPath);
            await _ffmpeg.RunAsync(args, info.Duration, p => context.Report(p, null), context.InputPath, ct).ConfigureAwait(false);
        }

        return [output.Commit()];
    }

    /// <summary>Two-pass GIF: palettegen builds an optimal 256-colour palette, paletteuse dithers with it.</summary>
    private async Task ToGifAsync(ConversionContext context, MediaInfo info, string outputPath, CancellationToken ct)
    {
        if (info.Video is null)
        {
            throw new CirandaException(L.Get("Error_NoVideo"));
        }

        double fps = Math.Min(15, Math.Max(1, info.Video.FrameRate));
        int width = Math.Min(720, info.DisplaySize?.Width ?? info.Video.Width);
        string fpsText = fps.ToString("0.###", CultureInfo.InvariantCulture);
        string baseFilter = $"fps={fpsText},scale={width}:-1:flags=lanczos";
        string work = Path.Combine(Path.GetTempPath(), "ciranda", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string palette = Path.Combine(work, "palette.png");
            await _ffmpeg.RunAsync(["-i", context.InputPath, "-vf", $"{baseFilter},palettegen=stats_mode=diff", "-frames:v", "1", "-update", "1", palette],
                info.Duration, p => context.Report(p * 0.35, null), context.InputPath, ct).ConfigureAwait(false);
            await _ffmpeg.RunAsync(["-i", context.InputPath, "-i", palette, "-lavfi", $"{baseFilter}[x];[x][1:v]paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle",
                "-loop", "0", "-an", outputPath],
                info.Duration, p => context.Report(0.35 + (p * 0.65), null), context.InputPath, ct).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
