using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Ciranda.App.Localization;
using Serilog;

namespace Ciranda.App.Infrastructure;

/// <summary>
/// Catches everything that escapes: UI-thread exceptions are logged and shown in a friendly dialog without
/// closing the app; unobserved task exceptions are logged; fatal AppDomain exceptions are flushed to the log.
/// </summary>
public static class GlobalExceptionHandler
{
    private static int _dialogOpen;

    public static void Install(Application app)
    {
        app.DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception (terminating={Terminating})", e.IsTerminating);
            Log.CloseAndFlush();
        };
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unhandled UI exception");
        e.Handled = true;
        _ = ShowFriendlyDialogAsync(e.Exception.ToString());
    }

    /// <summary>Shows "Algo deu errado" with Copy details / Open logs. Never stacks more than one dialog.</summary>
    public static async Task ShowFriendlyDialogAsync(string details, string? message = null)
    {
        if (Interlocked.Exchange(ref _dialogOpen, 1) == 1)
        {
            return;
        }

        try
        {
            var box = new Wpf.Ui.Controls.MessageBox
            {
                Title = UiText.Get("Error_Title"),
                Content = message ?? UiText.Get("Error_Unexpected"),
                PrimaryButtonText = UiText.Get("Error_CopyDetails"),
                SecondaryButtonText = UiText.Get("Error_OpenLogs"),
                CloseButtonText = UiText.Get("Common_Close"),
                Topmost = true,
            };
            var result = await box.ShowDialogAsync();
            if (result == Wpf.Ui.Controls.MessageBoxResult.Primary)
            {
                ClipboardHelper.TrySetText(details);
            }
            else if (result == Wpf.Ui.Controls.MessageBoxResult.Secondary)
            {
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { AppPaths.Logs }, UseShellExecute = false });
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not show the error dialog");
        }
        finally
        {
            Interlocked.Exchange(ref _dialogOpen, 0);
        }
    }
}

public static class ClipboardHelper
{
    /// <summary>The clipboard can be briefly locked by another app; retry a few times.</summary>
    public static bool TrySetText(string text)
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);
                return true;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                Thread.Sleep(40);
            }
        }

        Log.Warning("Clipboard was busy; text not copied");
        return false;
    }
}
