using System.Diagnostics;
using Ciranda.Core.Jobs;
using Ciranda.Fixtures;

namespace Ciranda.Engines.Tests;

/// <summary>Tests that look at system-wide process lists must not run next to other ffmpeg-heavy tests.</summary>
[CollectionDefinition(nameof(SerialProcessCollection), DisableParallelization = true)]
public sealed class SerialProcessCollection;

[Collection(nameof(SerialProcessCollection))]
public class SerialProcessTests
{
    [Fact]
    public async Task Cancelling_mid_conversion_kills_ffmpeg_and_removes_the_temp_file()
    {
        using var dir = new TempDir();
        string input = dir.Combine("longo.mp4");
        File.Copy(SampleFiles.Variant("long.mp4")!, input);
        var before = Process.GetProcessesByName("ffmpeg").Select(p => p.Id).ToHashSet();

        var job = await Engines.RunAsync(new JobRequest([input], new ConvertOperation("webm")), onStarted: started =>
        {
            _ = Task.Run(async () =>
            {
                var deadline = DateTime.UtcNow.AddSeconds(30);
                while ((started.Progress ?? 0) < 0.02 && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(50);
                }

                started.Cancel();
            });
        });

        job.State.Should().Be(JobState.Canceled);
        await Task.Delay(500);
        Directory.GetFiles(dir.Path, "*", new EnumerationOptions { AttributesToSkip = 0 }).Should().Equal([input], "even hidden temp files are deleted");
        Process.GetProcessesByName("ffmpeg").Where(p => !before.Contains(p.Id)).Should().BeEmpty("the encoder is killed");
    }
}
