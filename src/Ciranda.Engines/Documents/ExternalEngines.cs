using System.Diagnostics;
using System.Runtime.InteropServices;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Engines.Processes;

namespace Ciranda.Engines.Documents;

/// <summary>Pandoc runner (bundled in engines/pandoc).</summary>
public sealed class Pandoc
{
    private readonly EngineLocator _locator;

    public Pandoc(EngineLocator locator) => _locator = locator;

    public static string Reader(string formatId) => formatId switch
    {
        "docx" => "docx",
        "odt" => "odt",
        "rtf" or "rtfd" => "rtf",
        "md" => "markdown",
        "html" => "html",
        "epub" => "epub",
        _ => throw new NotSupportedException($"Pandoc cannot read '{formatId}'."),
    };

    public static string Writer(string formatId) => formatId switch
    {
        "docx" => "docx",
        "odt" => "odt",
        "html" => "html5",
        "md" => "gfm",
        "txt" => "plain",
        "epub" => "epub3",
        _ => throw new NotSupportedException($"Pandoc cannot write '{formatId}'."),
    };

    /// <summary>Converts <paramref name="input"/> to <paramref name="output"/> inside a work folder.</summary>
    public async Task ConvertAsync(string input, string from, string output, string to, string? resourcePath, string? title, CancellationToken ct, params string[] extra)
    {
        string pandoc = _locator.PandocPath ?? throw new CirandaException(L.Format("Error_EngineMissing", "Pandoc"));
        var args = new List<string> { input, "-f", Reader(from), "-t", Writer(to), "-o", output, "--wrap=none" };
        if (to is "html" or "epub")
        {
            args.Add("--standalone");
        }

        if (to == "html")
        {
            args.Add("--embed-resources");
        }

        if (resourcePath is not null)
        {
            args.Add($"--resource-path={resourcePath}");
        }

        if (title is not null)
        {
            args.Add($"--metadata=pagetitle:{title}");
            if (from is "md" && to is "epub")
            {
                args.Add($"--metadata=title:{title}");
            }
        }

        args.AddRange(extra);
        var result = await ProcessRunner.RunAsync(pandoc, args, new ProcessRunOptions
        {
            EngineName = "Pandoc",
            Timeout = TimeSpan.FromMinutes(5),
            WorkingDirectory = Path.GetDirectoryName(output),
        }, ct).ConfigureAwait(false);
        if (result.ExitCode != 0 || !File.Exists(output))
        {
            throw new CirandaException(L.Format("Error_Engine", "Pandoc", Path.GetFileName(input)), $"pandoc {string.Join(' ', args)}\n{result.StderrTail}");
        }
    }
}

/// <summary>LibreOffice headless conversions with a private profile per run (so several can run at once).</summary>
public sealed class LibreOffice
{
    private readonly EngineLocator _locator;

    public LibreOffice(EngineLocator locator) => _locator = locator;

    public static string Filter(string target) => target switch
    {
        "docx" => "docx:MS Word 2007 XML",
        "odt" => "odt",
        "pdf" => "pdf",
        "txt" => "txt:Text (encoded):UTF8",
        "html" => "html:XHTML Writer File:UTF8",
        "xlsx" => "xlsx:Calc MS Excel 2007 XML",
        "ods" => "ods",
        "csv" => "csv:Text - txt - csv (StarCalc):44,34,76,1",
        _ => throw new NotSupportedException($"LibreOffice target '{target}'."),
    };

