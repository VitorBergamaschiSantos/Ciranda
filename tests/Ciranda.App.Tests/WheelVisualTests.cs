using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Ciranda.App.Wheel;
using Ciranda.Core.Catalog;
using FluentAssertions;
using Xunit;

namespace Ciranda.App.Tests;

public sealed class WheelVisualTests
{
    [Fact]
    public void Wheel_window_stays_transparent_when_a_theme_background_is_applied()
    {
        RunOnSta(() =>
        {
            var window = new WheelWindow();
            new WindowInteropHelper(window).EnsureHandle();
            // What WPF-UI's theme manager does to Application.MainWindow (the bug: a grey square around the wheel).
            Wpf.Ui.Appearance.WindowBackgroundManager.UpdateBackground(window, Wpf.Ui.Appearance.ApplicationTheme.Dark, Wpf.Ui.Controls.WindowBackdropType.Mica);
            window.Background = Brushes.DimGray;
            window.Background.Should().BeOfType<SolidColorBrush>().Which.Color.A.Should().Be(0);
            window.Close();
        });
    }

    [Fact]
    public void Liquid_glass_keeps_the_background_sharp_inside_and_bends_it_at_the_rim()
    {
        RunOnSta(() =>
        {
            const int size = 200;
            var pixels = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int i = ((y * size) + x) * 4;
                    pixels[i] = (byte)(x * 255 / size);          // B ramps left → right
                    pixels[i + 1] = (byte)((x / 6) % 2 * 200);    // G stripes
                    pixels[i + 2] = (byte)(y * 255 / size);       // R ramps top → bottom
                    pixels[i + 3] = 255;
                }
            }

            var source = new LiquidSource(pixels, size, size, 1);
            var optics = new GlassOptics { Bevel = 14, Refraction = 6, Dispersion = 0, Specular = 0, EdgeLight = 0, Shade = 0 };
            var plate = source.Clone();
            var layer = LiquidGlass.Render(source, new CircleGlass(new Point(100, 100), 60), optics, compositeInto: plate);

            // Flat middle: exactly what is behind.
            plate.PixelAt(100, 100).Should().Be(source.PixelAt(100, 100));
            plate.PixelAt(80, 120).Should().Be(source.PixelAt(80, 120));
            // Rim: pulled in from further inside, so it differs from what is right behind it.
            int differing = 0;
            for (int y = 95; y < 105; y++)
            {
                if (plate.PixelAt(158, y) != source.PixelAt(158, y))
                {
                    differing++;
                }
            }

            differing.Should().BeGreaterThan(5);
            // Outside: untouched and transparent in the layer.
            plate.PixelAt(100, 30).Should().Be(source.PixelAt(100, 30));
            var bytes = new byte[layer.Bounds.Width * layer.Bounds.Height * 4];
            layer.Bitmap.CopyPixels(bytes, layer.Bounds.Width * 4, 0);
            int corner = 3; // alpha of the top-left pixel of the bounding box (outside the circle)
            bytes[corner].Should().Be(0);
            layer.MeanLuminance.Should().BeInRange(0.05, 0.95);
        });
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(10)]
    public void Sector_glass_has_the_shape_of_the_drawn_slice(int count)
    {
        RunOnSta(() =>
        {
            var metrics = WheelMetrics.For(Core.Settings.WheelSize.Medium);
            var c = metrics.Center;
            double fillet = SliceGeometry.FilletRadius(metrics.SliceInnerRadius, metrics.SliceOuterRadius, count, metrics.Gap, metrics.CornerRadius);
            for (int index = 0; index < count; index++)
            {
                var geometry = SliceGeometry.Create(c, metrics.SliceInnerRadius, metrics.SliceOuterRadius, index, count, metrics.Gap, metrics.CornerRadius);
                var shape = new SectorGlass(c, metrics.SliceInnerRadius, metrics.SliceOuterRadius, Core.Wheel.WheelMath.CenterAngle(index, count),
                    Math.PI / count, metrics.Gap / 2, fillet, geometry.Bounds);
                int checkedPoints = 0;
                for (double y = c.Y - metrics.DiskRadius; y <= c.Y + metrics.DiskRadius; y += 3)
                {
                    for (double x = c.X - metrics.DiskRadius; x <= c.X + metrics.DiskRadius; x += 3)
                    {
                        double d = shape.Distance(x, y);
                        if (Math.Abs(d) < 0.75)
                        {
                            continue; // on the edge: anti-aliasing decides
                        }

                        geometry.FillContains(new Point(x, y)).Should().Be(d < 0, $"slice {index}/{count} at ({x}, {y}), distance {d:0.00}");
                        checkedPoints++;
                    }
                }

                checkedPoints.Should().BeGreaterThan(1000);
            }
        });
    }

    [Fact]
    public void Every_convert_target_has_a_readable_colour_distinct_from_its_wheel_neighbours()
    {
        foreach (var category in FormatCatalog.Categories)
        {
            var targets = category.ConvertTargets;
            foreach (string id in targets)
            {
                FormatColors.For(id).Should().NotBeNull($"{id} needs a colour");
                ContrastWithWhite(FormatColors.For(id)!.Value).Should().BeGreaterThanOrEqualTo(4.5, $"white text on {id}");
            }

            for (int i = 0; i < targets.Count; i++)
            {
                for (int j = i + 1; j < targets.Count; j++)
                {
                    bool neighbours = j == i + 1 || (i == 0 && j == targets.Count - 1);
                    double difference = DeltaE2000(FormatColors.For(targets[i])!.Value, FormatColors.For(targets[j])!.Value);
                    difference.Should().BeGreaterThanOrEqualTo(neighbours ? 15 : 10, $"{targets[i]} vs {targets[j]} on the {category.Category} wheel");
                }
            }
        }
    }

    [Fact]
    public void Slices_light_up_in_their_format_colour_only_on_the_convert_wheel()
    {
        var accent = Colors.DodgerBlue;
        var palette = WheelPalette.For(Core.Settings.WheelStyle.Liquid, dark: false, accent);
        var docx = new Core.Wheel.WheelSlice("docx", SliceKind.Format, "DOCX", "", null, true, null, []);
        var tool = new Core.Wheel.WheelSlice(FormatCatalog.ToolIds.Compress, SliceKind.Tool, "Comprimir", "", null, true, null, []);
        palette.SliceColor(docx).Should().Be(Color.FromRgb(0x18, 0x5A, 0xBD));
        palette.SliceColor(tool).Should().Be(accent);
        (palette with { FormatColors = false }).SliceColor(docx).Should().Be(accent);
    }

    [Fact]
    public void Every_style_and_theme_renders_the_preview_set()
    {
        string folder = Environment.GetEnvironmentVariable("CIRANDA_PREVIEW_DIR")
            ?? Path.Combine(Path.GetTempPath(), "ciranda-preview-tests", Guid.NewGuid().ToString("N")[..8]);
        try
        {
            RunOnSta(() => WheelPreview.RenderAll(folder));
            var files = Directory.GetFiles(folder, "*.png");
            files.Length.Should().Be(Enum.GetValues<Core.Settings.WheelStyle>().Length * 2 * 6);
            files.Should().OnlyContain(f => new FileInfo(f).Length > 10_000);
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("CIRANDA_PREVIEW_DIR") is null)
            {
                Directory.Delete(folder, true);
            }
        }
    }

    private static double ContrastWithWhite(Color c) => 1.05 / (RelativeLuminance(c) + 0.05);

    private static double RelativeLuminance(Color c) => (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));

    private static double Linear(byte channel)
    {
        double v = channel / 255.0;
        return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    private static (double L, double A, double B) Lab(Color c)
    {
        double r = Linear(c.R), g = Linear(c.G), b = Linear(c.B);
        double x = ((0.4124 * r) + (0.3576 * g) + (0.1805 * b)) / 0.95047;
        double y = (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
        double z = ((0.0193 * r) + (0.1192 * g) + (0.9505 * b)) / 1.08883;
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : (7.787 * t) + (16.0 / 116);
        return ((116 * F(y)) - 16, 500 * (F(x) - F(y)), 200 * (F(y) - F(z)));
    }

    /// <summary>CIEDE2000 colour difference.</summary>
    private static double DeltaE2000(Color first, Color second)
    {
        var (l1, a1, b1) = Lab(first);
        var (l2, a2, b2) = Lab(second);
        static double Rad(double deg) => deg * Math.PI / 180;
        static double Deg(double rad) => rad * 180 / Math.PI;
        double c1 = Math.Sqrt((a1 * a1) + (b1 * b1)), c2 = Math.Sqrt((a2 * a2) + (b2 * b2));
        double cMean = (c1 + c2) / 2;
        double g = 0.5 * (1 - Math.Sqrt(Math.Pow(cMean, 7) / (Math.Pow(cMean, 7) + Math.Pow(25, 7))));
        double a1p = (1 + g) * a1, a2p = (1 + g) * a2;
        double c1p = Math.Sqrt((a1p * a1p) + (b1 * b1)), c2p = Math.Sqrt((a2p * a2p) + (b2 * b2));
        double h1p = (Deg(Math.Atan2(b1, a1p)) + 360) % 360, h2p = (Deg(Math.Atan2(b2, a2p)) + 360) % 360;
        double dL = l2 - l1, dC = c2p - c1p;
        double dh = c1p * c2p == 0 ? 0 : h2p - h1p;
        if (dh > 180)
        {
            dh -= 360;
        }
        else if (dh < -180)
        {
            dh += 360;
        }

        double dH = 2 * Math.Sqrt(c1p * c2p) * Math.Sin(Rad(dh / 2));
        double lMean = (l1 + l2) / 2, cpMean = (c1p + c2p) / 2;
        double hMean = c1p * c2p == 0 ? h1p + h2p
            : Math.Abs(h1p - h2p) <= 180 ? (h1p + h2p) / 2
            : h1p + h2p < 360 ? (h1p + h2p + 360) / 2 : (h1p + h2p - 360) / 2;
        double t = 1 - (0.17 * Math.Cos(Rad(hMean - 30))) + (0.24 * Math.Cos(Rad(2 * hMean))) + (0.32 * Math.Cos(Rad((3 * hMean) + 6))) - (0.20 * Math.Cos(Rad((4 * hMean) - 63)));
        double dTheta = 30 * Math.Exp(-Math.Pow((hMean - 275) / 25, 2));
        double rc = 2 * Math.Sqrt(Math.Pow(cpMean, 7) / (Math.Pow(cpMean, 7) + Math.Pow(25, 7)));
        double sl = 1 + (0.015 * Math.Pow(lMean - 50, 2) / Math.Sqrt(20 + Math.Pow(lMean - 50, 2)));
        double sc = 1 + (0.045 * cpMean), sh = 1 + (0.015 * cpMean * t);
        double rt = -Math.Sin(Rad(2 * dTheta)) * rc;
        return Math.Sqrt(Math.Pow(dL / sl, 2) + Math.Pow(dC / sc, 2) + Math.Pow(dH / sh, 2) + (rt * (dC / sc) * (dH / sh)));
    }

    private static void RunOnSta(Action body)
    {
        // Without an Application, the pack:// scheme (fonts, assets) is registered on first use of PackUriHelper.
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
