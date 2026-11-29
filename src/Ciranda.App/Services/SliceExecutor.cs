using Ciranda.App.Infrastructure;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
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
    private readonly JobLauncher _launcher;
    private readonly SettingsService _settings;
    private readonly ILogger<SliceExecutor> _logger;
    private readonly List<ISliceHandler> _handlers;

    public SliceExecutor(JobLauncher launcher, SettingsService settings, IEnumerable<ISliceHandler> handlers, ILogger<SliceExecutor> logger)
    {
        _launcher = launcher;
        _settings = settings;
        _handlers = handlers.ToList();
        _logger = logger;
    }

    public async void Execute(WheelChoice choice)
    {
        try
        {
            await ExecuteCoreAsync(choice);
        }
        catch (CirandaException ex)
        {
            _logger.LogWarning(ex, "Slice {Kind}/{Id} could not run", choice.Slice.Kind, choice.Slice.Id);
            await GlobalExceptionHandler.ShowFriendlyDialogAsync(ex.ToString(), ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Slice {Kind}/{Id} failed", choice.Slice.Kind, choice.Slice.Id);
            await GlobalExceptionHandler.ShowFriendlyDialogAsync(ex.ToString());
        }
    }

    private async Task ExecuteCoreAsync(WheelChoice choice)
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

            string? outputDir = ResolveOutputDirectory(_settings.Current.Output, choice);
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
            // SliceSupport disables such slices; reaching this means the wheel and the handlers disagree.
            throw new CirandaException(L.Get("Disabled_NotAvailable"), $"No handler for slice {choice.Slice.Kind}/{choice.Slice.Id}.");
        }

        handler.Handle(choice);
    }

    public Job Enqueue(JobRequest request, WheelChoice choice)
    {
        string display = choice.Paths.Count == 1 ? Path.GetFileName(choice.Paths[0].TrimEnd('\\')) : choice.Model.CenterText;
        return _launcher.Launch(request, display, choice.Model.Category, choice.Slice.Caption);
    }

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
    public static string? ResolveOutputDirectory(OutputSettings output, WheelChoice choice)
    {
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