    /// <summary>Runs soffice --convert-to and returns the produced file (in <paramref name="outDir"/>).</summary>
    public async Task<string> ConvertAsync(string input, string target, string outDir, CancellationToken ct)
    {
        string soffice = _locator.SofficePath ?? throw new CirandaException(L.Format("Error_EngineMissing", "LibreOffice"));
        string profile = Path.Combine(Path.GetTempPath(), "ciranda", "lo-" + Guid.NewGuid().ToString("N")[..8]);
        var args = new List<string>
        {
            "--headless", "--invisible", "--nologo", "--norestore", "--nolockcheck", "--nodefault",
            $"-env:UserInstallation={new Uri(profile).AbsoluteUri}",
            "--convert-to", Filter(target), "--outdir", outDir, input,
        };
        try
        {
            var result = await ProcessRunner.RunAsync(soffice, args, new ProcessRunOptions { EngineName = "LibreOffice", Timeout = TimeSpan.FromMinutes(5) }, ct).ConfigureAwait(false);
            string extension = target == "txt" ? "txt" : target;
            string produced = Path.Combine(outDir, Path.GetFileNameWithoutExtension(input) + "." + extension);
            if (result.ExitCode != 0 || !File.Exists(produced))
            {
                throw new CirandaException(L.Format("Error_Engine", "LibreOffice", Path.GetFileName(input)), $"soffice {string.Join(' ', args)}\n{result.Stdout}\n{result.StderrTail}");
            }

            return produced;
        }
        finally
        {
            try
            {
                Directory.Delete(profile, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}

/// <summary>
/// Microsoft Office through late-bound COM on a dedicated STA thread. Each job starts its own instance and
/// quits it; if Office hangs past the timeout, the WINWORD/POWERPNT/EXCEL processes started for the job are
/// killed (COM servers are not children of Ciranda, so the Job Object cannot catch them). Macros are disabled
/// and alerts suppressed so nothing can block on a dialog.
/// </summary>
public sealed class Office
{
    /// <summary>One job at a time per Office application (Word, PowerPoint and Excel can run side by side).</summary>
    private static readonly Dictionary<App, SemaphoreSlim> Gates = new() { [App.Word] = new(1, 1), [App.PowerPoint] = new(1, 1), [App.Excel] = new(1, 1) };

    public enum App
    {
        Word,
        PowerPoint,
        Excel,
    }

    /// <summary>2 minutes plus 1 per 5 MB (capped at 15): small files that take longer have a hung instance.</summary>
    public static TimeSpan TimeoutFor(string input)
    {
        double megabytes = File.Exists(input) ? new FileInfo(input).Length / (1024.0 * 1024) : 0;
        return TimeSpan.FromSeconds(Math.Min(900, 120 + (megabytes / 5 * 60)));
    }

    /// <summary>
    /// Runs <paramref name="work"/> against a fresh instance. An instance that stops responding is killed and the
    /// work is retried once with a new one (a wedged Office instance is rare but does not recover on its own).
    /// </summary>
    public async Task RunAsync(App app, Action<dynamic> work, TimeSpan timeout, string inputForErrors, CancellationToken ct)
    {
        try
        {
            await RunOnceAsync(app, work, timeout, inputForErrors, ct).ConfigureAwait(false);
        }
        catch (OfficeTimeoutException)
        {
            try
            {
                await RunOnceAsync(app, work, timeout, inputForErrors, ct).ConfigureAwait(false);
            }
            catch (OfficeTimeoutException ex)
            {
                throw new CirandaException(L.Format("Error_Timeout", $"Microsoft {app}"), ex.Message, inputForErrors, ex);
            }
        }
    }

    private sealed class OfficeTimeoutException(string message) : Exception(message);

    private async Task RunOnceAsync(App app, Action<dynamic> work, TimeSpan timeout, string inputForErrors, CancellationToken ct)
    {
        var gate = Gates[app];
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string processName = app switch { App.Word => "WINWORD", App.PowerPoint => "POWERPNT", _ => "EXCEL" };
            string progId = $"{app}.Application";
            var before = Process.GetProcessesByName(processName).Select(p => p.Id).ToHashSet();
            Exception? failure = null;
            int instancePid = 0;
            var thread = new Thread(() =>
            {
                dynamic? instance = null;
                ComMessageFilter.Register();
                try
                {
                    var type = Type.GetTypeFromProgID(progId) ?? throw new CirandaException(L.Format("Error_EngineMissing", $"Microsoft {app}"));
                    instance = Activator.CreateInstance(type)!;
                    instancePid = InstanceProcessId(app, instance, processName, before);
                    Configure(app, instance);
                    work(instance);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    if (instance is not null)
                    {
                        try
                        {
                            if (app == App.Word)
                            {
                                instance.Quit(SaveChanges: 0);
                            }
                            else
                            {
                                instance.Quit();
                            }
                        }
                        catch (Exception ex) when (ex is COMException or InvalidComObjectException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                        {
                        }

                        Marshal.FinalReleaseComObject(instance);
                    }

                    ComMessageFilter.Revoke();
                }
            })
            { IsBackground = true, Name = $"Ciranda.{app}" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            var finished = await Task.Run(() => thread.Join(timeout), CancellationToken.None).ConfigureAwait(false);
            bool cancelled = ct.IsCancellationRequested;
            if (!finished || cancelled)
            {
                KillInstance(instancePid, processName, before);
                ct.ThrowIfCancellationRequested();
                throw new OfficeTimeoutException($"Microsoft {app} did not finish within {timeout.TotalSeconds:0} s.");
            }

            // Quit is asynchronous for PowerPoint/Excel. An instance that lingers could be reused by the next
            // CoCreateInstance while it shuts down (and hang it), so it is ended if it does not exit on its own.
            if (!await WaitForExitAsync(instancePid, processName, before).ConfigureAwait(false))
            {
                KillInstance(instancePid, processName, before);
            }

            if (failure is not null)
            {
                if (failure is CirandaException)
                {
                    throw failure;
                }

                string message = failure.Message;
                bool password = message.Contains("password", StringComparison.OrdinalIgnoreCase) || message.Contains("senha", StringComparison.OrdinalIgnoreCase);
                throw new CirandaException(
                    password ? L.Format("Error_Password", Path.GetFileName(inputForErrors)) : L.Format("Error_Engine", $"Microsoft {app}", Path.GetFileName(inputForErrors)),
                    failure.ToString(), inputForErrors, failure);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// The process behind the automation instance: from its main window handle (Excel, PowerPoint), else the
    /// hidden process of that application started since the job began (Word). 0 when unknown.
    /// </summary>
    private static int InstanceProcessId(App app, dynamic instance, string processName, HashSet<int> before)
    {
        try
        {
            long hwnd = app switch
            {
                App.Excel => (long)instance.Hwnd,
                App.PowerPoint => (long)instance.HWND,
                _ => 0,
            };
            if (hwnd != 0 && GetWindowThreadProcessId((IntPtr)hwnd, out uint pid) != 0 && pid != 0)
            {
                return (int)pid;
            }
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException or MissingMemberException)
        {
            // PowerPoint has no HWND while hidden; fall back to the process scan.
        }

        return NewHiddenProcesses(processName, before).Select(p => p.Id).FirstOrDefault();
    }

    /// <summary>Processes of the application started during the job that show no window (automation instances, never the user's).</summary>
    private static List<Process> NewHiddenProcesses(string processName, HashSet<int> before) =>
        Process.GetProcessesByName(processName).Where(p => !before.Contains(p.Id) && p.MainWindowHandle == IntPtr.Zero).ToList();

    private static void KillInstance(int pid, string processName, HashSet<int> before)
    {
        var targets = NewHiddenProcesses(processName, before);
        if (pid != 0)
        {
            try
            {
                targets.Add(Process.GetProcessById(pid));
            }
            catch (ArgumentException)
            {
                // Already gone.
            }
        }

        foreach (var p in targets.DistinctBy(p => p.Id))
        {
            try
            {
                p.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    private static void Configure(App app, dynamic instance)
    {
        try
        {
            instance.AutomationSecurity = 3; // msoAutomationSecurityForceDisable: never run macros
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
        }

        if (app == App.Word)
        {
            instance.Visible = false;
            instance.DisplayAlerts = 0;
            instance.Options.ConfirmConversions = false;
        }
        else if (app == App.Excel)
        {
            instance.Visible = false;
            instance.DisplayAlerts = false;
            instance.ScreenUpdating = false;
            instance.AskToUpdateLinks = false;
        }
        else
        {
            instance.DisplayAlerts = 1; // ppAlertsNone
        }
    }

    /// <summary>True when the job's instance has exited (within 15 s).</summary>
    private static async Task<bool> WaitForExitAsync(int pid, string processName, HashSet<int> before)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            bool alive = pid != 0 ? IsRunning(pid) : NewHiddenProcesses(processName, before).Count > 0;
            if (!alive)
            {
                return true;
            }

            await Task.Delay(100).ConfigureAwait(false);
        }

        return false;
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    // ------------------------------------------------------------ Word
    public Task WordSaveAsAsync(string input, string output, string target, CancellationToken ct) => RunAsync(App.Word, word =>
    {
        dynamic doc = word.Documents.Open(FileName: input, ConfirmConversions: false, ReadOnly: true, AddToRecentFiles: false,
            PasswordDocument: "ciranda-no-password", Visible: false, NoEncodingDialog: true);
        try
        {
            switch (target)
            {
                case "pdf":
                    doc.ExportAsFixedFormat(OutputFileName: output, ExportFormat: 17, OpenAfterExport: false, OptimizeFor: 0, IncludeDocProps: true, CreateBookmarks: 1);
                    break;
                case "txt":
                    doc.SaveAs2(FileName: output, FileFormat: 7, AddToRecentFiles: false, Encoding: 65001);
                    break;
                default:
                    if (target == "html")
                    {
                        doc.WebOptions.Encoding = 65001; // UTF-8
                    }

                    int format = target switch { "docx" => 16, "odt" => 23, "html" => 10, "rtf" => 6, _ => throw new NotSupportedException(target) };
                    doc.SaveAs2(FileName: output, FileFormat: format, AddToRecentFiles: false);
                    break;
            }
        }
        finally
        {
            doc.Close(SaveChanges: 0);
            Marshal.FinalReleaseComObject(doc);
        }
    }, TimeoutFor(input), input, ct);

    // ------------------------------------------------------------ PowerPoint
    public Task PowerPointToPdfAsync(string input, string output, CancellationToken ct) => RunAsync(App.PowerPoint, ppt =>
    {
        dynamic pres = ppt.Presentations.Open(FileName: input, ReadOnly: -1, Untitled: 0, WithWindow: 0);
        try
        {
            pres.SaveAs(output, 32); // ppSaveAsPDF
        }
        finally
        {
            pres.Close();
            Marshal.FinalReleaseComObject(pres);
        }
    }, TimeoutFor(input), input, ct);

    /// <summary>Exports every slide as an image at 1920 px wide; returns the files in order.</summary>
    public async Task<IReadOnlyList<string>> PowerPointToImagesAsync(string input, string folder, string format, CancellationToken ct)
    {
        var files = new List<string>();
        await RunAsync(App.PowerPoint, ppt =>
        {
            dynamic pres = ppt.Presentations.Open(FileName: input, ReadOnly: -1, Untitled: 0, WithWindow: 0);
            try
            {
                double w = pres.PageSetup.SlideWidth;
                double h = pres.PageSetup.SlideHeight;
                int width = 1920;
                int height = (int)Math.Round(width * h / w);
                int count = pres.Slides.Count;
                for (int i = 1; i <= count; i++)
                {
                    string file = Path.Combine(folder, $"slide{i:000}.{(format == "jpg" ? "jpg" : "png")}");
                    pres.Slides[i].Export(file, format == "jpg" ? "JPG" : "PNG", width, height);
                    files.Add(file);
                }
            }
            finally
            {
                pres.Close();
                Marshal.FinalReleaseComObject(pres);
            }
        }, TimeoutFor(input), input, ct).ConfigureAwait(false);
        return files;
    }

    // ------------------------------------------------------------ Excel
    public Task ExcelSaveAsAsync(string input, string output, string target, CancellationToken ct) => RunAsync(App.Excel, excel =>
    {
        dynamic book = excel.Workbooks.Open(Filename: input, UpdateLinks: 0, ReadOnly: true, Password: "ciranda-no-password", IgnoreReadOnlyRecommended: true, Notify: false, AddToMru: false);
        try
        {
            if (target == "pdf")
            {
                book.ExportAsFixedFormat(Type: 0, Filename: output, Quality: 0, IncludeDocProperties: true, IgnorePrintAreas: false, OpenAfterPublish: false);
            }
            else
            {
                int format = target switch { "xlsx" => 51, "ods" => 60, _ => throw new NotSupportedException(target) };
                book.SaveAs(Filename: output, FileFormat: format);
            }
        }
        finally
        {
            book.Close(SaveChanges: false);
            Marshal.FinalReleaseComObject(book);
        }
    }, TimeoutFor(input), input, ct);
}

/// <summary>
/// OLE message filter for the Office STA threads: when Office answers "busy" (RPC_E_CALL_REJECTED /
/// SERVERCALL_RETRYLATER, typical while it starts or saves), the call is retried every 150 ms for up to four minutes
/// instead of failing.
/// </summary>
[ComVisible(true)]
internal sealed class ComMessageFilter : ComMessageFilter.IOleMessageFilter
{
    private const int ServerCallIsHandled = 0;
    private const int ServerCallRetryLater = 2;
    private const int PendingMsgWaitDefProcess = 2;

    [ComImport]
    [Guid("00000016-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IOleMessageFilter
    {
        [PreserveSig]
        int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo);

        [PreserveSig]
        int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType);

        [PreserveSig]
        int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType);
    }

    public static void Register() => CoRegisterMessageFilter(new ComMessageFilter(), out _);

    public static void Revoke() => CoRegisterMessageFilter(null, out _);

    int IOleMessageFilter.HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo) => ServerCallIsHandled;

    int IOleMessageFilter.RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType) =>
        dwRejectType == ServerCallRetryLater && dwTickCount < 240_000 ? 150 : -1;

    int IOleMessageFilter.MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType) => PendingMsgWaitDefProcess;

    [DllImport("ole32.dll")]
    private static extern int CoRegisterMessageFilter(IOleMessageFilter? newFilter, out IOleMessageFilter? oldFilter);
}
