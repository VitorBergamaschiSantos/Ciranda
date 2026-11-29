using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ciranda.App.Localization;
using Ciranda.App.Services;
using Ciranda.Interop.Display;
using Ciranda.Interop.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using Image = System.Windows.Controls.Image;
using ListBox = System.Windows.Controls.ListBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Ciranda.App.Actions;

/// <summary>One file or folder parked on the shelf.</summary>
public sealed partial class ShelfItem : ObservableObject
{
    public ShelfItem(string path)
    {
        Path = path.TrimEnd('\\');
        Name = System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
        Detail = Directory.Exists(Path) ? UiText.Get("Shelf_Folder") : File.Exists(Path) ? Ciranda.Engines.Media.MediaArgs.FormatSize(new FileInfo(Path).Length) : string.Empty;
    }

    public string Path { get; }

    public string Name { get; }

    public string Detail { get; }

    [ObservableProperty]
    private BitmapSource? _thumbnail;
}

/// <summary>Owns the shelf's items and its single window (opened by "Flutuar" and the tray).</summary>
public sealed class ShelfService
{
    private readonly SettingsService _settings;
    private readonly Infrastructure.AutomationChannel _automation;
    private ShelfWindow? _window;

    public ShelfService(SettingsService settings, Infrastructure.AutomationChannel automation)
    {
        _settings = settings;
        _automation = automation;
    }

    public ObservableCollection<ShelfItem> Items { get; } = [];

    public bool IsOpen => _window is not null;

    public void Add(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            string clean = path.TrimEnd('\\');
            if (!Items.Any(i => string.Equals(i.Path, clean, StringComparison.OrdinalIgnoreCase)) && (File.Exists(clean) || Directory.Exists(clean)))
            {
                var item = new ShelfItem(clean);
                Items.Add(item);
                Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => item.Thumbnail = ShellImages.Get(item.Path, 64));
            }
        }

        Show();
        _automation.Publish("shelf", new { Count = Items.Count, Paths = Items.Select(i => i.Path).ToArray() });
    }

    public void Show()
    {
        if (_window is null)
        {
            _window = new ShelfWindow(this, _settings);
            _window.Closed += (_, _) => _window = null;
            _window.Show();
        }

        _window.Reveal();
    }

    public void Toggle()
    {
        if (_window is null)
        {
            Show();
        }
        else
        {
            _window.Close();
        }
    }

    public void Remove(IEnumerable<ShelfItem> items)
    {
        foreach (var item in items.ToList())
        {
            Items.Remove(item);
        }
    }

    /// <summary>Drops items whose file was moved or deleted (e.g. dragged out with Move).</summary>
    public void Prune() => Remove(Items.Where(i => !File.Exists(i.Path) && !Directory.Exists(i.Path)));
}

/// <summary>
/// "Flutuar": an always-on-top shelf. Files dragged out go to other apps (FileDrop, copy by default); files can
/// be dropped in. Dragged to the left or right edge it docks there and folds into a thin tab that opens on hover
/// or when files are dragged over it.
/// </summary>
public sealed class ShelfWindow : Window
{
    private const double ExpandedWidth = 260;
    private const double TabWidth = 20;
    private const double DockSnap = 48;

