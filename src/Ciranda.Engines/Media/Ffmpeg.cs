using System.Globalization;
using System.Text.Json;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Engines.Processes;

namespace Ciranda.Engines.Media;

public sealed record VideoStreamInfo(int Width, int Height, string Codec, double FrameRate, int Rotation);

public sealed record AudioStreamInfo(string Codec, int Channels, int SampleRate, long? BitRate);

/// <summary>What ffprobe found in a media file.</summary>
public sealed record MediaInfo(double? Duration, VideoStreamInfo? Video, AudioStreamInfo? Audio, bool HasAttachedPicture, int AudioStreamCount, long? BitRate)
{
    /// <summary>Display size after applying rotation metadata (phones record portrait as rotated landscape).</summary>
    public (int Width, int Height)? DisplaySize => Video is null ? null
        : Math.Abs(Video.Rotation) % 180 == 90 ? (Video.Height, Video.Width) : (Video.Width, Video.Height);

    /// <summary>Container tags (title, artist…), keys in lower case.</summary>
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();
}

/// <summary>Runs ffmpeg/ffprobe from the EngineLocator with progress parsing and human errors.</summary>
public sealed class Ffmpeg
{
    private readonly EngineLocator _locator;

    public Ffmpeg(EngineLocator locator) => _locator = locator;

    public string FfmpegPath => _locator.FfmpegPath ?? throw new CirandaException(L.Format("Error_EngineMissing", "FFmpeg"));

    public string FfprobePath => _locator.FfprobePath ?? throw new CirandaException(L.Format("Error_EngineMissing", "FFprobe"));

    public async Task<MediaInfo> ProbeAsync(string path, CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync(FfprobePath,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", path],
            new ProcessRunOptions { EngineName = "FFprobe", Timeout = TimeSpan.FromMinutes(2) }, ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw Corrupt(path, result.StderrTail);
        }

        try
        {
            using var doc = JsonDocument.Parse(result.Stdout);
            return Parse(doc.RootElement);
        }
        catch (JsonException ex)
        {
            throw Corrupt(path, result.Stdout + ex.Message);
        }
    }

    internal static MediaInfo Parse(JsonElement root)
    {
        double? duration = null;
        long? bitRate = null;
        var tagValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("format", out var format))
        {
            duration = ParseDouble(format, "duration");
            bitRate = (long?)ParseDouble(format, "bit_rate");
            if (format.TryGetProperty("tags", out var formatTags) && formatTags.ValueKind == JsonValueKind.Object)
            {
                foreach (var tag in formatTags.EnumerateObject())
                {
                    tagValues[tag.Name.ToLowerInvariant()] = tag.Value.ToString();
                }
            }
        }

        VideoStreamInfo? video = null;
        AudioStreamInfo? audio = null;
        bool attachedPicture = false;
        int audioCount = 0;
        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                string type = s.TryGetProperty("codec_type", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                string codec = s.TryGetProperty("codec_name", out var c) ? c.GetString() ?? string.Empty : string.Empty;
                bool isPicture = s.TryGetProperty("disposition", out var disp) && disp.TryGetProperty("attached_pic", out var ap) && ap.GetInt32() == 1;
                if (type == "video" && isPicture)
                {
                    attachedPicture = true;
                }
                else if (type == "video" && video is null)
                {
                    int rotation = 0;
                    if (s.TryGetProperty("side_data_list", out var side))
                    {
                        foreach (var sd in side.EnumerateArray())
                        {
                            if (sd.TryGetProperty("rotation", out var rot))
                            {
                                rotation = (int)rot.GetDouble();
                            }
                        }
                    }

                    if (rotation == 0 && s.TryGetProperty("tags", out var tags) && tags.TryGetProperty("rotate", out var rotateTag)
                        && int.TryParse(rotateTag.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int tagRotation))
                    {
                        rotation = tagRotation;
                    }

                    video = new VideoStreamInfo(
                        s.TryGetProperty("width", out var w) ? w.GetInt32() : 0,
                        s.TryGetProperty("height", out var h) ? h.GetInt32() : 0,
                        codec,
                        ParseRate(s.TryGetProperty("avg_frame_rate", out var afr) ? afr.GetString() : null)
                            ?? ParseRate(s.TryGetProperty("r_frame_rate", out var rfr) ? rfr.GetString() : null) ?? 30,
                        rotation);
                    duration ??= ParseDouble(s, "duration");
                }
                else if (type == "audio")
                {
                    audioCount++;
                    audio ??= new AudioStreamInfo(codec,
                        s.TryGetProperty("channels", out var ch) ? ch.GetInt32() : 2,
                        (int)(ParseDouble(s, "sample_rate") ?? 44100),
                        (long?)ParseDouble(s, "bit_rate"));
                    duration ??= ParseDouble(s, "duration");
                }
            }
        }

        return new MediaInfo(duration, video, audio, attachedPicture, audioCount, bitRate) { Tags = tagValues };
    }

    /// <summary>
    /// Runs ffmpeg with "-progress pipe:1" and reports progress in [0,1] from out_time against the expected duration.
    /// </summary>
    public async Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, double? duration, Action<double?> progress, string inputForErrors, CancellationToken ct, string logLevel = "error")
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", logLevel, "-progress", "pipe:1", "-nostats" };
        args.AddRange(arguments);
        var result = await ProcessRunner.RunAsync(FfmpegPath, args, new ProcessRunOptions
        {
            EngineName = "FFmpeg",
            StallTimeout = TimeSpan.FromMinutes(3),
            OnStdoutLine = line =>
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && duration is > 0
                    && long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out long us))
                {
                    progress(Math.Clamp(us / 1_000_000.0 / duration.Value, 0, 1));
                }
                else if (line == "progress=end")
                {
                    progress(1);
                }
            },
        }, ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            string details = $"ffmpeg {string.Join(' ', args.Select(Quote))}\n{result.StderrTail}";
            if (LooksCorrupt(result.StderrTail))
            {
                throw Corrupt(inputForErrors, details);
            }

            throw new CirandaException(L.Format("Error_Engine", "FFmpeg", Path.GetFileName(inputForErrors)), details, inputForErrors);
        }

        return result;
    }

    private static bool LooksCorrupt(string stderr) =>
        stderr.Contains("Invalid data found", StringComparison.OrdinalIgnoreCase)
        || stderr.Contains("moov atom not found", StringComparison.OrdinalIgnoreCase)
        || stderr.Contains("could not find codec parameters", StringComparison.OrdinalIgnoreCase)
        || stderr.Contains("End of file", StringComparison.OrdinalIgnoreCase)
        || stderr.Contains("Error opening input", StringComparison.OrdinalIgnoreCase);

    public static CirandaException Corrupt(string path, string details)
    {
        var format = FileClassifier.FormatOf(path);
        return new CirandaException(L.Format("Error_Corrupt", Path.GetFileName(path), format?.Label ?? Path.GetExtension(path).TrimStart('.').ToUpperInvariant()), details, path);
    }

    private static string Quote(string arg) => arg.Contains(' ') ? $"\"{arg}\"" : arg;

    private static double? ParseDouble(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && double.TryParse(v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText(),
            NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null;

    private static double? ParseRate(string? rate)
    {
        if (string.IsNullOrEmpty(rate))
        {
            return null;
        }

        var parts = rate.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0 && n > 0)
        {
            return n / d;
        }

        return double.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) && r > 0 ? r : null;
    }
}
