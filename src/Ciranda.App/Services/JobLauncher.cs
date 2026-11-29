using Ciranda.App.Infrastructure;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;

namespace Ciranda.App.Services;

/// <summary>Queues jobs and tells the HUD about them. Shared by the wheel and the tool windows.</summary>
public sealed class JobLauncher
{
    private readonly JobQueue _queue;

    public JobLauncher(JobQueue queue, AutomationChannel automation)
    {
        _queue = queue;
        _queue.JobChanged += job =>
        {
            if (job.IsFinished)
            {
                automation.Publish("job-finished", new { State = job.State.ToString(), Outputs = job.Result?.Outputs ?? [], Error = job.Error?.UserMessage });
            }
        };
    }

    /// <summary>Raised on the calling (UI) thread when a job is queued: (job, category, action caption).</summary>
    public event Action<Job, Category?, string>? JobEnqueued;

    public Job Launch(JobRequest request, string displayName, Category? category, string caption)
    {
        var job = _queue.Enqueue(request, displayName);
        JobEnqueued?.Invoke(job, category, caption);
        return job;
    }
}
