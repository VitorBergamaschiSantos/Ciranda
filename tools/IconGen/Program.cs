using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ciranda.App.Wheel;

namespace IconGen;

/// <summary>Usage: IconGen &lt;output-folder&gt;. Writes ciranda.ico (16–256 px) and ciranda-{size}.png.</summary>
internal static class Program
{
    // Tropical palette, one colour per "dancer", clockwise from the top.
    private static readonly Color[] Palette =
    [
        Color.FromRgb(0xFF, 0x5E, 0x5B),
        Color.FromRgb(0xFF, 0xB2, 0x38),
        Color.FromRgb(0x3D, 0xCC, 0xC7),
        Color.FromRgb(0x2D, 0x9C, 0xDB),
        Color.FromRgb(0x8E, 0x6C, 0xEF),
        Color.FromRgb(0xF2, 0x5C, 0xA2),
    ];

    [STAThread]
    private static int Main(string[] args)
    {
        string output = args.Length > 0 ? args[0] : Directory.GetCurrentDirectory();
        Directory.CreateDirectory(output);
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
        var pngs = new List<(int Size, byte[] Data)>();
        foreach (int size in sizes)
        {
            byte[] png = Render(size);
            pngs.Add((size, png));
            if (size is 32 or 64 or 256)
            {
                File.WriteAllBytes(Path.Combine(output, $"ciranda-{size}.png"), png);
            }
        }

        WriteIco(Path.Combine(output, "ciranda.ico"), pngs);
        Console.WriteLine($"Wrote ciranda.ico ({sizes.Length} sizes) to {output}");
        return 0;
    }

    private static byte[] Render(int size)
    {
        double r = size / 2.0;
        var center = new Point(r, r);
        double ro = r * 0.97;
        double ri = r * 0.42;
        double gap = Math.Max(r * 0.10, 1.3);
        double corner = Math.Max(r * 0.085, 0.8);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            for (int i = 0; i < Palette.Length; i++)
            {
                var geometry = SliceGeometry.Create(center, ri, ro, i, Palette.Length, gap, corner);
                var c = Palette[i];
                var brush = new LinearGradientBrush(Lighten(c, 0.18), c, new Point(0, 0), new Point(0, 1));
                brush.Freeze();
                dc.DrawGeometry(brush, null, geometry);
            }
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static Color Lighten(Color c, double amount) => Color.FromRgb(
        (byte)(c.R + (255 - c.R) * amount),
        (byte)(c.G + (255 - c.G) * amount),
        (byte)(c.B + (255 - c.B) * amount));

    /// <summary>Writes a Vista+ ICO whose entries are PNG-compressed.</summary>
    private static void WriteIco(string path, List<(int Size, byte[] Data)> images)
    {
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((ushort)0);
        w.Write((ushort)1);
        w.Write((ushort)images.Count);
        int offset = 6 + 16 * images.Count;
        foreach (var (size, data) in images)
        {
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((ushort)1);
            w.Write((ushort)32);
            w.Write(data.Length);
            w.Write(offset);
            offset += data.Length;
        }

        foreach (var (_, data) in images)
        {
            w.Write(data);
        }
    }
}
