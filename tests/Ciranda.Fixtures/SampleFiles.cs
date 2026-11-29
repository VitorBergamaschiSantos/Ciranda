using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using Ciranda.Core.Catalog;
using Ciranda.Core.Settings;
using Ciranda.Engines;
using Ciranda.Engines.Archives;
using Ciranda.Engines.Images;
using Ciranda.Engines.Processes;
using ImageMagick;
using ImageMagick.Drawing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ciranda.Fixtures;

/// <summary>
/// Deterministic sample files for every input format of the catalog. Files are generated once per content
/// version into <c>tests/fixtures-out/v{Version}</c> and reused by later runs.
/// </summary>
public static partial class SampleFiles
{
    /// <summary>Bump when any generator changes so stale samples are regenerated.</summary>
    public const int Version = 4;

    public const int Width = 320;
    public const int Height = 240;
    public const double DurationSeconds = 2.0;

    /// <summary>Text that every document-like fixture contains (checked after conversions).</summary>
    public const string ControlText = "Ciranda cirandinha";

    private static readonly ConcurrentDictionary<string, Lazy<string?>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<EngineLocator> LocatorLazy = new(() => new EngineLocator(() => new EngineSettings(), NullLogger<EngineLocator>.Instance));

    public static EngineLocator Locator => LocatorLazy.Value;

    public static string Root { get; } = FindRoot();

    /// <summary>The sample for a catalog input format, or null when this machine cannot produce it (e.g. HEIC without an encoder).</summary>
    public static string? For(string formatId)
    {
        var format = FormatCatalog.GetFormat(formatId);
        return Get($"sample.{format.PrimaryExtension}", formatId);
    }

    /// <summary>Named variants: photo-gps.jpg, mono.wav, latin1.srt, notes.txt.gz, …</summary>
    public static string? Variant(string name) => Get(name, name);

