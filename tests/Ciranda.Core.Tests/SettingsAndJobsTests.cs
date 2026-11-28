using Ciranda.Core.Jobs;
using Ciranda.Core.Output;
using Ciranda.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ciranda.Core.Tests;

public class SettingsStoreTests
{
    [Fact]
    public void Missing_file_gives_defaults()
    {
        using var dir = new TempDir();
        var s = new SettingsStore(Path.Combine(dir.Path, "settings.json")).Load();
        s.Hotkeys.ConvertKey.Should().Be("Shift");
        s.Hotkeys.ToolsKey.Should().Be("Ctrl");
        s.Hotkeys.ActionsKey.Should().Be("Alt");
        s.Hotkeys.TapTimeoutMs.Should().Be(400);
        s.Hotkeys.GlobalHotkey.Should().Be("Ctrl+Alt+Space");
        s.Output.Location.Should().Be(OutputLocation.NextToOriginal);
    }

    [Fact]
    public void Round_trips_with_schema_version()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "settings.json");
        var store = new SettingsStore(path);
        var s = new CirandaSettings();
        s.Appearance.AccentColor = "#FF7A45";
        s.Output.ConflictStyle = ConflictStyle.Underscore;
        s.Hotkeys.ConvertKey = "CapsLock";
        store.Save(s);

        File.ReadAllText(path).Should().Contain("\"schemaVersion\": 1").And.Contain("\"underscore\"");
        var loaded = store.Load();
        loaded.Appearance.AccentColor.Should().Be("#FF7A45");
        loaded.Output.ConflictStyle.Should().Be(ConflictStyle.Underscore);
        loaded.Hotkeys.ConvertKey.Should().Be("CapsLock");
    }

    [Fact]
    public void Migrates_schema_zero()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(path, """{ "hotkey": "Ctrl+Shift+K", "accent": "#123456" }""");

        var s = new SettingsStore(path).Load();

        s.SchemaVersion.Should().Be(CirandaSettings.CurrentSchemaVersion);
        s.Hotkeys.GlobalHotkey.Should().Be("Ctrl+Shift+K");
        s.Appearance.AccentColor.Should().Be("#123456");
        File.ReadAllText(path).Should().Contain("\"schemaVersion\": 1", "the migrated file is written back");
    }

    [Fact]
    public void Corrupt_file_is_backed_up_and_defaults_are_used()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(path, "{ not json");

        var s = new SettingsStore(path, NullLogger<SettingsStore>.Instance).Load();

        s.Hotkeys.ConvertKey.Should().Be("Shift");
        Directory.GetFiles(dir.Path, "settings.json.corrupt-*").Should().ContainSingle();
    }

    [Fact]
    public void Newer_schema_is_read_without_downgrading()
    {
        var s = SettingsStore.Parse("""{ "schemaVersion": 99, "hotkeys": { "convertKey": "Win" }, "futureThing": 1 }""", out bool migrated);
        migrated.Should().BeFalse();
        s.Hotkeys.ConvertKey.Should().Be("Win");
    }
}

public class JobQueueTests
{
    private sealed class DelegateExecutor(Func<Job, IJobContext, CancellationToken, Task<JobResult>> run) : IJobExecutor
    {
        public Task<JobResult> ExecuteAsync(Job job, IJobContext context, CancellationToken cancellationToken) => run(job, context, cancellationToken);
    }

    private static JobRequest Request(string name = "a.jpg") => new([$@"C:\in\{name}"], new ConvertOperation("png"));

