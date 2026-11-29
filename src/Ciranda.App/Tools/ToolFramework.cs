using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ciranda.App.Localization;
using Ciranda.App.Services;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Settings;
using Ciranda.Core.Wheel;
using Ciranda.Engines;
using Ciranda.Interop.Display;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Ciranda.App.Tools;

/// <summary>What a tool window works on.</summary>
public sealed class ToolContext
{
    public required IReadOnlyList<string> Inputs { get; init; }

    public required Category Category { get; init; }

    public required string ToolId { get; init; }

    public required EngineSet Engines { get; init; }

    public required CirandaSettings Settings { get; init; }

    public required System.Windows.Media.Color Accent { get; init; }

    public string FirstInput => Inputs[0];

    public string FormatId => FileClassifier.FormatOf(FirstInput)?.Id ?? string.Empty;
}

/// <summary>
/// The tool-specific part of a tool window: a live preview, an options panel, and the options record the runner
/// executes. Editors remember their last choice through a memento (stored per tool in settings.json).
/// </summary>
public interface IToolEditor : IDisposable
{
    /// <summary>Preview area (left); null for options-only tools.</summary>
    UIElement? Preview { get; }

    /// <summary>Options panel (right).</summary>
    UIElement Options { get; }

    /// <summary>Line shown in the footer (estimated size, selection count…).</summary>
    string? Status { get; }

    /// <summary>Why Save is disabled, or null when the options are valid.</summary>
    string? ValidationError { get; }

    event Action? StateChanged;

    Task LoadAsync(ToolContext context, CancellationToken ct);

    /// <summary>Options handed to the runner (see Ciranda.Core.Tools).</summary>
    object? BuildOptions();

    /// <summary>Remembered choice (a small serialisable record), or null when the tool has none.</summary>
    object? CreateMemento();

    Type? MementoType { get; }

    void ApplyMemento(object memento);
}

/// <summary>Opens a tool window for Window-mode slices and queues the job when the user saves.</summary>
public sealed class ToolWindowHandler : ISliceHandler
{
    private readonly ToolEditorRegistry _registry;
    private readonly JobLauncher _launcher;
    private readonly SettingsService _settings;
    private readonly EngineSet _engines;
    private readonly Infrastructure.AutomationChannel _automation;
    private readonly ILogger<ToolWindowHandler> _logger;

    public ToolWindowHandler(ToolEditorRegistry registry, JobLauncher launcher, SettingsService settings, EngineSet engines,
        Infrastructure.AutomationChannel automation, ILogger<ToolWindowHandler> logger)
    {
        _automation = automation;
        _registry = registry;
        _launcher = launcher;
        _settings = settings;
        _engines = engines;
        _logger = logger;
    }

    public bool CanHandle(WheelSlice slice, Category? category) =>
        slice is { Kind: SliceKind.Tool or SliceKind.MultiTool, Mode: ToolMode.Window } && category is { } c && _registry.Has(c, slice.Id);

    public void Handle(WheelChoice choice)
    {
        var category = choice.Model.Category!.Value;
        var editor = _registry.Create(category, choice.Slice.Id);
        var context = new ToolContext
        {
            Inputs = choice.Paths,
            Category = category,
            ToolId = choice.Slice.Id,
            Engines = _engines,
            Settings = _settings.Current,
            Accent = Wpf.Ui.Appearance.ApplicationAccentColorManager.GetColorizationColor(),
        };
        string memoryKey = $"{category}/{choice.Slice.Id}".ToLowerInvariant();
        if (editor.MementoType is { } type && _settings.Current.ToolMemory.TryGetValue(memoryKey, out var saved))
        {
            try
            {
                if (saved.Deserialize(type, SettingsStore.JsonOptions) is { } memento)
                {
                    editor.ApplyMemento(memento);
                }
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Ignoring an unreadable remembered choice for {Tool}", memoryKey);
            }
        }

        var window = new ToolWindow(editor, context, choice.Slice.Caption);
        window.Saved += options =>
        {
            if (editor.CreateMemento() is { } memento)
            {
                _settings.Update(s => s.ToolMemory[memoryKey] = JsonSerializer.SerializeToElement(memento, memento.GetType(), SettingsStore.JsonOptions));
            }

            string display = choice.Paths.Count == 1 ? Path.GetFileName(choice.Paths[0]) : choice.Model.CenterText;
            string? outputDir = SliceExecutor.ResolveOutputDirectory(_settings.Current.Output, choice);
            if (outputDir == string.Empty)
            {
                return; // folder picker cancelled
            }

            _launcher.Launch(new JobRequest(choice.Paths, new ToolOperation(choice.Slice.Id, options), outputDir), display, category, choice.Slice.Caption);
        };
        window.EditorLoaded += () => _automation.Publish("tool-window", new { Tool = choice.Slice.Id, Category = category.ToString(), CanSave = editor.ValidationError is null, editor.Status });
        window.Show();
        window.Activate();
    }
}

/// <summary>Which editor implements which (category, tool).</summary>
public sealed class ToolEditorRegistry
{
    private readonly Dictionary<(Category, string), Func<IToolEditor>> _factories = [];

    public ToolEditorRegistry Register(Category category, string toolId, Func<IToolEditor> factory)
    {
        _factories[(category, toolId)] = factory;
        return this;
    }

