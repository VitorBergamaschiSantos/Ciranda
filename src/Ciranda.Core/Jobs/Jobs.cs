using System.Threading.Channels;
using Ciranda.Core.Localization;
using Microsoft.Extensions.Logging;

namespace Ciranda.Core.Jobs;

/// <summary>What a job does.</summary>
public abstract record JobOperation;

/// <summary>Convert every input to <paramref name="TargetFormatId"/>.</summary>
/// <param name="Options">Per-conversion choices, e.g. ["epub-layout"] = "fixed" | "reflow".</param>
public sealed record ConvertOperation(string TargetFormatId, IReadOnlyDictionary<string, string>? Options = null) : JobOperation;

/// <summary>Run a tool with typed options (null for tools without options).</summary>
public sealed record ToolOperation(string ToolId, object? Options = null) : JobOperation;

/// <summary>"Mover": move the inputs (files or folders) into <paramref name="Destination"/>. The only operation that changes the originals.</summary>
public sealed record MoveOperation(string Destination) : JobOperation;

/// <summary>A unit of work submitted to the queue.</summary>
/// <param name="Inputs">Source paths (never modified).</param>
/// <param name="Operation">The conversion or tool.</param>
/// <param name="OutputDirectory">Explicit output folder (fixed folder / "ask" mode); null means next to the original.</param>
public sealed record JobRequest(IReadOnlyList<string> Inputs, JobOperation Operation, string? OutputDirectory = null);

public enum JobState
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Canceled,
}

/// <summary>A failure explained in plain pt-BR/en plus technical details for "Copiar detalhes".</summary>
public sealed record JobError(string UserMessage, string Details, string? FilePath = null);

/// <summary>What a successful job produced.</summary>
public sealed record JobResult(IReadOnlyList<string> Outputs, string? Note = null);

/// <summary>An error whose message is safe to show to the user as is.</summary>
public class CirandaException : Exception
{
    public CirandaException(string userMessage, string? details = null, string? filePath = null, Exception? inner = null)
        : base(userMessage, inner)
    {
        Details = details;
        FilePath = filePath;
    }

    public string? Details { get; }

    public string? FilePath { get; }
}

/// <summary>Progress sink handed to executors.</summary>
public interface IJobContext
{
    /// <summary>Reports progress in [0,1] (null = indeterminate) and an optional stage description.</summary>
    void Report(double? fraction, string? stage = null);
}

/// <summary>Runs the actual work for a job. Implemented in Ciranda.Engines.</summary>
public interface IJobExecutor
{
    Task<JobResult> ExecuteAsync(Job job, IJobContext context, CancellationToken cancellationToken);
}

/// <summary>A queued or running conversion. Observable through <see cref="Changed"/> (raised on worker threads).</summary>
public sealed class Job : IJobContext
{
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _gate = new();

    internal Job(JobRequest request, string displayName)
    {
        Request = request;
        DisplayName = displayName;
    }

    public Guid Id { get; } = Guid.NewGuid();

    public JobRequest Request { get; }

    public string DisplayName { get; }

    public JobState State { get; private set; } = JobState.Queued;

    /// <summary>Progress in [0,1]; null while indeterminate.</summary>
    public double? Progress { get; private set; }

    public string? Stage { get; private set; }

    public JobResult? Result { get; private set; }

    public JobError? Error { get; private set; }

    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.Now;

    public DateTimeOffset? CompletedAt { get; private set; }

    public bool IsFinished => State is JobState.Succeeded or JobState.Failed or JobState.Canceled;

    internal CancellationToken Token => _cts.Token;

    public event Action<Job>? Changed;

    public void Cancel()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        lock (_gate)
        {
            if (State != JobState.Queued)
            {
                return;
            }
        }

        Finish(JobState.Canceled);
    }

    void IJobContext.Report(double? fraction, string? stage)
    {
        lock (_gate)
        {
            if (State != JobState.Running)
            {
                return;
            }

            Progress = fraction is null ? null : Math.Clamp(fraction.Value, 0, 1);
            if (stage is not null)
            {
                Stage = stage;
            }
        }

        Changed?.Invoke(this);
    }

    internal bool TryStart()
    {
        lock (_gate)
        {
            if (State != JobState.Queued)
            {
                return false;
            }

            State = JobState.Running;
        }

        Changed?.Invoke(this);
        return true;
    }

    internal void Finish(JobState state, JobResult? result = null, JobError? error = null)
    {
        lock (_gate)
        {
            if (IsFinished)
            {
                return;
            }

            State = state;
            Result = result;
            Error = error;
            if (state == JobState.Succeeded)
            {
                Progress = 1;
            }

            CompletedAt = DateTimeOffset.Now;
        }

        Changed?.Invoke(this);
        _cts.Dispose();
    }
}

