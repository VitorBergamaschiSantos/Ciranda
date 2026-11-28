using System.Windows.Interop;
using System.Windows.Threading;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Microsoft.Web.WebView2.Core;

namespace Ciranda.Engines.Documents;

/// <summary>
/// HTML → PDF with the WebView2 runtime that ships with Windows 11 (no LaTeX). A hidden controller lives on its
/// own STA thread with a WPF dispatcher; jobs are serialised. Pages are A4 with backgrounds and no header/footer.
/// </summary>
public sealed class WebViewPdf : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Thread? _thread;
    private Dispatcher? _dispatcher;
    private CoreWebView2Controller? _controller;
    private CoreWebView2Environment? _environment;
    private HwndSource? _host;

    public static string UserDataFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ciranda", "WebView2");

    public async Task PrintAsync(string htmlFile, string outputPdf, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var dispatcher = EnsureThread();
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = ct.Register(() => completion.TrySetCanceled(ct));
            await dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await EnsureControllerAsync().ConfigureAwait(true);
                    var webView = _controller!.CoreWebView2;
                    var navigated = new TaskCompletionSource<bool>();
                    void OnCompleted(object? s, CoreWebView2NavigationCompletedEventArgs e) => navigated.TrySetResult(e.IsSuccess);
                    webView.NavigationCompleted += OnCompleted;
                    try
                    {
                        webView.Navigate(new Uri(htmlFile).AbsoluteUri);
                        var finished = await Task.WhenAny(navigated.Task, Task.Delay(TimeSpan.FromMinutes(2))).ConfigureAwait(true);
                        if (finished != navigated.Task || !navigated.Task.Result)
                        {
                            throw new CirandaException(L.Format("Error_Engine", "WebView2", Path.GetFileName(htmlFile)), "Navigation failed or timed out.");
                        }

                        // Let web fonts and images settle before printing.
                        await webView.ExecuteScriptAsync("document.fonts ? document.fonts.ready.then(() => 1) : 1").ConfigureAwait(true);
                        var settings = _environment!.CreatePrintSettings();
                        settings.Orientation = CoreWebView2PrintOrientation.Portrait;
                        settings.PageWidth = 8.27;
                        settings.PageHeight = 11.69;
                        settings.MarginTop = settings.MarginBottom = 0.6;
                        settings.MarginLeft = settings.MarginRight = 0.6;
                        settings.ShouldPrintBackgrounds = true;
                        settings.ShouldPrintHeaderAndFooter = false;
                        bool ok = await webView.PrintToPdfAsync(outputPdf, settings).ConfigureAwait(true);
                        if (!ok || !File.Exists(outputPdf))
                        {
                            throw new CirandaException(L.Format("Error_Engine", "WebView2", Path.GetFileName(htmlFile)), "PrintToPdfAsync returned false.");
                        }

                        completion.TrySetResult();
                    }
                    finally
                    {
                        webView.NavigationCompleted -= OnCompleted;
                    }
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            }).Task.ConfigureAwait(false);
            await completion.Task.ConfigureAwait(false);
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            throw new CirandaException(L.Format("Error_EngineMissing", "WebView2"), ex.Message, inner: ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private Dispatcher EnsureThread()
    {
        if (_dispatcher is not null)
        {
            return _dispatcher;
        }

        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        { IsBackground = true, Name = "Ciranda.WebView2" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
        return _dispatcher!;
    }

    private async Task EnsureControllerAsync()
    {
        if (_controller is not null)
        {
            return;
        }

        Directory.CreateDirectory(UserDataFolder);
        _environment = await CoreWebView2Environment.CreateAsync(null, UserDataFolder).ConfigureAwait(true);
        _host = new HwndSource(new HwndSourceParameters("Ciranda.WebView2Host") { Width = 1240, Height = 1754, WindowStyle = unchecked((int)0x80000000) /* WS_POPUP */ });
        _controller = await _environment.CreateCoreWebView2ControllerAsync(_host.Handle).ConfigureAwait(true);
        _controller.IsVisible = false;
        _controller.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
        _controller.CoreWebView2.Settings.IsStatusBarEnabled = false;
    }

    public void Dispose()
    {
        _dispatcher?.Invoke(() =>
        {
            _controller?.Close();
            _host?.Dispose();
        });
        _dispatcher?.InvokeShutdown();
        _gate.Dispose();
    }
}