    private readonly ShelfService _shelf;
    private readonly SettingsService _settings;
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Extended, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), Opacity = 0.7 };
    private readonly TextBlock _empty;
    private readonly Grid _expanded = new();
    private readonly Border _tab;
    private readonly TextBlock _tabCount = new() { Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _pin;
    private readonly DispatcherTimer _collapseTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private Point _dragStart;
    private bool _draggingOut;
    private bool _collapsed;

    public ShelfWindow(ShelfService shelf, SettingsService settings)
    {
        _shelf = shelf;
        _settings = settings;
        Title = UiText.Get("Shelf_Title");
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Width = ExpandedWidth;
        Height = 380;
        AllowDrop = true;
        var accent = Wpf.Ui.Appearance.ApplicationAccentColorManager.GetColorizationColor();

        // ---- expanded content
        var header = new Grid { Margin = new Thickness(10, 8, 6, 4), Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(new SymbolIcon { Symbol = SymbolRegular.Album24, FontSize = 16 });
        title.Children.Add(new TextBlock { Text = UiText.Get("Shelf_Title"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(_count);
        header.Children.Add(title);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        _pin = HeaderButton(SymbolRegular.Pin24, UiText.Get("Shelf_Pin"), TogglePin);
        buttons.Children.Add(_pin);
        buttons.Children.Add(HeaderButton(SymbolRegular.Delete24, UiText.Get("Shelf_Clear"), () => _shelf.Items.Clear()));
        buttons.Children.Add(HeaderButton(SymbolRegular.Dismiss24, UiText.Get("Shelf_Close"), Close));
        Grid.SetColumn(buttons, 1);
        header.Children.Add(buttons);
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 1 && e.OriginalSource is not System.Windows.Controls.Primitives.ButtonBase)
            {
                DragMove();
                AfterMove();
            }
        };

        _list.ItemsSource = shelf.Items;
        _list.ItemTemplate = ItemTemplate();
        _list.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(this);
        _list.PreviewMouseMove += OnListMouseMove;
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete)
            {
                _shelf.Remove(_list.SelectedItems.Cast<ShelfItem>());
            }
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);

        _empty = new TextBlock
        {
            Text = UiText.Get("Shelf_Empty"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24),
            Opacity = 0.6,
            IsHitTestVisible = false,
        };

        var dragAll = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(8, 4, 8, 8),
            Background = new SolidColorBrush(Color.FromArgb(0x30, accent.R, accent.G, accent.B)),
            Cursor = Cursors.Hand,
            ToolTip = UiText.Get("Shelf_DragAllHint"),
            Child = new TextBlock { Text = UiText.Get("Shelf_DragAll"), HorizontalAlignment = HorizontalAlignment.Center },
        };
        dragAll.MouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(this);
        dragAll.MouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed && Moved(e))
            {
                DragOut(_shelf.Items.ToList(), dragAll);
            }
        };

        _expanded.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _expanded.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _expanded.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _expanded.Children.Add(header);
        Grid.SetRow(_list, 1);
        Grid.SetRow(_empty, 1);
        Grid.SetRow(dragAll, 2);
        _expanded.Children.Add(_list);
        _expanded.Children.Add(_empty);
        _expanded.Children.Add(dragAll);

        // ---- folded tab (docked)
        var tabContent = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        tabContent.Children.Add(new SymbolIcon { Symbol = SymbolRegular.Album24, FontSize = 14, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center });
        tabContent.Children.Add(_tabCount);
        _tab = new Border
        {
            Background = new SolidColorBrush(accent),
            CornerRadius = new CornerRadius(8),
            Child = tabContent,
            Visibility = Visibility.Collapsed,
            ToolTip = UiText.Get("Shelf_Title"),
        };

        var root = new Grid();
        var surface = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(8),
            Child = _expanded,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.28 },
        };
        surface.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
        surface.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        root.Children.Add(surface);
        root.Children.Add(_tab);
        Content = root;

        shelf.Items.CollectionChanged += (_, _) => UpdateCounts();
        DragEnter += OnDragEnter;
        DragOver += OnDragOver;
        Drop += OnDrop;
        MouseEnter += (_, _) =>
        {
            _collapseTimer.Stop();
            if (_collapsed)
            {
                SetCollapsed(false);
            }
        };
        MouseLeave += (_, _) => ScheduleCollapse();
        DragLeave += (_, _) => ScheduleCollapse();
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (IsDocked && !IsMouseOver && !_draggingOut)
            {
                SetCollapsed(true);
            }
        };
        SourceInitialized += (_, _) =>
        {
            // Tool window: no Alt+Tab entry, and never steals focus when it appears.
            var hwnd = new WindowInteropHelper(this).Handle;
            const int GwlExStyle = -20, ToolWindowStyle = 0x80;
            SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | ToolWindowStyle);
            PlaceInitially();
        };
        UpdateCounts();
    }

    private bool IsDocked => _settings.Current.Shelf.DockEdge is "left" or "right";

    /// <summary>Brings the shelf into view (expanded) after files were added.</summary>
    public void Reveal()
    {
        if (_collapsed)
        {
            SetCollapsed(false);
        }

        ScheduleCollapse(TimeSpan.FromSeconds(2.5));
    }

    private static Button HeaderButton(SymbolRegular icon, string tip, Action click)
    {
        var button = new Button { Icon = new SymbolIcon { Symbol = icon }, Appearance = ControlAppearance.Transparent, ToolTip = tip, Padding = new Thickness(6), Margin = new Thickness(2, 0, 0, 0) };
        button.Click += (_, _) => click();
        return button;
    }

    private static DataTemplate ItemTemplate()
    {
        var root = new FrameworkElementFactory(typeof(DockPanel));
        root.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 3, 2, 3));
        var image = new FrameworkElementFactory(typeof(Image));
        image.SetBinding(Image.SourceProperty, new Binding(nameof(ShelfItem.Thumbnail)));
        image.SetValue(FrameworkElement.WidthProperty, 36.0);
        image.SetValue(FrameworkElement.HeightProperty, 36.0);
        image.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0));
        image.SetValue(Image.StretchProperty, Stretch.Uniform);
        root.AppendChild(image);
        var texts = new FrameworkElementFactory(typeof(StackPanel));
        texts.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(ShelfItem.Name)));
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new Binding(nameof(ShelfItem.Detail)));
        detail.SetValue(TextBlock.FontSizeProperty, 11.0);
        detail.SetValue(UIElement.OpacityProperty, 0.65);
        texts.AppendChild(name);
        texts.AppendChild(detail);
        root.AppendChild(texts);
        var template = new DataTemplate { VisualTree = root };
        root.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(ShelfItem.Path)));
        return template;
    }

    private void UpdateCounts()
    {
        int n = _shelf.Items.Count;
        _count.Text = n == 0 ? string.Empty : n.ToString(CultureInfo.CurrentCulture);
        _tabCount.Text = n.ToString(CultureInfo.CurrentCulture);
        _empty.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool Moved(MouseEventArgs e)
    {
        var delta = e.GetPosition(this) - _dragStart;
        return Math.Abs(delta.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(delta.Y) > SystemParameters.MinimumVerticalDragDistance;
    }

    private void OnListMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || !Moved(e))
        {
            return;
        }

        var hit = (e.OriginalSource as DependencyObject) is { } d ? ItemsControl.ContainerFromElement(_list, d) as ListBoxItem : null;
        if (hit?.DataContext is not ShelfItem item)
        {
            return;
        }

        var items = _list.SelectedItems.Contains(item) ? _list.SelectedItems.Cast<ShelfItem>().ToList() : [item];
        DragOut(items, _list);
    }

    /// <summary>Hands the files to another app; items moved away by the target leave the shelf.</summary>
    private void DragOut(IReadOnlyList<ShelfItem> items, DependencyObject source)
    {
        if (items.Count == 0)
        {
            return;
        }

        var data = new DataObject();
        var list = new System.Collections.Specialized.StringCollection();
        list.AddRange(items.Select(i => i.Path).ToArray());
        data.SetFileDropList(list);
        data.SetData("Ciranda.Shelf", true);
        _draggingOut = true;
        try
        {
            DragDrop.DoDragDrop(source, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        finally
        {
            _draggingOut = false;
        }

        _shelf.Prune();
        ScheduleCollapse();
    }

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        _collapseTimer.Stop();
        if (_collapsed)
        {
            SetCollapsed(false);
        }

        OnDragOver(sender, e);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !e.Data.GetDataPresent("Ciranda.Shelf") ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent("Ciranda.Shelf") && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            _shelf.Add(paths);
        }

        e.Handled = true;
    }

    private void ScheduleCollapse(TimeSpan? delay = null)
    {
        if (!IsDocked)
        {
            return;
        }

        _collapseTimer.Interval = delay ?? TimeSpan.FromMilliseconds(700);
        _collapseTimer.Stop();
        _collapseTimer.Start();
    }

    private void TogglePin()
    {
        var (x, y) = ScreenInfo.CursorPosition();
        var monitor = ScreenInfo.MonitorAt(x, y);
        if (IsDocked)
        {
            SaveDock("none", null);
            SetCollapsed(false);
            var bounds = PhysicalBounds();
            int offset = (int)(DockSnap * 1.5 * monitor.Scale);
            int left = bounds.Left <= monitor.WorkArea.Left + offset ? monitor.WorkArea.Left + offset : monitor.WorkArea.Right - bounds.Width - offset;
            ScreenInfo.SetBounds(new WindowInteropHelper(this).Handle, left, bounds.Top, bounds.Width, bounds.Height);
        }
        else
        {
            var bounds = PhysicalBounds();
            int center = (bounds.Left + bounds.Right) / 2;
            string edge = center < (monitor.WorkArea.Left + monitor.WorkArea.Right) / 2 ? "left" : "right";
            Dock(edge, monitor, bounds.Top);
        }
    }

    /// <summary>After a window drag: snap to a side when released near it.</summary>
    private void AfterMove()
    {
        var bounds = PhysicalBounds();
        var (x, y) = ScreenInfo.CursorPosition();
        var monitor = ScreenInfo.MonitorAt(x, y);
        int snap = (int)(DockSnap * monitor.Scale);
        if (bounds.Left - monitor.WorkArea.Left < snap)
        {
            Dock("left", monitor, bounds.Top);
        }
        else if (monitor.WorkArea.Right - bounds.Right < snap)
        {
            Dock("right", monitor, bounds.Top);
        }
        else if (IsDocked)
        {
            SaveDock("none", null);
        }

        UpdatePin();
    }

    private void Dock(string edge, MonitorArea monitor, int top)
    {
        double position = (double)(top - monitor.WorkArea.Top) / Math.Max(1, monitor.WorkArea.Height);
        SaveDock(edge, Math.Clamp(position, 0, 0.9));
        ApplyGeometry(monitor);
        UpdatePin();
        ScheduleCollapse();
    }

    private void SaveDock(string edge, double? position) => _settings.Update(s =>
    {
        s.Shelf.DockEdge = edge;
        if (position is { } p)
        {
            s.Shelf.DockPosition = p;
        }
    });

    private void UpdatePin()
    {
        _pin.Icon = new SymbolIcon { Symbol = IsDocked ? SymbolRegular.PinOff24 : SymbolRegular.Pin24 };
        _pin.ToolTip = UiText.Get(IsDocked ? "Shelf_Unpin" : "Shelf_Pin");
    }

    private void SetCollapsed(bool collapsed)
    {
        _collapsed = collapsed;
        _tab.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        ((Border)((Grid)Content).Children[0]).Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        var bounds = PhysicalBounds();
        ApplyGeometry(ScreenInfo.MonitorAt((bounds.Left + bounds.Right) / 2, (bounds.Top + bounds.Bottom) / 2));
    }

    /// <summary>Places the window from the saved dock edge/position (physical pixels avoid mixed-DPI drift).</summary>
    private void ApplyGeometry(MonitorArea monitor)
    {
        var shelf = _settings.Current.Shelf;
        double s = monitor.Scale;
        int width = (int)((_collapsed ? TabWidth : ExpandedWidth) * s);
        int height = (int)(Height * s);
        int top = monitor.WorkArea.Top + (int)(shelf.DockPosition * monitor.WorkArea.Height);
        top = Math.Clamp(top, monitor.WorkArea.Top, monitor.WorkArea.Bottom - height);
        int left = shelf.DockEdge == "left" ? monitor.WorkArea.Left : shelf.DockEdge == "right" ? monitor.WorkArea.Right - width : PhysicalBounds().Left;
        if (!IsDocked)
        {
            top = PhysicalBounds().Top;
        }

        ScreenInfo.SetBounds(new WindowInteropHelper(this).Handle, left, top, width, height);
    }

    private void PlaceInitially()
    {
        var (x, y) = ScreenInfo.CursorPosition();
        var monitor = ScreenInfo.MonitorAt(x, y);
        if (IsDocked)
        {
            ApplyGeometry(monitor);
        }
        else
        {
            double s = monitor.Scale;
            int width = (int)(ExpandedWidth * s), height = (int)(Height * s);
            int left = Math.Clamp(x + 24, monitor.WorkArea.Left, monitor.WorkArea.Right - width);
            int top = Math.Clamp(y - (height / 3), monitor.WorkArea.Top, monitor.WorkArea.Bottom - height);
            ScreenInfo.SetBounds(new WindowInteropHelper(this).Handle, left, top, width, height);
        }

        UpdatePin();
    }

    private PixelRect PhysicalBounds()
    {
        GetWindowRect(new WindowInteropHelper(this).Handle, out var r);
        return new PixelRect(r.Left, r.Top, r.Right, r.Bottom);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
