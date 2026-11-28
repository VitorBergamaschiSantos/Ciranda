using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ciranda.Core.Catalog;
using Ciranda.Core.Engines;
using ImageMagick;

namespace Ciranda.Engines;

/// <summary>Probes which encoders can actually write HEIC and AVIF on this machine (by encoding a tiny image).</summary>
public static class ImageCapabilities
{
    /// <summary>WIC container GUID of the Windows HEIF codec (HEIF Image Extensions).</summary>
    public static readonly Guid WicHeifContainer = new("E1E62521-6787-405B-A339-500715B5763F");

    private static readonly Lazy<bool> MagickHeic = new(() => CanMagickWrite(MagickFormat.Heic));
    private static readonly Lazy<bool> MagickAvif = new(() => CanMagickWrite(MagickFormat.Avif));
    private static readonly Lazy<bool> WicHeif = new(CanWicWriteHeif);

    public static bool MagickCanWriteHeic => MagickHeic.Value;

    public static bool MagickCanWriteAvif => MagickAvif.Value;

    public static bool WicCanWriteHeic => WicHeif.Value;

    public static EngineStatus ProbeHeifEncoder()
    {
        if (MagickCanWriteHeic)
        {
            return new EngineStatus(EngineId.HeifEncoder, EngineState.BuiltIn, Detail: "Magick.NET (libheif)");
        }

        if (WicCanWriteHeic)
        {
            return new EngineStatus(EngineId.HeifEncoder, EngineState.System, Detail: "Windows HEIF (WIC)");
        }

        return new EngineStatus(EngineId.HeifEncoder, EngineState.Missing,
            Detail: "Magick.NET não grava HEIC e o codificador HEIF/HEVC do Windows não está instalado");
    }

    public static EngineStatus ProbeAvifEncoder(Func<EngineStatus> ffmpeg, string? ffmpegPath)
    {
        if (MagickCanWriteAvif)
        {
            return new EngineStatus(EngineId.AvifEncoder, EngineState.BuiltIn, Detail: "Magick.NET (libheif/aom)");
        }

        if (ffmpeg().IsAvailable && ffmpegPath is not null)
        {
            return new EngineStatus(EngineId.AvifEncoder, EngineState.Bundled, ffmpegPath, Detail: "FFmpeg (libaom-av1)");
        }

        return new EngineStatus(EngineId.AvifEncoder, EngineState.Missing);
    }

    private static bool CanMagickWrite(MagickFormat format)
    {
        try
        {
            var info = MagickFormatInfo.Create(format);
            if (info is null || !info.SupportsWriting)
            {
                return false;
            }

            using var image = new MagickImage(MagickColors.Coral, 16, 16);
            using var ms = new MemoryStream();
            image.Write(ms, format);
            return ms.Length > 0;
        }
        catch (MagickException)
        {
            return false;
        }
    }

    private static bool CanWicWriteHeif()
    {
        try
        {
            var pixels = new byte[16 * 16 * 4];
            Array.Fill(pixels, (byte)0x80);
            var source = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 16 * 4);
            var encoder = BitmapEncoder.Create(WicHeifContainer);
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.Length > 0;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException or FileFormatException)
        {
            return false;
        }
    }
}
