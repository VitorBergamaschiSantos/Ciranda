using Ciranda.Core.Jobs;
using Ciranda.Engines.Actions;

namespace Ciranda.Engines.Tests;

public sealed class FileMoverTests
{
    private sealed class Progress : IJobContext
    {
        public List<double?> Values { get; } = [];

        public void Report(double? fraction, string? stage = null) => Values.Add(fraction);
    }

    private sealed class CancelAfterFirstReport(CancellationTokenSource cts) : IJobContext
    {
        public void Report(double? fraction, string? stage = null)
        {
            if (fraction is > 0 and < 1)
            {
                cts.Cancel();
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Moves_a_file_and_resolves_name_conflicts(bool acrossVolumes)
    {
        using var temp = new TempDir();
        string source = temp.Combine("foto.jpg");
        await File.WriteAllBytesAsync(source, [1, 2, 3]);
        string dest = Directory.CreateDirectory(temp.Combine("destino")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(dest, "foto.jpg"), [9]);

        var outputs = await FileMover.MoveAsync([source], dest, new Progress(), CancellationToken.None, forceCopy: acrossVolumes);

        outputs.Should().ContainSingle().Which.Should().Be(Path.Combine(dest, "foto (2).jpg"));
        File.Exists(source).Should().BeFalse("the original moves");
        (await File.ReadAllBytesAsync(outputs[0])).Should().Equal(1, 2, 3);
        (await File.ReadAllBytesAsync(Path.Combine(dest, "foto.jpg"))).Should().Equal(9);
        Directory.EnumerateFiles(dest, ".ciranda-*").Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Moves_a_folder_with_its_tree(bool acrossVolumes)
    {
        using var temp = new TempDir();
        string folder = Directory.CreateDirectory(temp.Combine("Álbum de férias")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        await File.WriteAllTextAsync(Path.Combine(folder, "a.txt"), "a");
        await File.WriteAllTextAsync(Path.Combine(folder, "sub", "b.txt"), "b");
        string dest = Directory.CreateDirectory(temp.Combine("destino")).FullName;

        var outputs = await FileMover.MoveAsync([folder + "\\"], dest, new Progress(), CancellationToken.None, forceCopy: acrossVolumes);

        string moved = Path.Combine(dest, "Álbum de férias");
        outputs.Should().Equal(moved);
        Directory.Exists(folder).Should().BeFalse();
        File.ReadAllText(Path.Combine(moved, "sub", "b.txt")).Should().Be("b");
    }

    [Fact]
    public async Task Moving_into_the_same_folder_is_a_no_op()
    {
        using var temp = new TempDir();
        string source = temp.Combine("nota.txt");
        await File.WriteAllTextAsync(source, "x");

        var outputs = await FileMover.MoveAsync([source], temp.Path, new Progress(), CancellationToken.None);

        outputs.Should().Equal(source);
        File.Exists(source).Should().BeTrue();
        Directory.EnumerateFiles(temp.Path).Should().ContainSingle();
    }

    [Fact]
    public async Task Refuses_to_move_a_folder_into_itself()
    {
        using var temp = new TempDir();
        string folder = Directory.CreateDirectory(temp.Combine("pasta")).FullName;
        string inside = Directory.CreateDirectory(Path.Combine(folder, "dentro")).FullName;

        var act = () => FileMover.MoveAsync([folder], inside, new Progress(), CancellationToken.None);

        (await act.Should().ThrowAsync<CirandaException>()).Which.Message.Should().Contain("pasta");
        Directory.Exists(inside).Should().BeTrue();
    }

    [Fact]
    public async Task Missing_destination_is_explained()
    {
        using var temp = new TempDir();
        string source = temp.Combine("a.txt");
        await File.WriteAllTextAsync(source, "a");

        var act = () => FileMover.MoveAsync([source], temp.Combine("não existe"), new Progress(), CancellationToken.None);

        await act.Should().ThrowAsync<CirandaException>();
        File.Exists(source).Should().BeTrue();
    }

    [Fact]
    public async Task Cancelling_a_copy_across_volumes_keeps_the_original_and_leaves_no_temp()
    {
        using var temp = new TempDir();
        string source = temp.Combine("grande.bin");
        await File.WriteAllBytesAsync(source, new byte[5 * 1024 * 1024]);
        string dest = Directory.CreateDirectory(temp.Combine("destino")).FullName;
        using var cts = new CancellationTokenSource();

        var act = () => FileMover.MoveAsync([source], dest, new CancelAfterFirstReport(cts), cts.Token, forceCopy: true);

        await act.Should().ThrowAsync<OperationCanceledException>();
        File.Exists(source).Should().BeTrue();
        new FileInfo(source).Length.Should().Be(5 * 1024 * 1024);
        Directory.EnumerateFileSystemEntries(dest).Should().BeEmpty();
    }

    [Fact]
    public async Task Move_runs_as_a_job_through_the_queue()
    {
        using var temp = new TempDir();
        string a = temp.Combine("a.txt"), b = temp.Combine("b.txt");
        await File.WriteAllTextAsync(a, "a");
        await File.WriteAllTextAsync(b, "b");
        string dest = Directory.CreateDirectory(temp.Combine("destino")).FullName;

        var job = await Engines.RunAsync(new JobRequest([a, b], new MoveOperation(dest)));

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        job.Result!.Outputs.Should().BeEquivalentTo([Path.Combine(dest, "a.txt"), Path.Combine(dest, "b.txt")]);
        File.Exists(a).Should().BeFalse();
    }
}
