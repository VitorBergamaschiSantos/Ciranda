using Ciranda.Core.Catalog;

namespace Ciranda.Core.Tests;

public class FileClassifierTests
{
    [Theory]
    [InlineData(@"C:\a\foto.jpg", "jpg", Category.Image)]
    [InlineData(@"C:\a\FOTO.JPEG", "jpg", Category.Image)]
    [InlineData(@"C:\a\x.heif", "heic", Category.Image)]
    [InlineData(@"C:\a\backup.tar.gz", "gzip", Category.Archive)]
    [InlineData(@"C:\a\backup.TGZ", "gzip", Category.Archive)]
    [InlineData(@"C:\a\log.gz", "gzip", Category.Archive)]
    [InlineData(@"C:\a\x.tar", "tar", Category.Archive)]
    [InlineData(@"C:\a\clip.mkv", "mkv", Category.Video)]
    [InlineData(@"C:\a\song.opus", "opus", Category.Audio)]
    [InlineData(@"C:\a\leg.vtt", "vtt", Category.Subtitle)]
    [InlineData(@"C:\a\book.epub", "epub", Category.Epub)]
    [InlineData(@"C:\a\nota.markdown", "md", Category.Document)]
    [InlineData(@"C:\a\deck.ppt", "ppt", Category.Presentation)]
    [InlineData(@"C:\a\dados.tab", "tsv", Category.Spreadsheet)]
    [InlineData(@"C:\a\ação 🎉.pdf", "pdf", Category.Pdf)]
    public void Classifies_files_by_extension(string path, string format, Category category)
    {
        var item = FileClassifier.Classify(path, isDirectory: false);
        item.Format!.Id.Should().Be(format);
        item.Category.Should().Be(category);
        item.IsDirectory.Should().BeFalse();
    }

    [Fact]
    public void Target_only_formats_have_no_input_category()
    {
        // GIF is a video target but not an input of any wheel.
        var item = FileClassifier.Classify(@"C:\a\anim.gif", isDirectory: false);
        item.Format!.Id.Should().Be("gif");
        item.Category.Should().BeNull();
    }

    [Fact]
    public void Unknown_extensions_have_no_format()
    {
        FileClassifier.Classify(@"C:\a\setup.exe", false).Format.Should().BeNull();
        FileClassifier.Classify(@"C:\a\README", false).Format.Should().BeNull();
        FileClassifier.Classify(@"C:\a\.gz", false).Format.Should().BeNull("a bare extension is not a file name");
    }

    [Fact]
    public void Folders_are_directories_except_rtfd_bundles()
    {
        FileClassifier.Classify(@"C:\a\Fotos", isDirectory: true).IsDirectory.Should().BeTrue();
        FileClassifier.Classify(@"C:\a\fotos.jpg", isDirectory: true).IsDirectory.Should().BeTrue("a folder named like a file is still a folder");

        var bundle = FileClassifier.Classify(@"C:\a\carta.rtfd", isDirectory: true);
        bundle.IsDirectory.Should().BeFalse();
        bundle.Format!.Id.Should().Be("rtfd");
        bundle.Category.Should().Be(Category.Document);

        FileClassifier.Classify(@"C:\a\carta.rtfd", isDirectory: false).Format.Should().BeNull("RTFD is only valid as a folder");
    }

    [Theory]
    [InlineData(@"C:\a\backup.tar.gz", "backup")]
    [InlineData(@"C:\a\foto.JPG", "foto")]
    [InlineData(@"C:\a\my.photo.png", "my.photo")]
    [InlineData(@"C:\a\file.unknownext", "file")]
    [InlineData(@"C:\a\carta.rtfd\", "carta")]
    public void BaseName_strips_catalog_extensions(string path, string expected)
    {
        FileClassifier.BaseName(path).Should().Be(expected);
    }
}
