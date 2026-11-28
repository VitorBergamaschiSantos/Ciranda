using System.Globalization;
using Ciranda.Core.Catalog;
using Ciranda.Core.Engines;
using Ciranda.Core.Jobs;
using Ciranda.Core.Settings;
using Ciranda.Engines.Conversion;
using Ciranda.Engines.Images;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ciranda.Engines.Tests;

/// <summary>Shared engine plumbing: a real EngineLocator (repo engines/) and an executor with every converter.</summary>
internal static class Engines
{
    private static readonly Lazy<EngineLocator> LocatorLazy = new(() => new EngineLocator(() => new EngineSettings(), NullLogger<EngineLocator>.Instance));

    public static EngineLocator Locator => LocatorLazy.Value;

    public static CirandaSettings Settings { get; } = new();

    private static readonly Lazy<EngineSet> SetLazy = new(() => new EngineSet(Locator, () => Settings));

    public static EngineSet Set => SetLazy.Value;

    public static IReadOnlyList<IConverter> Converters => Set.Converters;

    public static IReadOnlyList<IToolRunner> Tools => Set.Tools;

    public static ConversionExecutor Executor(IEngineAvailability? engines = null) =>
        new(Converters, Tools, engines ?? Locator, () => Settings, NullLogger<ConversionExecutor>.Instance);

    /// <summary>Runs one request through a real JobQueue and waits for it.</summary>
    public static async Task<Job> RunAsync(JobRequest request, IEngineAvailability? engines = null, TimeSpan? timeout = null, Action<Job>? onStarted = null)
    {
        await using var queue = new JobQueue(Executor(engines), 1, NullLogger<JobQueue>.Instance);
        var job = queue.Enqueue(request, Path.GetFileName(request.Inputs[0]));
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(120));
        bool started = false;
        while (!job.IsFinished && DateTime.UtcNow < deadline)
        {
            if (!started && job.State == JobState.Running)
            {
                started = true;
                onStarted?.Invoke(job);
            }

            await Task.Delay(15);
        }

        job.IsFinished.Should().BeTrue($"the job should finish within {timeout ?? TimeSpan.FromSeconds(120)}");
        return job;
    }

    public static Task<Job> ConvertAsync(string input, string target) => RunAsync(new JobRequest([input], new ConvertOperation(target)));
}

internal sealed class TempDir : IDisposable
{
    public TempDir(string? suffix = null)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ciranda-engine-tests", Guid.NewGuid().ToString("N")[..8] + (suffix ?? string.Empty));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal sealed class CultureScope : IDisposable
{
    private readonly CultureInfo _ui = CultureInfo.CurrentUICulture;

    public CultureScope(string name) => CultureInfo.CurrentUICulture = new CultureInfo(name);

    public void Dispose() => CultureInfo.CurrentUICulture = _ui;
}

internal sealed class FakeEngines(params EngineId[] missing) : IEngineAvailability
{
    public EngineStatus GetStatus(EngineId id) =>
        missing.Contains(id) ? new EngineStatus(id, EngineState.Missing) : Engines.Locator.GetStatus(id);
}
