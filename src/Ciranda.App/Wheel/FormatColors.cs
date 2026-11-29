using System.Windows.Media;

namespace Ciranda.App.Wheel;

/// <summary>
/// One colour per target format for the Convert wheel (the slice lights up in it and carries a small mark of it
/// at rest). Office formats keep their well-known colours (Word blue, Excel green, PowerPoint orange, PDF red);
/// the rest were chosen so that every pair shown in the same wheel is clearly different (CIEDE2000 ≥ 10, ≥ 15
/// between neighbours) and white text on each colour has at least 4.5:1 contrast. FormatColorTests checks both.
/// </summary>
public static class FormatColors
{
    private static readonly Dictionary<string, Color> ByFormat = new(StringComparer.Ordinal)
    {
        // Images
        ["jpg"] = Hex(0xA16207),
        ["png"] = Hex(0xBE185D),
        ["webp"] = Hex(0x6D28D9),
        ["heic"] = Hex(0x4D7C0F),
        ["tiff"] = Hex(0x0E7490),
        ["avif"] = Hex(0x047857),
        ["bmp"] = Hex(0xA21CAF),
        ["pdf"] = Hex(0xD32F2F),
        // Video
        ["mp4"] = Hex(0x6D28D9),
        ["mov"] = Hex(0x0369A1),
        ["mkv"] = Hex(0xBE123C),
        ["webm"] = Hex(0xA16207),
        ["avi"] = Hex(0x047857),
        ["wmv"] = Hex(0x1D4ED8),
        ["gif"] = Hex(0xA21CAF),
        ["mp3"] = Hex(0xC2410C),
        // Audio
        ["m4a"] = Hex(0x0F766E),
        ["wav"] = Hex(0x15803D),
        ["flac"] = Hex(0xA16207),
        ["ogg"] = Hex(0xBE123C),
        ["opus"] = Hex(0x1D4ED8),
        ["aiff"] = Hex(0x0E7490),
        ["wma"] = Hex(0xA21CAF),
        // Documents, presentations, spreadsheets, e-books
        ["docx"] = Hex(0x185ABD),
        ["odt"] = Hex(0x6D28D9),
        ["pptx"] = Hex(0xC43E1C),
        ["xlsx"] = Hex(0x107C41),
        ["epub"] = Hex(0x4D7C0F),
        ["txt"] = Hex(0x6B7280),
        ["md"] = Hex(0x334155),
        ["html"] = Hex(0x0F766E),
        ["ods"] = Hex(0xBE185D),
        ["csv"] = Hex(0x1D4ED8),
        ["tsv"] = Hex(0x4D7C0F),
        // Subtitles and archives
        ["srt"] = Hex(0xC2410C),
        ["vtt"] = Hex(0x7E22CE),
        ["zip"] = Hex(0xB45309),
        ["tar"] = Hex(0x475569),
        ["gzip"] = Hex(0x4D7C0F),
    };

    /// <summary>The colour of a format id (catalog ids such as "docx"), or null when it has none.</summary>
    public static Color? For(string formatId) => ByFormat.TryGetValue(formatId, out var color) ? color : null;

    public static IReadOnlyDictionary<string, Color> All => ByFormat;

    private static Color Hex(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
