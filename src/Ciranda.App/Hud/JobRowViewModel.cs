using System.Diagnostics;
using Ciranda.App.Infrastructure;
using Ciranda.App.Localization;
using Ciranda.App.Wheel;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wpf.Ui.Controls;

namespace Ciranda.App.Hud;

/// <summary>One job in the HUD.</summary>
public sealed partial class JobRowViewModel : ObservableObject
{
    private readonly Job _job;
    private readonly Action<JobRowViewModel> _dismiss;

    public JobRowViewModel(Job job, Category? category, string action, Action<JobRowViewModel> dismiss)
    {
        _job = job;
        _dismiss = dismiss;
        Name = job.DisplayName;
        Icon = SliceIcons.ForCategory(category);
        Action = action;
        Status = action;
        Refresh();
    }

    public Guid Id => _job.Id;

    public Job Job => _job;

    public string Name { get; }

    public SymbolRegular Icon { get; }

    /// <summary>"Converter para PNG", "Comprimir"…</summary>
    public string Action { get; }

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _isIndeterminate = true;

    [ObservableProperty]
    private bool _isRunning = true;

    [ObservableProperty]
    private bool _isSucceeded;

    [ObservableProperty]
    private bool _isFailed;

    [ObservableProperty]
    private string? _errorMessage;

    public DateTimeOffset? FinishedAt { get; private set; }

    public string? FirstOutput => _job.Result?.Outputs.FirstOrDefault();

    /// <summary>Pulls the latest state from the job (called on the UI thread, throttled).</summary>
    public void Refresh()
    {
        switch (_job.State)
        {
            case JobState.Queued:
                Status = UiText.Get("Hud_Queued");
                IsIndeterminate = true;
                break;
            case JobState.Running:
                IsIndeterminate = _job.Progress is null;
                Progress = (_job.Progress ?? 0) * 100;
                Status = _job.Stage ?? Action;
                break;
            case JobState.Succeeded:
                IsRunning = false;
                IsSucceeded = true;
                Progress = 100;
                FinishedAt = DateTimeOffset.Now;
                var outputs = _job.Result?.Outputs ?? [];
                Status = _job.Request.Operation is MoveOperation move ? UiText.Format("Hud_Moved", Path.GetFileName(move.Destination.TrimEnd('\\')) is { Length: > 0 } folder ? folder : move.Destination) : outputs.Count switch
                {
                    0 => UiText.Get("Hud_Done"),
                    1 => UiText.Format("Hud_Saved", Path.GetFileName(outputs[0].TrimEnd('\\'))),
                    _ => UiText.Format("Hud_SavedMany", outputs.Count),
                };
                if (_job.Result?.Note is { } note)
                {
                    Status += " · " + note;
                }

                break;
            case JobState.Failed:
                IsRunning = false;
                IsFailed = true;
                FinishedAt = DateTimeOffset.Now;
                ErrorMessage = _job.Error?.UserMessage;
                Status = _job.Error?.UserMessage ?? UiText.Get("Error_Title");
                break;
            case JobState.Canceled:
                IsRunning = false;
                FinishedAt = DateTimeOffset.Now;
                Status = UiText.Get("Hud_Canceled");
                break;
        }

        OnPropertyChanged(nameof(FirstOutput));
        ShowInExplorerCommand.NotifyCanExecuteChanged();
        OpenCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Cancel() => _job.Cancel();

    [RelayCommand(CanExecute = nameof(HasOutput))]
    private void Open()
    {
        if (FirstOutput is { } output)
        {
            Shell.Open(output);
        }
    }

    [RelayCommand(CanExecute = nameof(HasOutput))]
    private void ShowInExplorer()
    {
        if (FirstOutput is { } output)
        {
            Shell.Reveal(output);
        }
    }

    [RelayCommand]
    private void CopyDetails() => ClipboardHelper.TrySetText(_job.Error?.Details ?? _job.Error?.UserMessage ?? string.Empty);

    [RelayCommand]
    private void Dismiss() => _dismiss(this);

    private bool HasOutput() => FirstOutput is not null;
}

/// <summary>Opening files and folders through Explorer.</summary>
public static class Shell
{
    public static void Open(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Serilog.Log.Warning(ex, "Could not open {Path}", path);
            Reveal(path);
        }
    }

    /// <summary>Opens Explorer with the item selected.</summary>
    public static void Reveal(string path)
    {
        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        if (File.Exists(path) || Directory.Exists(path))
        {
            psi.ArgumentList.Add($"/select,{path}");
        }
        else
        {
            psi.ArgumentList.Add(Path.GetDirectoryName(path) ?? path);
        }

        Process.Start(psi);
    }
}
