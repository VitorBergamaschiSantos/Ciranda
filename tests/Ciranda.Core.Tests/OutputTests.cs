using Ciranda.Core.Catalog;
using Ciranda.Core.Output;

namespace Ciranda.Core.Tests;

public class OutputNamerTests
{
    [Fact]
    public void Uses_the_plain_name_when_free()
    {
        using var dir = new TempDir();
        OutputNamer.ResolveFile(dir.Path, "foto", "png").Should().Be(Path.Combine(dir.Path, "foto.png"));
    }

    [Fact]
    public void Resolves_conflicts_with_parenthesized_numbers()
    {
        using var dir = new TempDir();
        dir.File("foto.png");
        dir.File("foto (2).png");
        OutputNamer.ResolveFile(dir.Path, "foto", "png").Should().Be(Path.Combine(dir.Path, "foto (3).png"));
    }

    [Fact]
    public void Supports_underscore_and_timestamp_styles()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\o\foto.png" };
        OutputNamer.ResolveFile(@"C:\o", "foto", "png", ConflictStyle.Underscore, existing.Contains).Should().Be(@"C:\o\foto_2.png");
        OutputNamer.ResolveFile(@"C:\o", "foto", "png", ConflictStyle.Timestamp, existing.Contains, new DateTime(2026, 11, 28, 17, 59, 3))
            .Should().Be(@"C:\o\foto 2026-11-28 17.59.03.png");
    }

    [Fact]
    public void A_folder_with_the_same_name_counts_as_a_conflict()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "relatorio (páginas)"));
        OutputNamer.ResolveDirectory(dir.Path, "relatorio (páginas)").Should().EndWith("relatorio (páginas) (2)");
    }

    [Fact]
    public void Compound_extensions_are_kept()
    {
        OutputNamer.ResolveFile(@"C:\o", "backup", "tar.gz", exists: _ => false).Should().Be(@"C:\o\backup.tar.gz");
        OutputPathParts.Extension(@"C:\o\backup (2).tar.gz").Should().Be("tar.gz");
        OutputPathParts.Stem(@"C:\o\backup (2).tar.gz").Should().Be("backup (2)");
    }

    [Theory]
    [InlineData(Category.Image, "comprimida")]
    [InlineData(Category.Video, "comprimido")]
    [InlineData(Category.Audio, "comprimido")]
    [InlineData(Category.Pdf, "comprimido")]
    public void Tool_suffixes_agree_in_gender(Category category, string expected)
    {
        using var _ = new CultureScope("pt-BR");
        OutputNamer.ToolSuffix("compress", category).Should().Be(expected);
        OutputNamer.WithSuffix("foto", OutputNamer.ToolSuffix("compress", category)).Should().Be($"foto ({expected})");
    }

    [Fact]
    public void Video_trim_suffix_matches_the_spec_example()
    {
        using var _ = new CultureScope("pt-BR");
        OutputNamer.WithSuffix("video", OutputNamer.ToolSuffix("trim", Category.Video)).Should().Be("video (aparado)");
        OutputNamer.ToolSuffix("mute", Category.Video).Should().Be("mudo");
    }

    [Fact]
    public void Sanitizes_invalid_characters_and_trailing_dots()
    {
        OutputNamer.SanitizeFileName("a<b>c:d?.").Should().Be("a_b_c_d_");
        OutputNamer.SanitizeFileName("...").Should().Be("_");
    }

    [Fact]
    public void Multi_input_names_mention_the_rest()
    {
        using var _ = new CultureScope("pt-BR");
        OutputNamer.MultiBaseName([@"C:\a\praia.jpg", @"C:\a\b.jpg", @"C:\a\c.jpg"]).Should().Be("praia (e mais 2)");
        OutputNamer.MultiBaseName([@"C:\a\praia.jpg"]).Should().Be("praia");
    }
}

public class AtomicOutputTests
{
    [Fact]
    public void Commit_renames_the_temp_file()
    {
        using var dir = new TempDir();
        string final = Path.Combine(dir.Path, "foto.png");
        string written;
        using (var atomic = AtomicFile.Create(final))
        {
            Path.GetDirectoryName(atomic.TempPath).Should().Be(dir.Path, "the temp file lives next to the output");
            Path.GetExtension(atomic.TempPath).Should().Be(".png", "engines infer the format from the extension");
            File.WriteAllText(atomic.TempPath, "data");
            written = atomic.Commit();
        }

        written.Should().Be(final);
        File.ReadAllText(final).Should().Be("data");
        Directory.GetFiles(dir.Path).Should().ContainSingle();
    }

    [Fact]
    public void Dispose_without_commit_deletes_the_temp_file()
    {
        using var dir = new TempDir();
        string temp;
        using (var atomic = AtomicFile.Create(Path.Combine(dir.Path, "video.mp4")))
        {
            temp = atomic.TempPath;
            File.WriteAllText(temp, "partial");
        }

        File.Exists(temp).Should().BeFalse();
        Directory.GetFiles(dir.Path).Should().BeEmpty();
    }

    [Fact]
    public void Commit_resolves_a_conflict_that_appeared_during_the_conversion()
    {
        using var dir = new TempDir();
        string final = Path.Combine(dir.Path, "foto.png");
        using var atomic = AtomicFile.Create(final);
        File.WriteAllText(atomic.TempPath, "new");
        File.WriteAllText(final, "someone else");

        string written = atomic.Commit();

        written.Should().Be(Path.Combine(dir.Path, "foto (2).png"));
        File.ReadAllText(final).Should().Be("someone else", "an existing file is never overwritten");
    }

    [Fact]
    public void Commit_fails_when_the_engine_wrote_nothing()
    {
        using var dir = new TempDir();
        using var atomic = AtomicFile.Create(Path.Combine(dir.Path, "x.png"));
        atomic.Invoking(a => a.Commit()).Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void Directories_commit_and_clean_up_atomically()
    {
        using var dir = new TempDir();
        string final = Path.Combine(dir.Path, "relatorio (páginas)");
        using (var ok = AtomicDirectory.Create(final))
        {
            File.WriteAllText(Path.Combine(ok.TempPath, "1.png"), "p1");
            ok.Commit().Should().Be(final);
        }

        File.Exists(Path.Combine(final, "1.png")).Should().BeTrue();

        string abandoned;
        using (var bad = AtomicDirectory.Create(final))
        {
            abandoned = bad.TempPath;
            File.WriteAllText(Path.Combine(abandoned, "1.png"), "p1");
        }

        Directory.Exists(abandoned).Should().BeFalse();
        Directory.GetDirectories(dir.Path).Should().ContainSingle();
    }
}