    public bool Has(Category category, string toolId) => _factories.ContainsKey((category, toolId));

    public IToolEditor Create(Category category, string toolId) => _factories[(category, toolId)]();

    public IEnumerable<(Category Category, string ToolId)> Registered => _factories.Keys;
}

/// <summary>The compact Fluent window around an editor: preview, options, Cancel/Save; Enter saves, Esc cancels.</summary>
public sealed class ToolWindow : FluentWindow
{
    private readonly IToolEditor _editor;
    private readonly ToolContext _context;
    private readonly Button _save;
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.75 };
    private readonly ContentControl _previewHost = new();
    private readonly CancellationTokenSource _cts = new();

    public ToolWindow(IToolEditor editor, ToolContext context, string caption)
    {
        _editor = editor;
        _context = context;
        string files = context.Inputs.Count == 1 ? Path.GetFileName(context.FirstInput) : UiText.Format("Tool_Files", context.Inputs.Count);
        Title = $"{caption} — {files}";
        Width = editor.Preview is null ? 460 : 1000;
        Height = editor.Preview is null ? 560 : 660;
        MinWidth = 420;
        MinHeight = 380;
        WindowBackdropType = WindowBackdropType.Mica;
        ExtendsContentIntoTitleBar = true;
        WindowCornerPreference = WindowCornerPreference.Round;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Ciranda;component/Assets/ciranda.ico"));

        _save = new Button { Content = UiText.Get("Common_Save"), Appearance = ControlAppearance.Primary, MinWidth = 110, IsDefault = false };
        var cancel = new Button { Content = UiText.Get("Common_Cancel"), MinWidth = 110, Margin = new Thickness(8, 0, 0, 0) };
        _save.Click += (_, _) => Save();
        cancel.Click += (_, _) => Close();

        var footer = new Grid { Margin = new Thickness(16, 10, 16, 14) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_save);
        buttons.Children.Add(cancel);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(_status);
        footer.Children.Add(buttons);

        var body = new Grid { Margin = new Thickness(16, 0, 16, 0) };
        if (editor.Preview is not null)
        {
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            var previewBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 12, 0),
                Child = _previewHost,
            };
            previewBorder.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            body.Children.Add(previewBorder);
        }
        else
        {
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var options = new ScrollViewer { Content = editor.Options, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 6, 0) };
        Grid.SetColumn(options, body.ColumnDefinitions.Count - 1);
        body.Children.Add(options);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new TitleBar { Title = Title, ShowMaximize = false, Icon = new ImageIcon { Source = (System.Windows.Media.ImageSource)Icon } });
        Grid.SetRow(body, 1);
        Grid.SetRow(footer, 2);
        root.Children.Add(body);
        root.Children.Add(footer);
        Content = root;

        _previewHost.Content = new ProgressRing { IsIndeterminate = true, Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _save.IsEnabled = false;
        editor.StateChanged += () => Dispatcher.BeginInvoke(Refresh);
        PreviewKeyDown += OnKey;
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) =>
        {
            _cts.Cancel();
            _editor.Dispose();
        };
        PlaceNearCursor();
    }

    /// <summary>Raised with the options when the user saves.</summary>
    public event Action<object?>? Saved;

    /// <summary>Raised once the editor has loaded its preview (used by the automation channel).</summary>
    public event Action? EditorLoaded;

    private async Task LoadAsync()
    {
        try
        {
            await _editor.LoadAsync(_context, _cts.Token);
            _previewHost.Content = _editor.Preview;
            Refresh();
            EditorLoaded?.Invoke();
        }
        catch (OperationCanceledException)
        {
        }
        catch (CirandaException ex)
        {
            _previewHost.Content = Message(ex.Message);
            _status.Text = ex.Message;
            Serilog.Log.Warning(ex, "Tool {Tool} could not load {Input}", _context.ToolId, _context.FirstInput);
        }
        catch (Exception ex)
        {
            _previewHost.Content = Message(L.Format("Error_Generic", Path.GetFileName(_context.FirstInput)));
            Serilog.Log.Error(ex, "Tool {Tool} failed to load", _context.ToolId);
        }
    }

    private static UIElement Message(string text) => new TextBlock
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(24),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private void Refresh()
    {
        string? error = _editor.ValidationError;
        _save.IsEnabled = error is null;
        _status.Text = error ?? _editor.Status ?? string.Empty;
    }

    private void Save()
    {
        if (_editor.ValidationError is not null)
        {
            return;
        }

        Saved?.Invoke(_editor.BuildOptions());
        Close();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && Keyboard.FocusedElement is not System.Windows.Controls.TextBox { AcceptsReturn: true })
        {
            e.Handled = true;
            Save();
        }
    }

    /// <summary>Opens beside the cursor, kept inside the monitor's work area.</summary>
    private void PlaceNearCursor()
    {
        var (x, y) = ScreenInfo.CursorPosition();
        var monitor = ScreenInfo.MonitorAt(x, y);
        double s = monitor.Scale;
        double left = (x / s) - (Width / 2);
        double top = (y / s) - 120;
        Left = Math.Clamp(left, (monitor.WorkArea.Left / s) + 8, (monitor.WorkArea.Right / s) - Width - 8);
        Top = Math.Clamp(top, (monitor.WorkArea.Top / s) + 8, (monitor.WorkArea.Bottom / s) - Height - 8);
    }
}
