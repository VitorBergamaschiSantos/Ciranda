using Ciranda.Core.Catalog;
using Ciranda.Core.Engines;
using Ciranda.Core.Localization;

namespace Ciranda.Core.Tests;

public class CatalogTests
{
    [Fact]
    public void Every_referenced_format_exists()
    {
        foreach (var c in FormatCatalog.Categories)
        {
            foreach (var id in c.Inputs.Concat(c.ConvertTargets).Concat(c.Routes.SelectMany(r => r.From.Concat(r.To))))
            {
                FormatCatalog.TryGetFormat(id, out _).Should().BeTrue($"{c.Category} references '{id}'");
            }

            foreach (var tool in c.Tools.Concat(c.MultiTools))
            {
                foreach (var id in tool.AllowedInputs ?? [])
                {
                    c.Inputs.Should().Contain(id);
                }
            }
        }
    }

    [Fact]
    public void Format_ids_and_extensions_are_unique()
    {
        FormatCatalog.Formats.Select(f => f.Id).Should().OnlyHaveUniqueItems();
        FormatCatalog.Formats.SelectMany(f => f.Extensions).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Each_input_format_belongs_to_exactly_one_category()
    {
        FormatCatalog.Categories.SelectMany(c => c.Inputs).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Every_wheel_fits_the_geometry()
    {
        foreach (var c in FormatCatalog.Categories)
        {
            foreach (var input in c.Inputs)
            {
                c.TargetsFor(input).Count().Should().BeInRange(1, FormatCatalog.MaxSlices, $"{c.Category}/{input} convert wheel");
            }

            c.Tools.Count.Should().BeLessThanOrEqualTo(FormatCatalog.MaxSlices);
            (c.Tools.Count(t => t.SupportsMultiple) + c.MultiTools.Count).Should().BeLessThanOrEqualTo(FormatCatalog.MaxSlices);
        }

        FormatCatalog.Actions.Should().HaveCountLessThanOrEqualTo(FormatCatalog.MaxSlices);
    }

    [Fact]
    public void The_source_format_is_never_a_target()
    {
        foreach (var (category, from, to) in FormatCatalog.AllConversionPairs())
        {
            to.Should().NotBe(from, $"{category}");
        }
    }

    [Fact]
    public void Every_conversion_pair_has_a_route()
    {
        var all = new FakeEngines();
        foreach (var (category, from, to) in FormatCatalog.AllConversionPairs())
        {
            var definition = FormatCatalog.GetCategory(category);
            RouteResolver.Resolve(definition, from, to, all).IsAvailable.Should().BeTrue($"{category} {from}→{to}");
        }
    }

    [Fact]
    public void Pages_is_never_an_output_and_odt_replaces_it()
    {
        FormatCatalog.Categories.SelectMany(c => c.ConvertTargets).Should().NotContain("pages");
        FormatCatalog.GetCategory(Category.Pdf).ConvertTargets.Should().Contain("odt");
        FormatCatalog.GetCategory(Category.Document).ConvertTargets.Should().Contain("odt");
        FormatCatalog.GetCategory(Category.Epub).ConvertTargets.Should().Contain("odt");
    }

    [Fact]
    public void Read_only_formats_are_never_targets()
    {
        string[] readOnly = ["svg", "ppt", "xls", "rar", "7z", "doc", "pages", "rtf", "rtfd"];
        FormatCatalog.Categories.SelectMany(c => c.ConvertTargets).Should().NotContain(readOnly);
    }

    [Theory]
    [InlineData(Category.Image, "jpg,png,webp,heic,tiff,avif,bmp,pdf")]
    [InlineData(Category.Video, "mp4,mov,mkv,webm,avi,wmv,gif,mp3")]
    [InlineData(Category.Audio, "mp3,m4a,wav,flac,ogg,opus,aiff,wma")]
    [InlineData(Category.Pdf, "docx,odt,pptx,xlsx,jpg,png,epub,txt,md")]
    [InlineData(Category.Document, "docx,odt,pdf,txt,md,html,epub,png,jpg")]
    [InlineData(Category.Presentation, "pdf,jpg,png")]
    [InlineData(Category.Spreadsheet, "xlsx,ods,csv,tsv,pdf")]
    [InlineData(Category.Epub, "pdf,docx,odt,txt,md,html")]
    [InlineData(Category.Subtitle, "srt,vtt,txt")]
    [InlineData(Category.Archive, "zip,tar,gzip")]
    public void Convert_targets_follow_the_specified_wheel_order(Category category, string expected)
    {
        FormatCatalog.GetCategory(category).ConvertTargets.Should().Equal(expected.Split(','));
    }

    [Theory]
    [InlineData(Category.Image, "compress,metadata,edit,annotate,background,crop,redact")]
    [InlineData(Category.Video, "compress,metadata,mute,trim,crop,speed,frame,split,redact")]
    [InlineData(Category.Audio, "compress,metadata,normalize,visualize,trim,channels,beep")]
    [InlineData(Category.Pdf, "compress,metadata,split,organize")]
    [InlineData(Category.Archive, "extract")]
    public void Tools_follow_the_specified_wheel_order(Category category, string expected)
    {
        FormatCatalog.GetCategory(category).Tools.Select(t => t.Id).Should().Equal(expected.Split(','));
    }

    [Fact]
    public void Actions_follow_the_specified_order()
    {
        FormatCatalog.Actions.Select(a => a.Id).Should().Equal("share", "float", "copy", "move", "copy-path", "terminal");
    }

    [Theory]
    [InlineData("pt-BR")]
    [InlineData("en")]
    public void Every_tool_and_action_is_localized(string culture)
    {
        using var _ = new CultureScope(culture);
        var ids = FormatCatalog.Categories.SelectMany(c => c.Tools.Concat(c.MultiTools)).Select(t => t.Id)
            .Concat(FormatCatalog.Actions.Select(a => a.Id))
            .Distinct();
        foreach (var id in ids)
        {
            L.TryGet($"Tool_{id}_Label").Should().NotBeNullOrWhiteSpace(id);
            L.TryGet($"Tool_{id}_Name").Should().NotBeNullOrWhiteSpace(id);
            L.ToolLabel(id).Should().Be(L.ToolLabel(id).ToUpperInvariant(), "wheel labels are uppercase");
        }

        foreach (var engine in Enum.GetValues<EngineId>())
        {
            L.TryGet($"Engine_{engine}").Should().NotBeNullOrWhiteSpace(engine.ToString());
        }
    }

    [Fact]
    public void English_labels_differ_from_portuguese()
    {
        string pt, en;
        using (new CultureScope("pt-BR"))
        {
            pt = L.ToolLabel("compress");
        }

        using (new CultureScope("en"))
        {
            en = L.ToolLabel("compress");
        }

        pt.Should().Be("COMPRIMIR");
        en.Should().Be("COMPRESS");
    }

    [Fact]
    public void Optional_engines_have_install_hints()
    {
        using var _ = new CultureScope("pt-BR");
        foreach (var id in new[] { EngineId.LibreOffice, EngineId.Word, EngineId.PowerPoint, EngineId.Excel, EngineId.HeifEncoder, EngineId.Ffmpeg, EngineId.Pandoc, EngineId.Qpdf, EngineId.WebView2 })
        {
            EngineInfo.InstallHint(id).Should().NotBeNullOrWhiteSpace(id.ToString());
        }
    }
}
