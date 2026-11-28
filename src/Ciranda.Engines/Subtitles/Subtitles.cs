using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ciranda.Core.Catalog;
using Ciranda.Engines.Conversion;

namespace Ciranda.Engines.Subtitles;

/// <summary>One subtitle cue. Text keeps &lt;i&gt;/&lt;b&gt;/&lt;u&gt; markup (common to SRT and VTT).</summary>
public sealed record Cue(TimeSpan Start, TimeSpan End, string Text);

/// <summary>Parses and writes SRT and WebVTT, keeping every cue's timing exactly.</summary>
public static partial class SubtitleFormat
{
    static SubtitleFormat() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Reads text with BOM detection; files that are not valid UTF-8 are read as Windows-1252.</summary>
    public static string ReadText(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1252).GetString(bytes);
        }
    }

    public static IReadOnlyList<Cue> Parse(string text)
    {
        var cues = new List<Cue>();
        var blocks = BlockSplit().Split(text.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n', '﻿', ' '));
        foreach (var block in blocks)
        {
            var lines = block.Split('\n');
            int timingLine = Array.FindIndex(lines, l => l.Contains("-->", StringComparison.Ordinal));
            if (timingLine < 0)
            {
                continue; // WEBVTT header, NOTE, STYLE, REGION blocks
            }

            var match = Timing().Match(lines[timingLine]);
            if (!match.Success)
            {
                continue;
            }

            var start = ParseTime(match.Groups["start"].Value);
            var end = ParseTime(match.Groups["end"].Value);
            string body = string.Join('\n', lines.Skip(timingLine + 1)).TrimEnd();
            cues.Add(new Cue(start, end, body));
        }

        return cues;
    }

    public static string ToSrt(IReadOnlyList<Cue> cues)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            sb.Append(i + 1).Append("\r\n");
            sb.Append(FormatTime(c.Start, ',')).Append(" --> ").Append(FormatTime(c.End, ',')).Append("\r\n");
            sb.Append(VttOnlyTags().Replace(c.Text, string.Empty).Replace("\n", "\r\n")).Append("\r\n\r\n");
        }

        return sb.ToString();
    }

    public static string ToVtt(IReadOnlyList<Cue> cues)
    {
        var sb = new StringBuilder("WEBVTT\n\n");
        foreach (var c in cues)
        {
            sb.Append(FormatTime(c.Start, '.')).Append(" --> ").Append(FormatTime(c.End, '.')).Append('\n');
            sb.Append(SrtFontTags().Replace(c.Text, string.Empty)).Append("\n\n");
        }

        return sb.ToString();
    }

    /// <summary>Only the spoken text: no timing, no tags, one cue per line.</summary>
    public static string ToPlainText(IReadOnlyList<Cue> cues)
    {
        var sb = new StringBuilder();
        foreach (var c in cues)
        {
            string text = System.Net.WebUtility.HtmlDecode(AnyTag().Replace(c.Text, string.Empty));
            text = string.Join(' ', text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (text.Length > 0)
            {
                sb.Append(text).Append("\r\n");
            }
        }

        return sb.ToString();
    }

    public static TimeSpan ParseTime(string value)
    {
        value = value.Trim().Replace(',', '.');
        string[] parts = value.Split(':');
        int h = 0, m;
        double s;
        if (parts.Length == 3)
        {
            h = int.Parse(parts[0], CultureInfo.InvariantCulture);
            m = int.Parse(parts[1], CultureInfo.InvariantCulture);
            s = double.Parse(parts[2], CultureInfo.InvariantCulture);
        }
        else
        {
            m = int.Parse(parts[0], CultureInfo.InvariantCulture);
            s = double.Parse(parts[1], CultureInfo.InvariantCulture);
        }

        return new TimeSpan(0, h, m, 0) + TimeSpan.FromMilliseconds(Math.Round(s * 1000));
    }

    public static string FormatTime(TimeSpan t, char separator) =>
        string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}{3}{4:000}", (int)t.TotalHours, t.Minutes, t.Seconds, separator, t.Milliseconds);

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex BlockSplit();

    [GeneratedRegex(@"(?<start>(\d+:)?\d{1,2}:\d{2}[.,]\d{1,3})\s*-->\s*(?<end>(\d+:)?\d{1,2}:\d{2}[.,]\d{1,3})")]
    private static partial Regex Timing();

    /// <summary>VTT voice/class/timestamp tags that SRT players do not understand.</summary>
    [GeneratedRegex(@"</?(v|c|lang|ruby|rt)(\.[^ >]*)?( [^>]*)?>|<\d{2}:\d{2}[^>]*>")]
    private static partial Regex VttOnlyTags();

    /// <summary>SRT &lt;font&gt; tags are not valid WebVTT.</summary>
    [GeneratedRegex(@"</?font[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex SrtFontTags();

    [GeneratedRegex(@"<[^>]+>|\{\\[^}]*\}")]
    private static partial Regex AnyTag();
}

/// <summary>SRT ↔ VTT and subtitles → TXT. Output is UTF-8 (with BOM for SRT, which older players need).</summary>
public sealed class SubtitleConverter : IConverter
{
    public bool Supports(Category category, string routeName) => category == Category.Subtitle && routeName == "builtin";

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionContext context, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            var cues = SubtitleFormat.Parse(SubtitleFormat.ReadText(context.InputPath));
            if (cues.Count == 0)
            {
                throw Media.Ffmpeg.Corrupt(context.InputPath, "No cues found.");
            }

            string text = context.ToFormat switch
            {
                "srt" => SubtitleFormat.ToSrt(cues),
                "vtt" => SubtitleFormat.ToVtt(cues),
                _ => SubtitleFormat.ToPlainText(cues),
            };
            using var output = context.Output.NewFile(context.BaseName, context.TargetExtension);
            File.WriteAllText(output.TempPath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: context.ToFormat != "vtt"));
            return [output.Commit()];
        }, cancellationToken);
}
