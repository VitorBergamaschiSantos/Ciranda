using Ciranda.Core.Catalog;
using Ciranda.Core.Wheel;

namespace Ciranda.Core.Tests;

public class WheelBuilderTests
{
    private static IReadOnlyList<ClassifiedItem> Files(params string[] names) =>
        names.Select(n => FileClassifier.Classify(@"C:\in\" + n, isDirectory: false)).ToList();

    [Fact]
    public void Single_jpg_convert_wheel_excludes_jpg_and_keeps_order()
    {
        using var _ = new CultureScope("pt-BR");
        var wheel = WheelBuilder.Build(WheelKind.Convert, Files("foto.jpg"), new FakeEngines());

        wheel.Kind.Should().Be(WheelKind.Convert);
        wheel.Category.Should().Be(Category.Image);
        wheel.Slices.Select(s => s.Id).Should().Equal("png", "webp", "heic", "tiff", "avif", "bmp", "pdf");
        wheel.Slices[0].Label.Should().Be("PNG");
        wheel.Slices[0].Caption.Should().Be("Converter para PNG");
        wheel.CenterText.Should().Be("foto.jpg");
        wheel.Slices.Should().OnlyContain(s => s.Enabled);
    }

    [Fact]
    public void Multiple_files_only_show_common_targets()
    {
        using var _ = new CultureScope("pt-BR");
        var wheel = WheelBuilder.Build(WheelKind.Convert, Files("a.jpg", "b.png"), new FakeEngines());
        wheel.Slices.Select(s => s.Id).Should().Equal("webp", "heic", "tiff", "avif", "bmp", "pdf");
        wheel.CenterText.Should().Be("2 arquivos");
    }

    [Fact]
    public void Subtitles_offer_the_opposite_format_and_txt()
    {
        WheelBuilder.Build(WheelKind.Convert, Files("a.srt"), new FakeEngines()).Slices.Select(s => s.Id).Should().Equal("vtt", "txt");
        WheelBuilder.Build(WheelKind.Convert, Files("a.vtt"), new FakeEngines()).Slices.Select(s => s.Id).Should().Equal("srt", "txt");
    }

    [Fact]
    public void Folders_and_mixed_selections_only_offer_actions()
    {
        var folder = new[] { FileClassifier.Classify(@"C:\in\Fotos", isDirectory: true) };
        WheelBuilder.Build(WheelKind.Convert, folder, new FakeEngines()).Kind.Should().Be(WheelKind.Actions);

        var mixed = WheelBuilder.Build(WheelKind.Tools, Files("a.jpg", "b.mp4"), new FakeEngines());
        mixed.Kind.Should().Be(WheelKind.Actions);
        mixed.Slices.Select(s => s.Id).Should().Equal("share", "float", "copy", "move", "copy-path", "terminal");

        WheelBuilder.Build(WheelKind.Convert, Files("setup.exe"), new FakeEngines()).Kind.Should().Be(WheelKind.Actions);
    }

    [Fact]
    public void Two_images_add_multi_file_tools_and_hide_single_file_tools()
    {
        var wheel = WheelBuilder.Build(WheelKind.Tools, Files("a.jpg", "b.heic"), new FakeEngines());
        wheel.Slices.Select(s => s.Id).Should().Equal("compress", "metadata", "crop", "create-pdf", "collage");
        wheel.Slices.Single(s => s.Id == "create-pdf").Kind.Should().Be(SliceKind.MultiTool);
    }

    [Fact]
    public void Single_video_tools_wheel_has_nine_slices()
    {
        var wheel = WheelBuilder.Build(WheelKind.Tools, Files("clip.mp4"), new FakeEngines());
        wheel.Slices.Should().HaveCount(9);
        wheel.Slices.Single(s => s.Id == "mute").Mode.Should().Be(ToolMode.Direct);
        wheel.Slices.Single(s => s.Id == "trim").Mode.Should().Be(ToolMode.Window);
    }

    [Fact]
    public void Join_videos_is_limited_to_mp4_mov_mkv()
    {
        WheelBuilder.Build(WheelKind.Tools, Files("a.mp4", "b.mkv"), new FakeEngines()).Slices.Select(s => s.Id).Should().Contain("join-videos");
        WheelBuilder.Build(WheelKind.Tools, Files("a.mp4", "b.webm"), new FakeEngines()).Slices.Select(s => s.Id).Should().NotContain("join-videos");
    }

    [Fact]
    public void Two_pdfs_offer_merge()
    {
        WheelBuilder.Build(WheelKind.Tools, Files("a.pdf", "b.pdf"), new FakeEngines()).Slices.Select(s => s.Id)
            .Should().Equal("compress", "metadata", "split", "merge-pdfs");
    }

    [Fact]
    public void Categories_without_tools_fall_back_to_actions()
    {
        WheelBuilder.Build(WheelKind.Tools, Files("carta.docx"), new FakeEngines()).Kind.Should().Be(WheelKind.Actions);
    }

    [Fact]
    public void Missing_office_disables_presentation_slices_with_a_reason()
    {
        using var _ = new CultureScope("pt-BR");
        var engines = new FakeEngines(EngineId.PowerPoint, EngineId.LibreOffice);
        var wheel = WheelBuilder.Build(WheelKind.Convert, Files("deck.pptx"), engines);

        var pdf = wheel.Slices.Single(s => s.Id == "pdf");
        pdf.Enabled.Should().BeFalse();
        pdf.DisabledReason.Should().Contain("Microsoft PowerPoint").And.Contain("LibreOffice").And.StartWith("Requer");
        pdf.MissingEngines.Should().BeEquivalentTo([EngineId.PowerPoint, EngineId.LibreOffice]);
    }

    [Fact]
    public void Documents_fall_back_to_pandoc_when_office_is_missing()
    {
        var engines = new FakeEngines(EngineId.Word, EngineId.LibreOffice);
        var wheel = WheelBuilder.Build(WheelKind.Convert, Files("carta.docx"), engines);
        wheel.Slices.Should().OnlyContain(s => s.Enabled, "Pandoc + WebView2 cover DOCX without Office");

        var doc = WheelBuilder.Build(WheelKind.Convert, Files("antigo.doc"), engines);
        doc.Slices.Should().OnlyContain(s => !s.Enabled, ".doc needs Word or LibreOffice");
    }

    [Fact]
    public void Missing_heic_encoder_disables_only_heic_with_a_hint()
    {
        using var _ = new CultureScope("pt-BR");
        var wheel = WheelBuilder.Build(WheelKind.Convert, Files("foto.png"), new FakeEngines(EngineId.HeifEncoder));
        var heic = wheel.Slices.Single(s => s.Id == "heic");
        heic.Enabled.Should().BeFalse();
        heic.DisabledReason.Should().Contain("HEIC");
        wheel.Slices.Where(s => s.Id != "heic").Should().OnlyContain(s => s.Enabled);
    }

    [Fact]
    public void Missing_ffmpeg_disables_video_tools()
    {
        var wheel = WheelBuilder.Build(WheelKind.Tools, Files("clip.mov"), new FakeEngines(EngineId.Ffmpeg));
        wheel.Slices.Should().OnlyContain(s => !s.Enabled && s.MissingEngines.Contains(EngineId.Ffmpeg));
    }

    [Fact]
    public void Actions_wheel_is_always_available()
    {
        var wheel = WheelBuilder.Build(WheelKind.Actions, Files("foto.jpg"), new FakeEngines(Enum.GetValues<EngineId>()));
        wheel.Slices.Should().HaveCount(6).And.OnlyContain(s => s.Enabled && s.Kind == SliceKind.Action);
    }

    [Fact]
    public void Every_generated_wheel_fits_the_geometry()
    {
        var engines = new FakeEngines();
        foreach (var c in FormatCatalog.Categories)
        {
            foreach (var input in c.Inputs)
            {
                var ext = FormatCatalog.GetFormat(input).PrimaryExtension;
                var one = new[] { FileClassifier.Classify($@"C:\in\a.{ext}", input == "rtfd") };
                var two = new[] { one[0], FileClassifier.Classify($@"C:\in\b.{ext}", input == "rtfd") };
                foreach (var kind in Enum.GetValues<WheelKind>())
                {
                    WheelBuilder.Build(kind, one, engines).Slices.Count.Should().BeInRange(1, FormatCatalog.MaxSlices);
                    WheelBuilder.Build(kind, two, engines).Slices.Count.Should().BeInRange(1, FormatCatalog.MaxSlices);
                }
            }
        }
    }
}
