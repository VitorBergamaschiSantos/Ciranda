using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ciranda.App.Localization;
using Ciranda.Engines.Images;
using ImageMagick;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Ciranda.App.Tools;

/// <summary>Common plumbing for editors: change notification, status, debounced async work.</summary>
public abstract class EditorBase : IToolEditor
{
    private readonly Dictionary<string, DispatcherTimer> _debouncers = [];

    protected ToolContext Context { get; private set; } = null!;

    protected CancellationToken Token { get; private set; }

    public abstract UIElement? Preview { get; }

    public abstract UIElement Options { get; }

    public string? Status { get; protected set; }

    public virtual string? ValidationError => null;

    public event Action? StateChanged;

    public virtual Type? MementoType => null;

    public async Task LoadAsync(ToolContext context, CancellationToken ct)
    {
        Context = context;
        Token = ct;
        await OnLoadAsync(ct);
        Notify();
    }

    protected abstract Task OnLoadAsync(CancellationToken ct);

    public abstract object? BuildOptions();

    public virtual object? CreateMemento() => null;

    public virtual void ApplyMemento(object memento)
    {
    }

    protected void Notify() => StateChanged?.Invoke();

    protected static string T(string key) => UiText.Get(key);

    /// <summary>Runs <paramref name="work"/> once input settles (sliders fire many events).</summary>
    protected void Debounce(string key, int milliseconds, Func<Task> work)
    {
        if (!_debouncers.TryGetValue(key, out var timer))
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += async (_, _) =>
            {
                timer.Stop();
                try
                {
                    await ((Func<Task>)timer.Tag!)();
                }
                catch (Exception ex) when (ex is OperationCanceledException or MagickException or Core.Jobs.CirandaException)
                {
                    Serilog.Log.Debug(ex, "Preview update skipped");
                }
            };
            _debouncers[key] = timer;
        }

        timer.Tag = work;
        timer.Stop();
        timer.Start();
    }

    /// <summary>Loads an image downscaled for previews (long side ≤ <paramref name="maxSide"/>).</summary>
    protected static MagickImage LoadPreview(string path, int maxSide = 1400)
    {
        var image = ImageIO.Load(path, Core.Catalog.FileClassifier.FormatOf(path)?.Id ?? "jpg");
        if (Math.Max(image.Width, image.Height) > maxSide)
        {
            image.Resize(new MagickGeometry((uint)maxSide, (uint)maxSide));
        }

        return image;
    }

    protected static BitmapSource Bitmap(MagickImage image) => ImageIO.ToBitmapSource(image);

    public virtual void Dispose()
    {
        foreach (var timer in _debouncers.Values)
        {
            timer.Stop();
        }
    }
}

/// <summary>A list whose items can be reordered by dragging (and with up/down buttons).</summary>
public sealed class ReorderableList : Border
{
    private readonly ListBox _list = new() { AllowDrop = true, MinHeight = 120 };
    private Point _dragStart;

    public ReorderableList()
    {
        Child = _list;
        _list.ItemsSource = Items;
        _list.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(null);
        _list.PreviewMouseMove += OnMove;
        _list.Drop += OnDrop;
        _list.ItemTemplate = Template();
    }

    public sealed record Item(string Path, string Title, string Detail, BitmapSource? Thumbnail);

    public ObservableCollection<Item> Items { get; } = [];

    public event Action? Reordered;

    public void MoveSelected(int delta)
    {
        int index = _list.SelectedIndex;
        int target = index + delta;
        if (index < 0 || target < 0 || target >= Items.Count)
        {
            return;
        }

        Items.Move(index, target);
        _list.SelectedIndex = target;
        Reordered?.Invoke();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _list.SelectedItem is not Item item)
        {
            return;
        }

        var delta = e.GetPosition(null) - _dragStart;
        if (Math.Abs(delta.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(delta.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            DragDrop.DoDragDrop(_list, new DataObject(typeof(Item), item), DragDropEffects.Move);
        }
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(Item)) is not Item dragged)
        {
            return;
        }

        var target = (e.OriginalSource as DependencyObject) is { } d ? ItemsControl.ContainerFromElement(_list, d) as ListBoxItem : null;
        int to = target is null ? Items.Count - 1 : _list.ItemContainerGenerator.IndexFromContainer(target);
        int from = Items.IndexOf(dragged);
        if (from >= 0 && to >= 0 && from != to)
        {
            Items.Move(from, to);
            _list.SelectedIndex = to;
            Reordered?.Invoke();
        }
    }

    private static DataTemplate Template()
    {
        var factory = new FrameworkElementFactory(typeof(DockPanel));
        var image = new FrameworkElementFactory(typeof(System.Windows.Controls.Image));
        image.SetBinding(System.Windows.Controls.Image.SourceProperty, new System.Windows.Data.Binding(nameof(Item.Thumbnail)));
        image.SetValue(FrameworkElement.WidthProperty, 56.0);
        image.SetValue(FrameworkElement.HeightProperty, 40.0);
        image.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 10, 2));
        image.SetValue(System.Windows.Controls.Image.StretchProperty, Stretch.Uniform);
        factory.AppendChild(image);
        var texts = new FrameworkElementFactory(typeof(StackPanel));
        texts.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Item.Title)));
        title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Item.Detail)));
        detail.SetValue(TextBlock.OpacityProperty, 0.7);
        detail.SetValue(TextBlock.FontSizeProperty, 12.0);
        texts.AppendChild(title);
        texts.AppendChild(detail);
        factory.AppendChild(texts);
        return new DataTemplate { VisualTree = factory };
    }

    /// <summary>Up/down buttons for keyboard and mouse users.</summary>
    public UIElement Buttons() => Ui.Column(new WrapPanel
    {
        Children =
        {
            Ui.Action(UiText.Get("Tool_MoveUp"), SymbolRegular.ArrowUp24, () => MoveSelected(-1)),
            Ui.Action(UiText.Get("Tool_MoveDown"), SymbolRegular.ArrowDown24, () => MoveSelected(1)),
        },
    });
}
