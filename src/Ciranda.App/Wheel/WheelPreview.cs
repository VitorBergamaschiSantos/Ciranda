using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Ciranda.Core.Catalog;
using Ciranda.Core.Settings;
using Ciranda.Core.Wheel;

namespace Ciranda.App.Wheel;

/// <summary>
/// Development aid: <c>Ciranda.exe --render-preview &lt;folder&gt;</c> renders every style × theme over a
/// colourful wallpaper into PNGs (used for design review and the README screenshots).
/// </summary>
public static class WheelPreview
{
    public static void RenderAll(string folder)
    {
        Directory.CreateDirectory(folder);
        var accent = Color.FromRgb(0x00, 0x67, 0xC0);
        var cases = new (string Name, WheelKind Kind, string[] Files, int Selected, bool Disable)[]
        {
            ("convert-jpg", WheelKind.Convert, ["férias na praia 2024 (final).jpg"], 0, false),
            ("tools-video", WheelKind.Tools, ["clip.mp4"], 3, false),
            ("actions", WheelKind.Actions, ["pasta"], 1, false),
            ("convert-srt", WheelKind.Convert, ["legenda.srt"], 1, false),
            ("convert-pptx-disabled", WheelKind.Convert, ["slides.pptx"], 0, true),
            ("tools-two-images", WheelKind.Tools, ["a.jpg", "b.png"], -1, false),
        };
        foreach (var style in Enum.GetValues<WheelStyle>())
        {
            foreach (bool dark in new[] { false, true })
            {
                foreach (var c in cases)
                {
                    var items = c.Files.Select(f => FileClassifier.Classify(f, f == "pasta")).ToList();
                    IEngineAvailabilityPreview engines = c.Disable ? new MissingOffice() : new AllAvailable();
                    var model = WheelBuilder.Build(c.Kind, items, engines);
                    var metrics = WheelMetrics.For(WheelSize.Medium);
                    var palette = WheelPalette.For(style, dark, accent);
                    string file = Path.Combine(folder, $"{style}-{(dark ? "dark" : "light")}-{c.Name}.png".ToLowerInvariant());
                    Render(model, metrics, palette, c.Selected, file);
                }
            }
        }
    }

    /// <summary>One wheel (Convert, a photo) for the Appearance settings page.</summary>
    public static BitmapSource RenderOne(WheelStyle style, bool dark, Color accent, WheelSize size, bool formatColors = true)
    {
        var model = WheelBuilder.Build(WheelKind.Convert, [FileClassifier.Classify("foto.jpg", false)], new AllAvailable());
        return RenderBitmap(model, WheelMetrics.For(size), WheelPalette.For(style, dark, accent) with { FormatColors = formatColors }, 1);
    }

    private static void Render(WheelModel model, WheelMetrics metrics, WheelPalette palette, int selected, string file)
    {
        var bitmap = RenderBitmap(model, metrics, palette, selected);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }

    private static BitmapSource RenderBitmap(WheelModel model, WheelMetrics metrics, WheelPalette palette, int selected)
    {
        const double scale = 1.5;
        var wallpaper = Wallpaper(metrics.WindowWidth, metrics.WindowHeight, palette.Dark, scale);
        BitmapSource? backdrop = null;
        if (palette.Style == WheelStyle.Glass)
        {
            var blurred = new Image { Source = wallpaper, Width = metrics.WindowWidth, Height = metrics.WindowHeight, Effect = new BlurEffect { Radius = 28 } };
            backdrop = Snapshot(blurred, metrics.WindowWidth, metrics.WindowHeight, 0.5);
        }
        else if (palette.Style == WheelStyle.Liquid)
        {
            backdrop = wallpaper; // sharp, at the same pixel scale as the snapshot
        }

        var view = new WheelView();
        view.Open(model, metrics, palette, backdrop, animate: true);
        view.Select(selected);
        view.Settle();
        var grid = new Grid { Width = metrics.WindowWidth, Height = metrics.WindowHeight };
        grid.Children.Add(new Image { Source = wallpaper, Stretch = Stretch.Fill });
        grid.Children.Add(view);
        var bitmap = Snapshot(grid, metrics.WindowWidth, metrics.WindowHeight, scale);
        view.Stop();
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource Snapshot(FrameworkElement element, double width, double height, double scale)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(element);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>A busy, colourful background with some text, so the glass styles have something to blur and refract.</summary>
    private static BitmapSource Wallpaper(double w, double h, bool dark, double scale)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(dark ? Color.FromRgb(0x10, 0x18, 0x30) : Color.FromRgb(0xC9, 0xE4, 0xFF),
                dark ? Color.FromRgb(0x2A, 0x10, 0x3A) : Color.FromRgb(0xFF, 0xE0, 0xEC), 35), null, new Rect(0, 0, w, h));
            var colors = new[] { Colors.Coral, Colors.Gold, Colors.MediumSeaGreen, Colors.DeepSkyBlue, Colors.MediumOrchid, Colors.Tomato };
            for (int i = 0; i < 9; i++)
            {
                var color = colors[i % colors.Length];
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(dark ? (byte)150 : (byte)200, color.R, color.G, color.B)), null,
                    new Point(((i * 97) % (int)w) + 10, ((i * 61) % (int)h) + 20), 30 + (i * 6), 30 + (i * 6));
            }

            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), null, new Rect(w * 0.08, h * 0.62, w * 0.5, 14));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(180, 20, 20, 30)), null, new Rect(w * 0.1, h * 0.18, w * 0.6, 8));
            var typeface = new Typeface(WheelView.TextFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var ink = new SolidColorBrush(dark ? Color.FromArgb(200, 235, 235, 245) : Color.FromArgb(210, 20, 20, 30));
            for (int line = 0; line < 14; line++)
            {
                var text = new FormattedText("Relatório final.pdf   Férias 2024   Planilha de custos.xlsx", System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, typeface, 11, ink, scale);
                dc.DrawText(text, new Point(6 - ((line % 3) * 40), 8 + (line * 26)));
            }
        }

        var rtb = new RenderTargetBitmap((int)Math.Round(w * scale), (int)Math.Round(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    private interface IEngineAvailabilityPreview : Core.Engines.IEngineAvailability
    {
    }

    private sealed class AllAvailable : IEngineAvailabilityPreview
    {
        public Core.Engines.EngineStatus GetStatus(EngineId id) => new(id, Core.Engines.EngineState.BuiltIn);
    }

    private sealed class MissingOffice : IEngineAvailabilityPreview
    {
        public Core.Engines.EngineStatus GetStatus(EngineId id) =>
            new(id, id is EngineId.PowerPoint or EngineId.LibreOffice ? Core.Engines.EngineState.Missing : Core.Engines.EngineState.BuiltIn);
    }
}
