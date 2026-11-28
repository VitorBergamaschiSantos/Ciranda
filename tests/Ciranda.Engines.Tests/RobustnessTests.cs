using System.Diagnostics;
using Ciranda.Core.Jobs;
using Ciranda.Engines.Processes;
using Ciranda.Fixtures;

namespace Ciranda.Engines.Tests;

public class RobustnessTests
{
    // (The cancellation test lives in SerialProcessTests: it inspects running ffmpeg processes.)
    [Fact]
    public async Task Video_in_a_long_unicode_path_converts()
    {
        using var dir = new TempDir(" vídeos 🎬 ção");
        string deep = dir.Path;
        while (deep.Length < 270)
        {
            deep = Path.Combine(deep, "pasta com espaços e acentuação çãõ");
        }

        Directory.CreateDirectory(deep);
        string input = Path.Combine(deep, "férias 🌴.mp4");
        File.Copy(SampleFiles.For("mp4")!, input);

        var job = await Engines.ConvertAsync(input, "webm");

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        File.Exists(Path.Combine(deep, "férias 🌴.webm")).Should().BeTrue();
    }

    [Fact]
    public async Task Archive_in_a_long_unicode_path_converts()
    {
        using var dir = new TempDir(" pacotes 📦");
        string deep = dir.Path;
        while (deep.Length < 270)
        {
            deep = Path.Combine(deep, "subpasta com acentuação");
        }

        Directory.CreateDirectory(deep);
        string input = Path.Combine(deep, "cópia.zip");
        File.Copy(SampleFiles.For("zip")!, input);

        var job = await Engines.ConvertAsync(input, "gzip");

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        File.Exists(Path.Combine(deep, "cópia.tar.gz")).Should().BeTrue();
    }

    [Theory]
    [InlineData("vazio.mp4", "mp4", "webm")]
    [InlineData("vazio.mp3", "mp3", "wav")]
    [InlineData("vazio.zip", "zip", "tar")]
    [InlineData("vazio.srt", "srt", "vtt")]
    public async Task Zero_byte_files_get_a_clear_message(string name, string _, string target)
    {
        using var culture = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string input = dir.Combine(name);
        File.WriteAllBytes(input, []);

        var job = await Engines.ConvertAsync(input, target);

        job.State.Should().Be(JobState.Failed);
        job.Error!.UserMessage.Should().Be($"“{name}” está vazio (0 bytes).");
    }

    [Theory]
    [InlineData("mp4", "webm")]
    [InlineData("mp3", "flac")]
    [InlineData("zip", "tar")]
    [InlineData("srt", "vtt")]
    public async Task Truncated_files_are_reported_as_corrupt(string format, string target)
    {
        using var culture = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string sample = SampleFiles.For(format)!;
        string input = dir.Combine("quebrado." + Path.GetFileName(sample).Split('.', 2)[1]);
        byte[] bytes = File.ReadAllBytes(sample);
        File.WriteAllBytes(input, format == "srt" ? "não é legenda"u8.ToArray() : bytes[..Math.Min(bytes.Length / 8, 600)]);

        var job = await Engines.ConvertAsync(input, target);

        job.State.Should().Be(JobState.Failed);
        job.Error!.UserMessage.Should().Contain("quebrado").And.Contain("corrompido");
        Directory.GetFiles(dir.Path).Should().ContainSingle("no partial output is left");
    }

    [Fact]
    public void Child_processes_join_the_kill_on_close_job()
    {
        var psi = new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "ping -n 5 127.0.0.1 >nul" }, CreateNoWindow = true, UseShellExecute = false };
        using var process = Process.Start(psi)!;
        try
        {
            ChildProcessJob.Instance.Assign(process).Should().BeTrue();
            ChildProcessJob.Instance.Contains(process).Should().BeTrue();
        }
        finally
        {
            process.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public async Task Process_timeouts_become_human_errors()
    {
        using var _ = new CultureScope("pt-BR");
        var act = () => ProcessRunner.RunAsync("cmd.exe", ["/c", "ping -n 10 127.0.0.1 >nul"],
            new ProcessRunOptions { EngineName = "Teste", Timeout = TimeSpan.FromMilliseconds(500) }, CancellationToken.None);

        (await act.Should().ThrowAsync<CirandaException>()).Which.Message.Should().Be("Teste demorou demais e foi interrompido.");
    }

    [Fact]
    public async Task Shell_metacharacters_in_names_reach_ffmpeg_intact()
    {
        // ArgumentList never goes through a shell: &, ^, %VAR%, parentheses and emoji are just characters.
        using var dir = new TempDir();
        string input = dir.Combine("a b & c ^ %PATH% (1) ção 🎉.mp3");
        File.Copy(SampleFiles.For("mp3")!, input);

        var job = await Engines.ConvertAsync(input, "wav");

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        File.Exists(dir.Combine("a b & c ^ %PATH% (1) ção 🎉.wav")).Should().BeTrue();
    }
}