    private static async Task<Job> WaitAsync(Job job)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!job.IsFinished && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        job.IsFinished.Should().BeTrue("the job should finish in time");
        return job;
    }

    [Fact]
    public async Task Runs_jobs_and_reports_progress()
    {
        var seen = new List<double?>();
        var executor = new DelegateExecutor(async (job, ctx, ct) =>
        {
            ctx.Report(0.5, "metade");
            await Task.Yield();
            return new JobResult([@"C:\in\a.png"]);
        });
        await using var queue = new JobQueue(executor, 2, NullLogger<JobQueue>.Instance);
        queue.JobChanged += j => { lock (seen) { seen.Add(j.Progress); } };

        var job = await WaitAsync(queue.Enqueue(Request(), "a.jpg"));

        job.State.Should().Be(JobState.Succeeded);
        job.Progress.Should().Be(1);
        job.Result!.Outputs.Should().Equal(@"C:\in\a.png");
        lock (seen)
        {
            seen.Should().Contain(0.5);
        }
    }

    [Fact]
    public async Task Respects_the_parallelism_limit()
    {
        int running = 0, peak = 0;
        var executor = new DelegateExecutor(async (_, _, ct) =>
        {
            int now = Interlocked.Increment(ref running);
            InterlockedMax(ref peak, now);
            await Task.Delay(60, ct);
            Interlocked.Decrement(ref running);
            return new JobResult([]);
        });
        await using var queue = new JobQueue(executor, 2, NullLogger<JobQueue>.Instance);

        var jobs = Enumerable.Range(0, 6).Select(i => queue.Enqueue(Request($"{i}.jpg"), $"{i}")).ToList();
        foreach (var j in jobs)
        {
            await WaitAsync(j);
        }

        peak.Should().Be(2);
        jobs.Should().OnlyContain(j => j.State == JobState.Succeeded);
    }

    [Fact]
    public async Task Cancels_a_running_job()
    {
        var started = new TaskCompletionSource();
        var executor = new DelegateExecutor(async (_, _, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new JobResult([]);
        });
        await using var queue = new JobQueue(executor, 1, NullLogger<JobQueue>.Instance);

        var job = queue.Enqueue(Request(), "a");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        job.Cancel();
        await WaitAsync(job);

        job.State.Should().Be(JobState.Canceled);
    }

    [Fact]
    public async Task Cancels_a_queued_job_before_it_starts()
    {
        var gate = new TaskCompletionSource();
        var executor = new DelegateExecutor(async (_, _, _) => { await gate.Task; return new JobResult([]); });
        await using var queue = new JobQueue(executor, 1, NullLogger<JobQueue>.Instance);

        var first = queue.Enqueue(Request("1.jpg"), "1");
        var second = queue.Enqueue(Request("2.jpg"), "2");
        second.Cancel();
        second.State.Should().Be(JobState.Canceled);
        gate.SetResult();
        await WaitAsync(first);
        first.State.Should().Be(JobState.Succeeded);
    }

    [Fact]
    public async Task Known_errors_keep_their_human_message()
    {
        var executor = new DelegateExecutor((_, _, _) => throw new CirandaException("“a.jpg” está vazio (0 bytes).", "size=0", @"C:\in\a.jpg"));
        await using var queue = new JobQueue(executor, 1, NullLogger<JobQueue>.Instance);

        var job = await WaitAsync(queue.Enqueue(Request(), "a"));

        job.State.Should().Be(JobState.Failed);
        job.Error!.UserMessage.Should().Be("“a.jpg” está vazio (0 bytes).");
        job.Error.Details.Should().Contain("size=0").And.Contain(@"C:\in\a.jpg");
        job.Error.FilePath.Should().Be(@"C:\in\a.jpg");
    }

    [Fact]
    public async Task Unexpected_errors_get_a_friendly_message()
    {
        using var _ = new CultureScope("pt-BR");
        var executor = new DelegateExecutor((_, _, _) => throw new InvalidOperationException("boom"));
        await using var queue = new JobQueue(executor, 1, NullLogger<JobQueue>.Instance);

        var job = await WaitAsync(queue.Enqueue(Request(), "a"));

        job.State.Should().Be(JobState.Failed);
        job.Error!.UserMessage.Should().Be("Não foi possível processar “a.jpg”.");
        job.Error.Details.Should().Contain("boom");
    }

    [Fact]
    public void Default_parallelism_is_half_the_cores()
    {
        JobQueue.DefaultParallelism.Should().Be(Math.Max(1, Environment.ProcessorCount / 2));
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}
