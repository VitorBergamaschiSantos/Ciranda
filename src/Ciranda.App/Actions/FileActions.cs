using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ciranda.App.Infrastructure;
using Ciranda.App.Localization;
using Ciranda.App.Services;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Wheel;
using Ciranda.Interop.Display;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Controls;
using static Ciranda.Core.Catalog.FormatCatalog;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Ciranda.App.Actions;

/// <summary>The Actions wheel (Alt): Share, Float, Copy, Move, Copy path, Terminal.</summary>
public sealed class FileActionsHandler : ISliceHandler
{
    private const int MaxRecentFolders = 8;

    private static readonly HashSet<string> Ids = [ActionIds.Share, ActionIds.Float, ActionIds.Copy, ActionIds.Move, ActionIds.CopyPath, ActionIds.Terminal];

    private readonly ShelfService _shelf;
    private readonly JobLauncher _launcher;
    private readonly SettingsService _settings;
    private readonly ILogger<FileActionsHandler> _logger;

    public FileActionsHandler(ShelfService shelf, JobLauncher launcher, SettingsService settings, ILogger<FileActionsHandler> logger)
    {
        _shelf = shelf;
        _launcher = launcher;
        _settings = settings;
        _logger = logger;
    }

    public bool CanHandle(WheelSlice slice, Category? category) => slice.Kind == SliceKind.Action && Ids.Contains(slice.Id);

    public void Handle(WheelChoice choice)
    {
        var paths = choice.Paths.Select(p => p.TrimEnd('\\')).ToList();
        _logger.LogInformation("Action {Action} on {Count} item(s)", choice.Slice.Id, paths.Count);
        switch (choice.Slice.Id)
        {
            case ActionIds.Share:
                _ = ShareAsync(paths);
                break;
            case ActionIds.Float:
                _shelf.Add(paths);
                break;
            case ActionIds.Copy:
                if (FileClipboard.TrySet(FileClipboard.CreateFileDrop(paths)))
                {
                    CursorToast.Show(paths.Count == 1 ? UiText.Get("Action_Copied") : UiText.Format("Action_CopiedMany", paths.Count));
                }

                break;
            case ActionIds.CopyPath:
                if (FileClipboard.TrySet(FileClipboard.PathsText(paths)))
                {
                    CursorToast.Show(paths.Count == 1 ? UiText.Get("Action_PathCopied") : UiText.Format("Action_PathsCopied", paths.Count));
                }

                break;
            case ActionIds.Move:
                AskDestination(choice, paths);
                break;
            case ActionIds.Terminal:
                try
                {
                    TerminalLauncher.Open(paths, _settings.Current.Shelf.Terminal);
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    throw new CirandaException(UiText.Get("Action_TerminalFailed"), ex.ToString(), inner: ex);
                }

                break;
        }
    }

    private async Task ShareAsync(IReadOnlyList<string> paths)
    {
        try
        {
            await ShareService.ShareAsync(paths);
        }
        catch (CirandaException ex)
        {
            _logger.LogWarning(ex, "Share failed");
            await GlobalExceptionHandler.ShowFriendlyDialogAsync(ex.ToString(), ex.Message);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            _logger.LogError(ex, "Share sheet failed");
            await GlobalExceptionHandler.ShowFriendlyDialogAsync(ex.ToString(), UiText.Get("Share_Failed"));
        }
    }

