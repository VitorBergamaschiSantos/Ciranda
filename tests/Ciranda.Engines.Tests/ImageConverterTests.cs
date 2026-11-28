using System.Security.Cryptography;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using ImageMagick;
using ImageMagick.Drawing;

namespace Ciranda.Engines.Tests;

public class ImageConverterTests
{
    private static string MakeImage(string path, int w, int h, bool alpha = false, MagickFormat? format = null)
    {
        using var image = new MagickImage(alpha ? MagickColors.Transparent : MagickColors.SteelBlue, (uint)w, (uint)h);
        new Drawables().FillColor(MagickColors.Coral).Circle(w / 2.0, h / 2.0, w / 2.0, h / 4.0).Draw(image);
        using var fs = File.Create(path);
        image.Write(fs, format ?? (Path.GetExtension(path).ToLowerInvariant() switch { ".png" => MagickFormat.Png, ".webp" => MagickFormat.WebP, _ => MagickFormat.Jpeg }));
        return path;
    }

    [Fact]
    public async Task Jpg_to_png_keeps_dimensions_and_never_touches_the_original()
    {
        using var dir = new TempDir();
        string jpg = MakeImage(dir.Combine("foto.jpg"), 320, 200);
        byte[] before = SHA256.HashData(File.ReadAllBytes(jpg));

        var job = await Engines.ConvertAsync(jpg, "png");

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        job.Result!.Outputs.Should().Equal(dir.Combine("foto.png"));
        using var png = new MagickImage(dir.Combine("foto.png"));
        png.Format.Should().Be(MagickFormat.Png);
        (png.Width, png.Height).Should().Be((320u, 200u));
        SHA256.HashData(File.ReadAllBytes(jpg)).Should().Equal(before);
        Directory.GetFiles(dir.Path).Should().HaveCount(2, "no temp files are left behind");
    }

    [Fact]
    public async Task Transparent_png_to_jpg_is_flattened_on_white()
    {
        using var dir = new TempDir();
        string png = MakeImage(dir.Combine("logo.png"), 64, 64, alpha: true);

        var job = await Engines.ConvertAsync(png, "jpg");

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        using var jpg = new MagickImage(dir.Combine("logo.jpg"));
        jpg.HasAlpha.Should().BeFalse();
        var corner = jpg.GetPixels().GetPixel(0, 0).ToColor()!;
        corner.R.Should().BeGreaterThan(60000, "transparent areas become white");
    }

    [Fact]
    public async Task Svg_renders_at_its_intrinsic_size()
    {
        using var dir = new TempDir();
        string svg = dir.Combine("icone.svg");
        File.WriteAllText(svg, """<svg xmlns="http://www.w3.org/2000/svg" width="120" height="80"><rect width="120" height="80" fill="#ff5e5b"/><circle cx="60" cy="40" r="30" fill="#fff"/></svg>""");

        var job = await Engines.ConvertAsync(svg, "png");

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        using var png = new MagickImage(dir.Combine("icone.png"));
        (png.Width, png.Height).Should().Be((120u, 80u));
    }

    [SkippableFact]
    public async Task Jpg_to_heic_uses_an_available_encoder()
    {
        Skip.IfNot(Engines.Locator.IsAvailable(EngineId.HeifEncoder), "No HEIC encoder on this machine (install the HEIF + HEVC extensions).");
        using var dir = new TempDir();
        string jpg = MakeImage(dir.Combine("foto.jpg"), 256, 192);

        var job = await Engines.ConvertAsync(jpg, "heic");

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        using var heic = new MagickImage(dir.Combine("foto.heic"));
        (heic.Width, heic.Height).Should().Be((256u, 192u));
    }

    [Fact]
    public async Task Missing_heic_encoder_fails_with_an_explanation()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string jpg = MakeImage(dir.Combine("foto.jpg"), 32, 32);

        var job = await Engines.RunAsync(new JobRequest([jpg], new ConvertOperation("heic")), new FakeEngines(EngineId.HeifEncoder));

        job.State.Should().Be(JobState.Failed);
        job.Error!.UserMessage.Should().Contain("HEIC");
    }

    [Fact]
    public async Task Empty_file_gets_a_clear_message()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string empty = dir.Combine("vazio.jpg");
        File.WriteAllBytes(empty, []);

        var job = await Engines.ConvertAsync(empty, "png");

        job.State.Should().Be(JobState.Failed);
        job.Error!.UserMessage.Should().Be("“vazio.jpg” está vazio (0 bytes).");
        Directory.GetFiles(dir.Path).Should().ContainSingle();
    }

    [Fact]
    public async Task Truncated_file_is_reported_as_corrupt_and_leaves_nothing_behind()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string jpg = MakeImage(dir.Combine("quebrada.jpg"), 400, 300);
        byte[] bytes = File.ReadAllBytes(jpg);
        File.WriteAllBytes(jpg, bytes[..40]);

        var job = await Engines.ConvertAsync(jpg, "png");

        job.State.Should().Be(JobState.Failed);
        job.Error!.UserMessage.Should().Contain("quebrada.jpg").And.Contain("corrompido");
        Directory.GetFiles(dir.Path).Should().ContainSingle();
    }

    [Fact]
    public async Task Name_conflicts_get_a_number()
    {
        using var dir = new TempDir();
        string jpg = MakeImage(dir.Combine("foto.jpg"), 40, 40);
        File.WriteAllText(dir.Combine("foto.png"), "já existe");

        var job = await Engines.ConvertAsync(jpg, "png");

        job.Result!.Outputs.Should().Equal(dir.Combine("foto (2).png"));
        File.ReadAllText(dir.Combine("foto.png")).Should().Be("já existe");
    }

    [Fact]
    public async Task Unicode_and_long_paths_work()
    {
        using var dir = new TempDir(" ação 🎉");
        string deep = dir.Path;
        while (deep.Length < 280)
        {
            deep = Path.Combine(deep, "pasta com espaços e acentuação çãõ");
        }

        Directory.CreateDirectory(deep);
        deep.Length.Should().BeGreaterThan(260);
        string jpg = MakeImage(Path.Combine(deep, "férias 🌴.jpg"), 48, 32);

        var job = await Engines.ConvertAsync(jpg, "webp");

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        File.Exists(Path.Combine(deep, "férias 🌴.webp")).Should().BeTrue();
    }
}
