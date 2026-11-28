using System.Collections.Concurrent;
using System.Windows.Threading;
using Ciranda.App.Services;
using Ciranda.Core.Jobs;
using Microsoft.Extensions.Logging;

namespace Ciranda.App.Hud;

/// <summary>
/// Shows queued/running/finished jobs in the HUD. Job events arrive on worker threads and are coalesced
/// into at most one UI update per job per ~33 ms, so FFmpeg's chatty progress never floods the dispatcher.
/// </summary>
public sealed class HudService
{
    private static readonly TimeSpan SuccessLinger = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan FailureLinger = TimeSpan.FromSeconds(30);

    private readonly JobQueue _queue;
    private readonly ToastService _toasts;
    private readonly ILogger<HudService> _logger;
    private readonly ConcurrentDictionary<Guid, byte> _pending = new();
    private readonly DispatcherTimer _sweep;
    private Dispatcher? _dispatcher;
    private HudWindow? _window;

    public HudService(SliceExecutor executor, JobQueue queue, ToastService toasts, ILogger<HudService> logger)
    {
        _queue = queue;
        _toasts = toasts;
        _logger = logger;
        executor.JobEnqueued += (job, choice) => Add(job, choice.Model.Category, choice.Slice.Caption);
        _queue.JobChanged += OnJobChanged;
        _sweep = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _sweep.Tick += (_, _) => Sweep();
    }

    public void Start() => _dispatcher = Dispatcher.CurrentDispatcher;

    /// <summary>Adds a job row (UI thread).</summary>
    public void Add(Job job, Core.Catalog.Category? category, string action)
    {
        _window ??= new HudWindow();
        if (_window.Items.Any(r => r.Id == job.Id))
        {
            return;
        }

        _window.Items.Add(new JobRowViewModel(job, category, action, Remove));
        if (!_window.IsVisible)
        {
            _window.Reposition();
            _window.Show();
        }

        _window.Reposition();
        _sweep.Start();
    }

    private void OnJobChanged(Job job)
    {
        if (_dispatcher is null || !_pending.TryAdd(job.Id, 0))
        {
            return;
        }

        _dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
        {
            await Task.Delay(33);
            _pending.TryRemove(job.Id, out _);
            var row = _window?.Items.FirstOrDefault(r => r.Id == job.Id);
            if (row is null)
            {
                return;
            }

            bool wasRunning = row.IsRunning;
            row.Refresh();
            if (wasRunning && job.IsFinished)
            {
                _toasts.Notify(job);
            }
        });
    }

    private void Remove(JobRowViewModel row)
    {
        if (_window is null)
        {
            return;
        }

        _window.Items.Remove(row);
        if (_window.Items.Count == 0)
        {
            _window.Hide();
            _sweep.Stop();
        }
        else
        {
            _window.Reposition();
        }
    }

    /// <summary>Removes finished rows after they have been visible long enough.</summary>
    private void Sweep()
    {
        if (_window is null)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        foreach (var row in _window.Items.ToList())
        {
            if (row.FinishedAt is { } finished && now - finished > (row.IsFailed ? FailureLinger : SuccessLinger) && !_window.IsMouseOver)
            {
                Remove(row);
            }
        }
    }
}