    private void AskDestination(WheelChoice choice, IReadOnlyList<string> paths)
    {
        var recents = _settings.Current.Output.RecentMoveFolders.Where(Directory.Exists).ToList();
        string? currentFolder = Path.GetDirectoryName(paths[0]);
        var window = new MoveWindow(paths, recents.Where(r => !string.Equals(r.TrimEnd('\\'), currentFolder?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList(), currentFolder);
        window.Chosen += destination =>
        {
            _settings.Update(s =>
            {
                s.Output.RecentMoveFolders.RemoveAll(r => string.Equals(r.TrimEnd('\\'), destination.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                s.Output.RecentMoveFolders.Insert(0, destination);
                if (s.Output.RecentMoveFolders.Count > MaxRecentFolders)
                {
                    s.Output.RecentMoveFolders.RemoveRange(MaxRecentFolders, s.Output.RecentMoveFolders.Count - MaxRecentFolders);
                }
            });
            string display = paths.Count == 1 ? Path.GetFileName(paths[0]) : choice.Model.CenterText;
            _launcher.Launch(new JobRequest(paths, new MoveOperation(destination)), display, choice.Model.Category, choice.Slice.Caption);
        };
        window.Show();
        window.Activate();
    }
}

/// <summary>"Mover para…": recent destinations for one click, or any folder.</summary>
public sealed class MoveWindow : FluentWindow
{
    private readonly IReadOnlyList<string> _recents;
    private readonly string? _initialFolder;

    public MoveWindow(IReadOnlyList<string> items, IReadOnlyList<string> recents, string? initialFolder)
    {
        _recents = recents;
        _initialFolder = initialFolder;
        Title = items.Count == 1 ? UiText.Format("Move_TitleOne", Path.GetFileName(items[0])) : UiText.Format("Move_TitleMany", items.Count);
        Width = 420;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 620;
        ResizeMode = ResizeMode.NoResize;
        WindowBackdropType = WindowBackdropType.Mica;
        ExtendsContentIntoTitleBar = true;
        WindowCornerPreference = WindowCornerPreference.Round;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Topmost = true;

        var body = new StackPanel { Margin = new Thickness(16, 0, 16, 16) };
        if (recents.Count > 0)
        {
            body.Children.Add(new TextBlock { Text = UiText.Get("Move_Recent"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 6) });
            for (int i = 0; i < recents.Count; i++)
            {
                body.Children.Add(FolderButton(recents[i], i + 1));
            }
        }
        else
        {
            var hint = new TextBlock { Text = UiText.Get("Move_NoRecent"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            body.Children.Add(hint);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var browse = new Button { Content = UiText.Get("Move_Browse"), Appearance = ControlAppearance.Primary, Icon = new SymbolIcon { Symbol = SymbolRegular.FolderOpen24 } };
        browse.Click += (_, _) => Browse();
        var cancel = new Button { Content = UiText.Get("Common_Cancel"), Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close();
        buttons.Children.Add(browse);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);

        var root = new StackPanel();
        root.Children.Add(new TitleBar { Title = Title, ShowMaximize = false, ShowMinimize = false });
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 560 });
        Content = root;
        PreviewKeyDown += OnKey;
        Loaded += (_, _) => PlaceNearCursor();
    }

    /// <summary>Raised with the destination folder.</summary>
    public event Action<string>? Chosen;

    private Button FolderButton(string folder, int number)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } n ? n : folder, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var path = new TextBlock { Text = folder, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        path.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        text.Children.Add(path);
        var button = new Button
        {
            Content = text,
            Icon = new SymbolIcon { Symbol = SymbolRegular.Folder24 },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 6),
            Padding = new Thickness(10, 6, 10, 6),
            ToolTip = number <= 9 ? $"{folder}  ({number})" : folder,
        };
        button.Click += (_, _) => Choose(folder);
        return button;
    }

    private void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Title,
            InitialDirectory = _recents.FirstOrDefault() ?? _initialFolder ?? string.Empty,
        };
        if (dialog.ShowDialog(this) == true)
        {
            Choose(dialog.FolderName);
        }
    }

    private void Choose(string folder)
    {
        Close();
        Chosen?.Invoke(folder);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key is >= Key.D1 and <= Key.D9 && (e.Key - Key.D1) < _recents.Count)
        {
            Choose(_recents[e.Key - Key.D1]);
            e.Handled = true;
        }
    }

    private void PlaceNearCursor()
    {
        var (x, y) = ScreenInfo.CursorPosition();
        var monitor = ScreenInfo.MonitorAt(x, y);
        double s = monitor.Scale;
        Left = Math.Clamp((x / s) - (ActualWidth / 2), (monitor.WorkArea.Left / s) + 8, (monitor.WorkArea.Right / s) - ActualWidth - 8);
        Top = Math.Clamp((y / s) - 60, (monitor.WorkArea.Top / s) + 8, (monitor.WorkArea.Bottom / s) - ActualHeight - 8);
    }
}
