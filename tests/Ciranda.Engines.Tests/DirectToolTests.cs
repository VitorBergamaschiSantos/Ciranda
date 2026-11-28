using System.IO.Compression;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Fixtures;
using UglyToad.PdfPig;

namespace Ciranda.Engines.Tests;

public class DirectToolTests
{
    private static string Copy(string sample, TempDir dir, string name)
    {
        string target = dir.Combine(name);
        File.Copy(sample, target);
        return target;
    }

    private static Task<Job> Tool(string tool, params string[] inputs) =>
        Engines.RunAsync(new JobRequest(inputs, new ToolOperation(tool)));

    [Fact]
    public async Task Mute_copies_the_video_without_audio()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string video = Copy(SampleFiles.For("mp4")!, dir, "video.mp4");

        var job = await Tool(FormatCatalog.ToolIds.Mute, video);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        job.Result!.Outputs.Should().Equal(dir.Combine("video (mudo).mp4"));
        var source = await Engines.Set.Ffmpeg.ProbeAsync(video, CancellationToken.None);
        var muted = await Engines.Set.Ffmpeg.ProbeAsync(job.Result.Outputs[0], CancellationToken.None);
        muted.Audio.Should().BeNull();
        muted.Video!.Codec.Should().Be(source.Video!.Codec, "the video stream is copied, not re-encoded");
        muted.Duration.Should().BeApproximately(source.Duration!.Value, 0.2);
    }

    [Fact]
    public async Task Mute_on_a_silent_video_still_produces_a_copy()
    {
        using var dir = new TempDir();
        string video = Copy(SampleFiles.For("mp4")!, dir, "video.mp4");
        var first = await Tool(FormatCatalog.ToolIds.Mute, video);
        string silent = first.Result!.Outputs[0];

        var job = await Tool(FormatCatalog.ToolIds.Mute, silent);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        (await Engines.Set.Ffmpeg.ProbeAsync(job.Result!.Outputs[0], CancellationToken.None)).Audio.Should().BeNull();
    }

    [Fact]
    public async Task Channels_turn_mono_into_stereo_and_back()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string mono = Copy(SampleFiles.Variant("mono.wav")!, dir, "voz.wav");

        var up = await Tool(FormatCatalog.ToolIds.Channels, mono);
        up.State.Should().Be(JobState.Succeeded, up.Error?.Details);
        up.Result!.Outputs.Should().Equal(dir.Combine("voz (estéreo).wav"));
        (await Engines.Set.Ffmpeg.ProbeAsync(up.Result.Outputs[0], CancellationToken.None)).Audio!.Channels.Should().Be(2);

        var down = await Tool(FormatCatalog.ToolIds.Channels, up.Result.Outputs[0]);
        down.State.Should().Be(JobState.Succeeded, down.Error?.Details);
        (await Engines.Set.Ffmpeg.ProbeAsync(down.Result!.Outputs[0], CancellationToken.None)).Audio!.Channels.Should().Be(1);
    }

    [Fact]
    public async Task Extract_restores_every_member_next_to_the_archive()
    {
        using var dir = new TempDir();
        string zip = Copy(SampleFiles.For("zip")!, dir, "pacote.zip");

        var job = await Tool(FormatCatalog.ToolIds.Extract, zip);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        string folder = job.Result!.Outputs.Should().ContainSingle().Subject;
        folder.Should().Be(dir.Combine("pacote"));
        foreach (var (name, content) in SampleFiles.ArchiveContent)
        {
            string path = Path.Combine(folder, name.Replace('/', '\\'));
            if (name.EndsWith('/'))
            {
                Directory.Exists(path).Should().BeTrue(name);
            }
            else
            {
                File.ReadAllBytes(path).Should().Equal(content, name);
            }
        }
    }

    [Theory]
    [InlineData("rar")]
    [InlineData("7z")]
    [InlineData("gzip")]
    public async Task Extract_reads_every_supported_archive(string format)
    {
        using var dir = new TempDir();
        string sample = SampleFiles.For(format)!;
        string archive = Copy(sample, dir, "arquivo." + Path.GetFileName(sample).Split('.', 2)[1]);

        var job = await Tool(FormatCatalog.ToolIds.Extract, archive);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        var expected = OutputValidator.ArchiveHashes(archive, format);
        foreach (var (name, hash) in expected)
        {
            string path = Path.Combine(job.Result!.Outputs[0], name.Replace('/', '\\'));
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).Should().Be(hash, name);
        }
    }

    [Fact]
    public async Task Extract_refuses_zip_slip_and_writes_nothing()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string evil = dir.Combine("malicioso.zip");
        using (var zip = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("ok.txt").Open()))
            {
                w.Write("ok");
            }

            using (var w = new StreamWriter(zip.CreateEntry("../../fora.txt").Open()))
            {
                w.Write("pwned");
            }
        }

        var job = await Tool(FormatCatalog.ToolIds.Extract, evil);

        job.State.Should().Be(JobState.Failed);
        job.Error!.UserMessage.Should().Contain("caminhos inseguros");
        File.Exists(Path.Combine(Path.GetDirectoryName(dir.Path)!, "fora.txt")).Should().BeFalse();
        Directory.GetFileSystemEntries(dir.Path).Should().Equal(evil);
    }

    [Fact]
    public async Task Extract_stops_zip_bombs_at_the_configured_limit()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string bomb = dir.Combine("bomba.zip");
        using (var zip = ZipFile.Open(bomb, ZipArchiveMode.Create))
        {
            using var s = zip.CreateEntry("zeros.bin", CompressionLevel.SmallestSize).Open();
            var zeros = new byte[1 << 20];
            for (int i = 0; i < 3; i++)
            {
                s.Write(zeros);
            }
        }

        long saved = Engines.Settings.Performance.ArchiveMaxUncompressedMegabytes;
        Engines.Settings.Performance.ArchiveMaxUncompressedMegabytes = 1;
        try
        {
            var job = await Tool(FormatCatalog.ToolIds.Extract, bomb);

            job.State.Should().Be(JobState.Failed);
            job.Error!.UserMessage.Should().Contain("passaria do limite");
            Directory.GetFileSystemEntries(dir.Path).Should().Equal(bomb);
        }
        finally
        {
            Engines.Settings.Performance.ArchiveMaxUncompressedMegabytes = saved;
        }
    }

    [Fact]
    public async Task Create_pdf_makes_one_page_per_image_in_order()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string[] images =
        [
            Copy(SampleFiles.For("jpg")!, dir, "1 praia.jpg"),
            Copy(SampleFiles.For("png")!, dir, "2 logo.png"),
            Copy(SampleFiles.For("svg")!, dir, "3 desenho.svg"),
        ];

        var job = await Tool(FormatCatalog.ToolIds.CreatePdf, images);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        job.Result!.Outputs.Should().Equal(dir.Combine("1 praia (e mais 2).pdf"));
        using var pdf = PdfDocument.Open(job.Result.Outputs[0]);
        pdf.NumberOfPages.Should().Be(3);
    }

    [Fact]
    public async Task Create_pdf_reports_a_corrupt_image_by_name()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string good = Copy(SampleFiles.For("jpg")!, dir, "boa.jpg");
        string bad = dir.Combine("ruim.png");
        File.WriteAllBytes(bad, [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);

        var job = await Tool(FormatCatalog.ToolIds.CreatePdf, good, bad);

        job.State.Should().Be(JobState.Failed);
        job.Error!.UserMessage.Should().Contain("ruim.png");
        Directory.GetFiles(dir.Path).Should().HaveCount(2, "no partial PDF is left");
    }
}
