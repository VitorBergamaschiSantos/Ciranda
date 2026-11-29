using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Ciranda.App.Localization;
using Ciranda.Core.Jobs;
using Ciranda.Interop.Display;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Ciranda.App.Actions;

/// <summary>
/// "Compartilhar": the Windows share sheet (including Nearby Share) for files and folders, through
/// IDataTransferManagerInterop. The sheet needs an owner window, so a 1×1 transparent window is placed at the
/// cursor (the sheet appears there) and closed once a target was chosen or after a while.
/// </summary>
public static class ShareService
{
    public static async Task ShareAsync(IReadOnlyList<string> paths)
    {
        var items = new List<IStorageItem>();
        foreach (var path in paths)
        {
            string clean = path.TrimEnd('\\');
            try
            {
                items.Add(Directory.Exists(clean)
                    ? await StorageFolder.GetFolderFromPathAsync(clean).AsTask()
                    : await StorageFile.GetFileFromPathAsync(clean).AsTask());
            }
            catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                throw new CirandaException(UiText.Format("Share_CannotOpen", Path.GetFileName(clean)), ex.Message, clean, ex);
            }
        }

        var (x, y) = ScreenInfo.CursorPosition();
        double scale = ScreenInfo.MonitorAt(x, y).Scale;
        var host = new Window
        {
            Width = 1,
            Height = 1,
            Left = x / scale,
            Top = y / scale,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
        };
        host.Show();
        host.Activate();
        var hwnd = new WindowInteropHelper(host).Handle;
        var manager = DataTransferManagerInterop.GetForWindow(hwnd);
        string title = paths.Count == 1 ? Path.GetFileName(paths[0].TrimEnd('\\')) : UiText.Format("Tool_Files", paths.Count);
        manager.DataRequested += (_, args) =>
        {
            var data = args.Request.Data;
            data.Properties.Title = title;
            data.Properties.Description = UiText.Get("Share_Description");
            data.SetStorageItems(items, readOnly: true);
        };

        // Keep the owner alive while the sheet (and the target's read of the files) needs it.
        var closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        closeTimer.Tick += (_, _) =>
        {
            closeTimer.Stop();
            host.Close();
        };
        manager.TargetApplicationChosen += (_, _) => host.Dispatcher.BeginInvoke(() =>
        {
            closeTimer.Interval = TimeSpan.FromSeconds(60);
            closeTimer.Stop();
            closeTimer.Start();
        });
        closeTimer.Start();
        DataTransferManagerInterop.ShowShareUIForWindow(hwnd);
    }
}
