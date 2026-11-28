using Ciranda.App.Infrastructure;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Settings;
using Ciranda.Core.Wheel;
using Microsoft.Extensions.Logging;

namespace Ciranda.App.Services;

/// <summary>A selection the user confirmed on the wheel.</summary>
/// <param name="Slice">The chosen slice.</param>
/// <param name="Model">The wheel it came from.</param>
/// <param name="Paths">Real paths (virtual files already materialised).</param>
/// <param name="FromVirtualSource">True when the files came from a virtual drag (no original folder).</param>
public sealed record WheelChoice(WheelSlice Slice, WheelModel Model, IReadOnlyList<string> Paths, bool FromVirtualSource);

/// <summary>Turns a confirmed slice into work: a background job, a tool window or a file action.</summary>
public sealed class SliceExecutor
{
    private readonly JobQueue _queue;
    private readonly SettingsService _settings;
    private readonly AutomationChannel _automation;
    private readonly ILogger<SliceExecutor> _logger;
    private readonly List<ISliceHandler> _handlers;

    public SliceExecutor(JobQueue queue, SettingsService settings, AutomationChannel automation, IEnumerable<ISliceHandler> handlers, ILogger<SliceExecutor> logger)
    {
        _queue = queue;
        _settings = settings;
        _automation = automation;
        _handlers = handlers.ToList();
        _logger = logger;
        _queue.JobChanged += job =>
        {
            if (job.IsFinished)
            {
                _automation.Publish("job-finished", new { State = job.State.ToString(), Outputs = job.Result?.Outputs ?? [], Error = job.Error?.UserMessage });
            }
        };
    }

    public async void Execute(WheelChoice choice)
    {
        _logger.LogInformation("Executing {Kind} {Id} on {Count} item(s)", choice.Slice.Kind, choice.Slice.Id, choice.Paths.Count);
        if (choice.Slice.Kind == SliceKind.Format || choice.Slice is { Kind: SliceKind.Tool or SliceKind.MultiTool, Mode: ToolMode.Direct })
        {
            Dictionary<string, string>? options = null;
            if (choice.Slice.Kind == SliceKind.Format && choice.Slice.Id == "epub" && choice.Model.Category == Category.Pdf)
            {
                // The spec asks: reflowable text or the original pages (fixed layout)?
                string? layout = await AskEpubLayoutAsync();
                if (layout is null)
                {
                    return;
                }

                options = new Dictionary<string, string> { ["epub-layout"] = layout };
            }

            string? outputDir = ResolveOutputDirectory(choice);
            if (outputDir == string.Empty)
            {
                return; // user cancelled the folder picker
            }

            JobOperation op = choice.Slice.Kind == SliceKind.Format ? new ConvertOperation(choice.Slice.Id, options) : new ToolOperation(choice.Slice.Id);
            Enqueue(new JobRequest(choice.Paths, op, outputDir), choice);
            return;
        }

        var handler = _handlers.FirstOrDefault(h => h.CanHandle(choice.Slice, choice.Model.Category));
        if (handler is null)
        {
            throw new InvalidOperationException($"No handler for slice {choice.Slice.Kind}/{choice.Slice.Id}.");
        }

        handler.Handle(choice);
    }

    public Job Enqueue(JobRequest request, WheelChoice choice)
    {
        string display = choice.Paths.Count == 1 ? Path.GetFileName(choice.Paths[0].TrimEnd('\\')) : choice.Model.CenterText;
        var job = _queue.Enqueue(request, display);
        JobEnqueued?.Invoke(job, choice);
        return job;
    }

    /// <summary>Raised on the UI thread when a job is queued (the HUD subscribes).</summary>
    public event Action<Job, WheelChoice>? JobEnqueued;

    /// <summary>"reflow", "fixed" or null when the user cancels.</summary>
    private static async Task<string?> AskEpubLayoutAsync()
    {
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = Localization.UiText.Get("Epub_Title"),
            Content = Localization.UiText.Get("Epub_Body"),
            PrimaryButtonText = Localization.UiText.Get("Epub_Reflow"),
            SecondaryButtonText = Localization.UiText.Get("Epub_Fixed"),
            CloseButtonText = Localization.UiText.Get("Common_Cancel"),
            Topmost = true,
        };
        return await box.ShowDialogAsync() switch
        {
            Wpf.Ui.Controls.MessageBoxResult.Primary => "reflow",
            Wpf.Ui.Controls.MessageBoxResult.Secondary => "fixed",
            _ => null,
        };
    }

    /// <summary>null = next to the original; "" = cancelled; otherwise the chosen folder.</summary>
    public string? ResolveOutputDirectory(WheelChoice choice)
    {
        var output = _settings.Current.Output;
        switch (output.Location)
        {
            case OutputLocation.FixedFolder when !string.IsNullOrWhiteSpace(output.FixedFolder):
                return output.FixedFolder;
            case OutputLocation.AskEveryTime:
                var dialog = new Microsoft.Win32.OpenFolderDialog
                {
                    InitialDirectory = choice.FromVirtualSource ? AppPaths.Downloads : Path.GetDirectoryName(choice.Paths[0].TrimEnd('\\')),
                };
                return dialog.ShowDialog() == true ? dialog.FolderName : string.Empty;
            default:
                return choice.FromVirtualSource ? AppPaths.Downloads : null;
        }
    }
}

/// <summary>Handles slices that are not plain jobs: tool windows (milestone 6) and file actions (milestone 7).</summary>
public interface ISliceHandler
{
    bool CanHandle(WheelSlice slice, Category? category);

    void Handle(WheelChoice choice);
}