    private static string? Get(string fileName, string key) =>
        Cache.GetOrAdd(fileName, _ => new Lazy<string?>(() => Create(fileName, key), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    private static string? Create(string fileName, string key)
    {
        string path = Path.Combine(Root, fileName);
        if (File.Exists(path) || Directory.Exists(path))
        {
            return path;
        }

        Directory.CreateDirectory(Root);
        string temp = Path.Combine(Root, $".{Guid.NewGuid():N}{Path.GetExtension(fileName)}");
        bool ok = Generate(key, temp, fileName);
        if (!ok)
        {
            return null;
        }

        if (Directory.Exists(temp))
        {
            Directory.Move(temp, path);
        }
        else
        {
            File.Move(temp, path, overwrite: true);
        }

        return path;
    }

    private static bool Generate(string key, string path, string fileName)
    {
        switch (key)
        {
            // ------------------------------------------------------------ images
            case "jpg":
            case "photo-gps.jpg":
                using (var img = Picture(alpha: false))
                {
                    var exif = new ExifProfile();
                    exif.SetValue(ExifTag.Make, "Ciranda");
                    exif.SetValue(ExifTag.Model, "Fixture Camera");
                    exif.SetValue(ExifTag.DateTimeOriginal, "2024:06:24 18:30:00");
                    exif.SetValue(ExifTag.Artist, "Ciranda Tests");
                    exif.SetValue(ExifTag.GPSLatitudeRef, "S");
                    exif.SetValue(ExifTag.GPSLatitude, [new Rational(22, 1), new Rational(54, 1), new Rational(3600, 100)]);
                    exif.SetValue(ExifTag.GPSLongitudeRef, "W");
                    exif.SetValue(ExifTag.GPSLongitude, [new Rational(47, 1), new Rational(3, 1), new Rational(3900, 100)]);
                    img.SetProfile(exif);
                    img.Quality = 90;
                    Write(img, path, MagickFormat.Jpeg);
                }

                return true;
            case "png":
                using (var img = Picture(alpha: true))
                {
                    Write(img, path, MagickFormat.Png);
                }

                return true;
            case "webp":
            case "tiff":
            case "avif":
            case "bmp":
                using (var img = Picture(alpha: key is "webp" or "tiff"))
                {
                    Write(img, path, key switch
                    {
                        "webp" => MagickFormat.WebP,
                        "tiff" => MagickFormat.Tiff,
                        "avif" => MagickFormat.Avif,
                        _ => MagickFormat.Bmp3,
                    });
                }

                return true;
            case "heic":
                if (!ImageCapabilities.MagickCanWriteHeic && !ImageCapabilities.WicCanWriteHeic)
                {
                    return false;
                }

                using (var img = Picture(alpha: false))
                {
                    ImageIO.SaveHeic(img, path, new QualitySettings());
                }

                return true;
            case "svg":
                File.WriteAllText(path, $"""
                    <svg xmlns="http://www.w3.org/2000/svg" width="{Width}" height="{Height}" viewBox="0 0 {Width} {Height}">
                      <rect width="{Width}" height="{Height}" fill="#3dccc7"/>
                      <circle cx="160" cy="120" r="80" fill="#ff5e5b"/>
                      <text x="160" y="128" font-size="20" text-anchor="middle" fill="#fff">Ciranda</text>
                    </svg>
                    """);
                return true;

            // ------------------------------------------------------------ media
            case "padded.wav":
                return Ffmpeg(path,
                    ["-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo:d=1", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=1",
                     "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo:d=1",
                     "-filter_complex", "[1:a]aformat=channel_layouts=stereo[s];[0:a][s][2:a]concat=n=3:v=0:a=1[out]", "-map", "[out]"],
                    ["-c:a", "pcm_s16le"]);
            case "long.mp4":
                return Ffmpeg(path,
                    ["-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30:duration=40", "-f", "lavfi", "-i", "sine=frequency=330:duration=40", "-shortest", "-pix_fmt", "yuv420p"],
                    ["-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac"]);
            case "mp4":
            case "mov":
            case "mkv":
            case "webm":
            case "avi":
            case "wmv":
                return Ffmpeg(path,
                    ["-f", "lavfi", "-i", $"testsrc2=size={Width}x{Height}:rate=25:duration={DurationSeconds:0.0}".Replace(',', '.'),
                     "-f", "lavfi", "-i", $"sine=frequency=440:sample_rate=48000:duration={DurationSeconds:0.0}".Replace(',', '.'),
                     "-shortest", "-pix_fmt", "yuv420p"],
                    key switch
                    {
                        "webm" => ["-c:v", "libvpx-vp9", "-b:v", "300k", "-c:a", "libopus"],
                        "avi" => ["-c:v", "mpeg4", "-q:v", "5", "-c:a", "libmp3lame"],
                        "wmv" => ["-c:v", "wmv2", "-b:v", "600k", "-c:a", "wmav2"],
                        _ => ["-c:v", "libx264", "-preset", "veryfast", "-c:a", "aac"],
                    });
            case "mp3":
            case "m4a":
            case "wav":
            case "flac":
            case "ogg":
            case "opus":
            case "aiff":
            case "wma":
            case "mono.wav":
                return Ffmpeg(path,
                    ["-f", "lavfi", "-i", $"sine=frequency=440:sample_rate=48000:duration={DurationSeconds:0.0}".Replace(',', '.'),
                     "-ac", key == "mono.wav" ? "1" : "2", "-metadata", "title=Ciranda", "-metadata", "artist=Fixtures"],
                    key switch
                    {
                        "mp3" => ["-c:a", "libmp3lame", "-b:a", "128k"],
                        "m4a" => ["-c:a", "aac", "-b:a", "128k"],
                        "flac" => ["-c:a", "flac"],
                        "ogg" => ["-c:a", "libvorbis", "-q:a", "4"],
                        "opus" => ["-c:a", "libopus", "-b:a", "96k"],
                        "aiff" => ["-c:a", "pcm_s16be"],
                        "wma" => ["-c:a", "wmav2", "-b:a", "128k"],
                        _ => ["-c:a", "pcm_s16le"],
                    });

            // ------------------------------------------------------------ subtitles
            case "srt":
                File.WriteAllText(path, Srt, new UTF8Encoding(true));
                return true;
            case "latin1.srt":
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                File.WriteAllText(path, Srt, Encoding.GetEncoding(1252));
                return true;
            case "vtt":
                File.WriteAllText(path, Vtt, new UTF8Encoding(false));
                return true;

            // ------------------------------------------------------------ archives
            case "zip":
            case "tar":
            case "gzip":
                ArchiveIO.Write(path, key, emit =>
                {
                    foreach (var (name, content) in ArchiveContent)
                    {
                        if (name.EndsWith('/'))
                        {
                            emit(new ArchiveItem(name, true, 0, new DateTime(2024, 6, 24, 12, 0, 0)), null);
                        }
                        else
                        {
                            using var ms = new MemoryStream(content);
                            emit(new ArchiveItem(name, false, content.Length, new DateTime(2024, 6, 24, 12, 0, 0)), ms);
                        }
                    }
                });
                return true;
            case "notes.txt.gz":
                using (var file = File.Create(path))
                using (var gz = new GZipStream(file, CompressionLevel.Optimal))
                {
                    gz.Write(Encoding.UTF8.GetBytes($"{ControlText}\nnotas compactadas\n"));
                }

                return true;
            case "rar":
            case "7z":
                string source = Path.Combine(AppContext.BaseDirectory, "Static", $"sample.{key}");
                File.Copy(source, path);
                return true;

            default:
                return GenerateDocument(key, path, fileName);
        }
    }

    /// <summary>Hook for document fixtures (Marco 5). Returns false for unknown keys.</summary>
    private static partial bool GenerateDocument(string key, string path, string fileName);

    /// <summary>Deterministic archive members: UTF-8 names, a subfolder, an empty folder and binary data.</summary>
    public static IReadOnlyList<(string Name, byte[] Content)> ArchiveContent { get; } =
    [
        ("leia-me.txt", Encoding.UTF8.GetBytes($"{ControlText} — arquivo de exemplo com acentuação.\n")),
        ("dados/", []),
        ("dados/números.csv", Encoding.UTF8.GetBytes("a;b\n1;2\n3;4\n")),
        ("vazia/", []),
        ("binário.bin", Enumerable.Range(0, 4096).Select(i => (byte)((i * 31) ^ (i >> 3))).ToArray()),
    ];

    public const string Srt = "1\r\n00:00:00,500 --> 00:00:02,000\r\nCiranda, <i>cirandinha</i>\r\n\r\n2\r\n00:00:02,250 --> 00:00:04,750\r\nvamos todos cirandar\r\ncom ação e emoção\r\n\r\n3\r\n00:01:02,003 --> 00:01:05,000\r\n<b>Fim</b>\r\n\r\n";

    public const string Vtt = "WEBVTT\n\nNOTE gerado pelos testes\n\n00:00.500 --> 00:02.000 align:center\nCiranda, <i>cirandinha</i>\n\nsegunda\n00:00:02.250 --> 00:00:04.750\nvamos todos cirandar\ncom ação e emoção\n\n00:01:02.003 --> 00:01:05.000\n<b>Fim</b>\n";

    private static MagickImage Picture(bool alpha)
    {
        var image = new MagickImage(alpha ? MagickColors.Transparent : MagickColors.White, Width, Height);
        new Drawables()
            .FillColor(new MagickColor("#3DCCC7")).Rectangle(10, 10, Width - 10, Height / 2.0)
            .FillColor(new MagickColor("#FF5E5B")).Circle(Width / 2.0, Height / 2.0, Width / 2.0, (Height / 2.0) + 60)
            .FillColor(new MagickColor("#FFB238")).Rectangle(20, Height - 60, Width - 20, Height - 20)
            .Draw(image);
        image.Depth = 8;
        return image;
    }

    private static void Write(MagickImage image, string path, MagickFormat format)
    {
        using var stream = File.Create(path);
        image.Write(stream, format);
    }

    private static bool Ffmpeg(string output, IEnumerable<string> inputs, IEnumerable<string> codec)
    {
        string ffmpeg = Locator.FfmpegPath ?? throw new InvalidOperationException("FFmpeg is required to generate media fixtures (run engines/fetch.ps1).");
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y" };
        args.AddRange(inputs);
        args.AddRange(codec);
        args.AddRange(["-map_metadata", "-1", "-fflags", "+bitexact", output]);
        var result = ProcessRunner.RunAsync(ffmpeg, args, new ProcessRunOptions { EngineName = "FFmpeg", Timeout = TimeSpan.FromMinutes(2) }, CancellationToken.None)
            .GetAwaiter().GetResult();
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Fixture generation failed for {output}: {result.StderrTail}");
        }

        return true;
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Ciranda.sln")))
            {
                return Path.Combine(dir.FullName, "tests", "fixtures-out", $"v{Version}");
            }
        }

        return Path.Combine(Path.GetTempPath(), "ciranda-fixtures", $"v{Version}");
    }
}