/// <summary>
/// Background job queue with configurable parallelism. Jobs run on the thread pool; cancellation is
/// cooperative through each job's CancellationToken.
/// </summary>
public sealed class JobQueue : IAsyncDisposable
{
    private readonly IJobExecutor _executor;
    private readonly ILogger<JobQueue> _logger;
    private readonly Channel<Job> _channel = Channel.CreateUnbounded<Job>(new UnboundedChannelOptions { SingleReader = false });
    private readonly List<Job> _jobs = [];
    private readonly Lock _jobsGate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly List<Task> _workers = [];

    /// <param name="maxParallel">Number of concurrent jobs; values below 1 mean "cores / 2".</param>
    public JobQueue(IJobExecutor executor, int maxParallel, ILogger<JobQueue> logger)
    {
        _executor = executor;
        _logger = logger;
        MaxParallel = maxParallel >= 1 ? maxParallel : DefaultParallelism;
        for (int i = 0; i < MaxParallel; i++)
        {
            _workers.Add(Task.Run(WorkerLoopAsync));
        }
    }

    public static int DefaultParallelism => Math.Max(1, Environment.ProcessorCount / 2);

    public int MaxParallel { get; }

    public event Action<Job>? JobAdded;

    public event Action<Job>? JobChanged;

    public IReadOnlyList<Job> Snapshot()
    {
        lock (_jobsGate)
        {
            return _jobs.ToList();
        }
    }

    public Job Enqueue(JobRequest request, string displayName)
    {
        var job = new Job(request, displayName);
        job.Changed += j => JobChanged?.Invoke(j);
        lock (_jobsGate)
        {
            _jobs.Add(job);
            if (_jobs.Count > 200)
            {
                _jobs.RemoveAll(j => j.IsFinished && j.CompletedAt < DateTimeOffset.Now.AddHours(-1));
            }
        }

        JobAdded?.Invoke(job);
        if (!_channel.Writer.TryWrite(job))
        {
            job.Finish(JobState.Canceled);
        }

        return job;
    }

    /// <summary>Cancels every queued or running job.</summary>
    public void CancelAll()
    {
        foreach (var job in Snapshot().Where(j => !j.IsFinished))
        {
            job.Cancel();
        }
    }

    private async Task WorkerLoopAsync()
    {
        try
        {
            await foreach (var job in _channel.Reader.ReadAllAsync(_shutdown.Token).ConfigureAwait(false))
            {
                if (!job.TryStart())
                {
                    continue;
                }

                await RunAsync(job).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
    }

    private async Task RunAsync(Job job)
    {
        var started = DateTimeOffset.Now;
        _logger.LogInformation("Job {JobId} started: {Operation} on {Inputs}", job.Id, job.Request.Operation, job.Request.Inputs);
        try
        {
            var token = job.Token;
            var result = await _executor.ExecuteAsync(job, job, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            job.Finish(JobState.Succeeded, result);
            _logger.LogInformation("Job {JobId} succeeded in {Elapsed} → {Outputs}", job.Id, DateTimeOffset.Now - started, result.Outputs);
        }
        catch (OperationCanceledException)
        {
            job.Finish(JobState.Canceled);
            _logger.LogInformation("Job {JobId} canceled", job.Id);
        }
        catch (ObjectDisposedException) when (job.State == JobState.Canceled)
        {
        }
        catch (CirandaException ex)
        {
            _logger.LogWarning(ex, "Job {JobId} failed: {Message}", job.Id, ex.Message);
            job.Finish(JobState.Failed, error: new JobError(ex.Message, BuildDetails(job, ex), ex.FilePath));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Job {JobId} crashed", job.Id);
            string file = job.Request.Inputs.Count > 0 ? Path.GetFileName(job.Request.Inputs[0]) : job.DisplayName;
            job.Finish(JobState.Failed, error: new JobError(L.Format("Error_Generic", file), BuildDetails(job, ex), job.Request.Inputs.FirstOrDefault()));
        }
    }

    private static string BuildDetails(Job job, Exception ex) =>
        $"""
        Ciranda {typeof(JobQueue).Assembly.GetName().Version}
        Operação: {job.Request.Operation}
        Entradas:
          {string.Join(Environment.NewLine + "  ", job.Request.Inputs)}
        {(ex is CirandaException { Details: { } d } ? d + Environment.NewLine : string.Empty)}{ex}
        """;

    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        CancelAll();
        await _shutdown.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(_workers).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("Job workers did not stop within 5 s");
        }

        _shutdown.Dispose();
    }
}
