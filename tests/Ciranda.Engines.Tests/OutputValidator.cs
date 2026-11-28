using System.Security.Cryptography;
using Ciranda.Core.Catalog;
using Ciranda.Engines.Archives;
using Ciranda.Engines.Media;
using Ciranda.Engines.Subtitles;
using Ciranda.Fixtures;
using ImageMagick;
using UglyToad.PdfPig;

namespace Ciranda.Engines.Tests;

/// <summary>Checks that a conversion output really is what the target format promises.</summary>
internal static class OutputValidator
{
    public static async Task ValidateAsync(Category category, string from, string to, string input, string output)
    {
        (File.Exists(output) || Directory.Exists(output)).Should().BeTrue($"{output} should exist");
        if (category is Category.Pdf or Category.Document or Category.Presentation or Category.Spreadsheet or Category.Epub)
        {
            DocumentValidator.Validate(category, from, to, input, output);
            return;
        }

        new FileInfo(output).Length.Should().BeGreaterThan(0);
        switch (to)
        {
            case "mp4" or "mov" or "mkv" or "webm" or "avi" or "wmv" or "gif":
                await ValidateVideoAsync(input, output, expectAudio: to != "gif");
                break;
            case "mp3" or "m4a" or "wav" or "flac" or "ogg" or "opus" or "aiff" or "wma":
                await ValidateAudioAsync(input, output);
                break;
            case "jpg" or "png" or "webp" or "heic" or "tiff" or "avif" or "bmp" when category == Category.Image:
                ValidateImage(input, from, output, to);
                break;
            case "pdf" when category == Category.Image:
                using (var pdf = PdfDocument.Open(output))
                {
                    pdf.NumberOfPages.Should().Be(1);
                }

                break;
            case "srt" or "vtt" or "txt" when category == Category.Subtitle:
                ValidateSubtitle(output, to);
                break;
            case "zip" or "tar" or "gzip" when category == Category.Archive:
                ArchiveHashes(output, to).Should().BeEquivalentTo(ArchiveHashes(input, from), "the archive must keep every member byte-for-byte");
                break;
            default:
                throw new InvalidOperationException($"No validator for {category} → {to}.");
        }
    }

    private static async Task ValidateVideoAsync(string input, string output, bool expectAudio)
    {
        var ffmpeg = Engines.Set.Ffmpeg;
        var source = await ffmpeg.ProbeAsync(input, CancellationToken.None);
        var result = await ffmpeg.ProbeAsync(output, CancellationToken.None);
        result.Video.Should().NotBeNull("the output must have a video stream");
        result.DisplaySize.Should().Be(source.DisplaySize, "dimensions are preserved");
        result.Duration.Should().BeApproximately(source.Duration!.Value, 0.2);
        if (expectAudio && source.Audio is not null)
        {
            result.Audio.Should().NotBeNull("audio is kept");
        }
    }

    private static async Task ValidateAudioAsync(string input, string output)
    {
        var ffmpeg = Engines.Set.Ffmpeg;
        var source = await ffmpeg.ProbeAsync(input, CancellationToken.None);
        var result = await ffmpeg.ProbeAsync(output, CancellationToken.None);
        result.Audio.Should().NotBeNull("the output must have an audio stream");
        result.Duration.Should().BeApproximately(source.Duration!.Value, 0.2);
    }

    private static void ValidateImage(string input, string from, string output, string to)
    {
        var expected = to switch
        {
            "jpg" => MagickFormat.Jpeg,
            "png" => MagickFormat.Png,
            "webp" => MagickFormat.WebP,
            "heic" => MagickFormat.Heic,
            "tiff" => MagickFormat.Tiff,
            "avif" => MagickFormat.Avif,
            _ => MagickFormat.Bmp3,
        };
        using var stream = File.OpenRead(output);
        using var image = new MagickImage(stream);
        if (expected is MagickFormat.Bmp3)
        {
            image.Format.Should().BeOneOf(MagickFormat.Bmp, MagickFormat.Bmp3);
        }
        else
        {
            image.Format.Should().Be(expected);
        }

        (image.Width, image.Height).Should().Be(((uint)SampleFiles.Width, (uint)SampleFiles.Height), $"{from} → {to} keeps the size");
    }

    private static void ValidateSubtitle(string output, string to)
    {
        string text = SubtitleFormat.ReadText(output);
        if (to == "txt")
        {
            text.Should().Contain("Ciranda, cirandinha").And.Contain("vamos todos cirandar com ação e emoção").And.Contain("Fim");
            text.Should().NotContain("<").And.NotContain("-->");
            return;
        }

        if (to == "vtt")
        {
            text.Should().StartWith("WEBVTT");
        }

        var cues = SubtitleFormat.Parse(text);
        cues.Select(c => (c.Start, c.End)).Should().Equal(
            (TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(2000)),
            (TimeSpan.FromMilliseconds(2250), TimeSpan.FromMilliseconds(4750)),
            (new TimeSpan(0, 0, 1, 2, 3), new TimeSpan(0, 0, 1, 5, 0)));
        cues[0].Text.Should().Be("Ciranda, <i>cirandinha</i>");
        cues[1].Text.Should().Be("vamos todos cirandar\ncom ação e emoção");
    }

    /// <summary>Member path → SHA-256 for every file in an archive (directories excluded).</summary>
    public static Dictionary<string, string> ArchiveHashes(string path, string formatId)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        ArchiveIO.Read(path, formatId, long.MaxValue, (item, data) =>
        {
            if (!item.IsDirectory && data is not null)
            {
                result[item.Name] = Convert.ToHexString(SHA256.HashData(data));
            }
        }, CancellationToken.None);
        return result;
    }
}
