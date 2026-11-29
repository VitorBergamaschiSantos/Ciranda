using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Ciranda.App.Localization;
using H.NotifyIcon;

namespace Ciranda.App.Tray;

/// <summary>A menu entry contributed by a feature (Open file, Pause, Shelf, Settings...).</summary>
public sealed record TrayMenuItem(string Text, Action OnClick, bool IsCheckable = false, Func<bool>? IsChecked = null);

/// <summary>The notification-area icon and its context menu.</summary>
public sealed class TrayIconService : IDisposable
{
    private TaskbarIcon? _icon;
    private readonly List<TrayMenuItem> _items = [];

    public event Action? ExitRequested;

    public event Action? IconClicked;

    public void Add(TrayMenuItem item) => _items.Add(item);

    public void Show()
    {
        var menu = new ContextMenu();
        foreach (var item in _items)
        {
            var mi = new MenuItem { Header = item.Text, IsCheckable = item.IsCheckable };
            if (item.IsCheckable && item.IsChecked is { } isChecked)
            {
                menu.Opened += (_, _) => mi.IsChecked = isChecked();
            }

            mi.Click += (_, _) => item.OnClick();
            menu.Items.Add(mi);
        }

        if (_items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        var exit = new MenuItem { Header = UiText.Get("Tray_Exit") };
        exit.Click += (_, _) => ExitRequested?.Invoke();
        menu.Items.Add(exit);

        _icon = new TaskbarIcon
        {
            ToolTipText = UiText.Get("Tray_Tooltip"),
            IconSource = new BitmapImage(new Uri("pack://application:,,,/Ciranda;component/Assets/ciranda.ico")),
            ContextMenu = menu,
            MenuActivation = H.NotifyIcon.Core.PopupActivationMode.RightClick,
        };
        _icon.TrayLeftMouseUp += (_, _) => IconClicked?.Invoke();
        _icon.ForceCreate(enablesEfficiencyMode: false);
    }

    public void SetTooltip(string text)
    {
        if (_icon is not null)
        {
            _icon.ToolTipText = text;
        }
    }

    public void Dispose()
    {
        _icon?.Dispose();
        _icon = null;
    }
}
