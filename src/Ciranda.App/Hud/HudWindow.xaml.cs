using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Ciranda.App.Localization;
using Ciranda.Interop.Display;

namespace Ciranda.App.Hud;

/// <summary>Static texts for XAML bindings.</summary>
public static class HudText
{
    public static string Cancel => UiText.Get("Hud_Cancel");

    public static string ShowInExplorer => UiText.Get("Hud_ShowInExplorer");

    public static string CopyDetails => UiText.Get("Error_CopyDetails");

    public static string Close => UiText.Get("Common_Close");
}

/// <summary>The floating progress pill in the bottom-right corner. Never steals focus.</summary>
public partial class HudWindow
{
    public HudWindow()
    {
        InitializeComponent();
        Rows.ItemsSource = Items;
        SourceInitialized += (_, _) => ScreenInfo.MakeOverlay(new WindowInteropHelper(this).Handle, clickThrough: false);
        SizeChanged += (_, _) => Reposition();
        // Re-fit the height when rows come and go (SizeToContent is dropped after a manual move).
        Items.CollectionChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            SizeToContent = SizeToContent.Height;
            UpdateLayout();
            Reposition();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public ObservableCollection<JobRowViewModel> Items { get; } = [];

    /// <summary>Bottom-right of the work area of the monitor under the cursor.</summary>
    public void Reposition()
    {
        var (x, y) = ScreenInfo.CursorPosition();
        var monitor = ScreenInfo.MonitorAt(x, y);
        double scale = monitor.Scale;
        double width = ActualWidth > 0 ? ActualWidth : Width;
        double height = ActualHeight > 0 ? ActualHeight : 80;
        Left = (monitor.WorkArea.Right / scale) - width - 16;
        Top = (monitor.WorkArea.Bottom / scale) - height - 16;
    }

    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<System.Windows.Controls.Primitives.ButtonBase>(d) is not null)
        {
            return; // a button inside the row handled it
        }

        if (sender is FrameworkElement { DataContext: JobRowViewModel row } && row.OpenCommand.CanExecute(null))
        {
            row.OpenCommand.Execute(null);
        }
    }

    private static T? FindParent<T>(DependencyObject child)
        where T : DependencyObject
    {
        for (var current = child; current is not null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }
}
