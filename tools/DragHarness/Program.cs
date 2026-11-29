using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DragHarness;

/// <summary>
/// Drives Ciranda end to end with a real OLE drag: the harness window is the drag source, SendInput taps the
/// wheel keys and moves the cursor at known angles, and Ciranda's automation pipe tells us what happened.
/// Usage: DragHarness [--ciranda path\to\Ciranda.exe] [--only scenario]
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var harness = new Harness(args);
        int exit = 1;
        app.Startup += async (_, _) =>
        {
            exit = await harness.RunAsync();
            app.Shutdown(exit);
        };
        app.Run();
        return exit;
    }
}

internal sealed record ScenarioResult(string Name, bool Passed, string Detail, long ElapsedMs);

internal sealed class Harness
{
    private readonly string[] _args;
    private readonly BlockingCollection<JsonElement> _events = new();
    private readonly List<JsonElement> _seen = [];
    private HarnessWindow _window = null!;
    private string _workDir = null!;

    public Harness(string[] args) => _args = args;

    public async Task<int> RunAsync()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "ciranda-harness", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(_workDir);
        _window = new HarnessWindow();
        _window.Show();
        await Task.Delay(300);

        // Never leave the machine with the button held down, even if something hangs.
        using var watchdog = new Timer(_ =>
        {
            Native.Mouse(Native.MOUSEEVENTF_LEFTUP);
            Console.WriteLine("FAIL: harness watchdog fired after 150 s");
            Environment.Exit(3);
        }, null, TimeSpan.FromSeconds(150), Timeout.InfiniteTimeSpan);

        // Scenarios run on a pool thread: the UI thread must stay free for the OLE DoDragDrop modal loop.
        return await Task.Run(RunScenariosAsync);
    }

    private async Task<int> RunScenariosAsync()
    {
        if (!await ConnectAsync())
        {
            Console.WriteLine("FAIL: could not connect to Ciranda's automation pipe.");
            return 2;
        }

        var scenarios = new List<(string Name, Func<Task<string>> Run)>
        {
            ("convert-jpg-to-png", ConvertSingle),
            ("dead-zone-cancels", DeadZoneCancels),
            ("switch-wheels", SwitchWheels),
            ("escape-cancels", EscapeCancels),
            ("no-tap-no-wheel", NoTapNoWheel),
            ("multi-file-common-targets", MultiFile),
            ("select-far-outside-radius", FarOutside),
            ("convert-video-to-mp3", VideoToMp3),
            ("ctrl-extract-zip", ExtractZip),
            ("convert-docx-to-pdf", DocxToPdf),
            ("ctrl-compress-pdf-window", CompressPdfWindow),
            ("alt-float-to-shelf", FloatToShelf),
            ("global-hotkey-explorer-selection", GlobalHotkeyExplorer),
            ("open-in-ciranda-command-line", OpenCommandLine),
            ("wheel-transparent-around-disk", WheelTransparentAroundDisk),
            ("second-launch-shows-settings", SecondLaunchSettings),
        };
        string? only = ArgValue("--only");
        var results = new List<ScenarioResult>();
        foreach (var (name, run) in scenarios.Where(s => only is null || s.Name == only))
        {
            var sw = Stopwatch.StartNew();
            string detail;
            bool passed;
            try
            {
                detail = await run();
                passed = true;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                passed = false;
                LeftUp(); // never leave the button down
            }

            results.Add(new ScenarioResult(name, passed, detail, sw.ElapsedMilliseconds));
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")}  {name,-28} {sw.ElapsedMilliseconds,5} ms  {detail}");
            await Task.Delay(400);
        }

        int failed = results.Count(r => !r.Passed);
        Console.WriteLine($"{results.Count - failed}/{results.Count} scenarios passed. Work dir: {_workDir}");
        File.WriteAllText(Path.Combine(_workDir, "results.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
        _window.Dispatcher.Invoke(_window.Close);
        if (_ciranda is { HasExited: false } && !_args.Contains("--keep"))
        {
            _ciranda.Kill();
        }

        return failed == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ scenarios
    private async Task<string> ConvertSingle()
    {
        string jpg = SampleJpeg("foto.jpg", 640, 480);
        string hashBefore = Hash(jpg);
        var wheel = await DragAndTap([jpg], Keys.Shift);
        Expect(wheel.GetProperty("kind").GetString() == "Convert", "wheel kind should be Convert");
        var slices = wheel.GetProperty("slices").EnumerateArray().Select(e => e.GetString()).ToList();
        Expect(slices.FirstOrDefault() == "png", $"first slice should be png, got [{string.Join(",", slices)}]");
        Expect(!slices.Contains("jpg"), "jpg must not be a target of a jpg");
        await MoveToSlice(wheel, "png", 1.0);
        var drop = await ReleaseAndWait("drop");
        Expect(drop.GetProperty("id").GetString() == "png", "dropped slice should be png");
        var job = await WaitFor("job-finished", 15000);
        Expect(job.GetProperty("state").GetString() == "Succeeded", $"job state {job.GetProperty("state")}: {job.GetProperty("error")}");
        string png = Path.Combine(_workDir, "foto.png");
        Expect(File.Exists(png), "foto.png should exist next to foto.jpg");
        var header = new byte[8];
        using (var fs = File.OpenRead(png))
        {
            fs.ReadExactly(header);
        }

        Expect(header[1] == (byte)'P' && header[2] == (byte)'N' && header[3] == (byte)'G', "output is not a PNG");
        Expect(Hash(jpg) == hashBefore, "the original must not change");
        var frame = BitmapDecoder.Create(new Uri(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Expect(frame.PixelWidth == 640 && frame.PixelHeight == 480, "dimensions must be preserved");
        Expect(_window.DragFinished.Wait(3000), "DoDragDrop should return");
        Expect(_window.LastDragResult == DragDropEffects.Copy, $"drag source must see Copy, saw {_window.LastDragResult}");
        return $"foto.png created ({new FileInfo(png).Length} bytes), wheel in {wheel.GetProperty("elapsedMs")} ms";
    }

    private async Task<string> DeadZoneCancels()
    {
        string jpg = SampleJpeg("centro.jpg", 200, 200);
        int before = Directory.GetFiles(_workDir).Length;
        var wheel = await DragAndTap([jpg], Keys.Shift);
        await MoveTo(wheel.GetProperty("centerX").GetInt32() + 3, wheel.GetProperty("centerY").GetInt32() + 2);
        var cancel = await ReleaseAndWait("cancel");
        Expect(cancel.GetProperty("reason").GetString() == "dead-zone", $"reason {cancel.GetProperty("reason")}");
        await Task.Delay(500);
        Expect(Directory.GetFiles(_workDir).Length == before, "no output may be created");
        Expect(_window.DragFinished.Wait(3000), "DoDragDrop should return");
        Expect(_window.LastDragResult == DragDropEffects.None, $"drag source must see None, saw {_window.LastDragResult}");
        return "dropped in the centre: cancelled, nothing written";
    }

    private async Task<string> SwitchWheels()
    {
        string jpg = SampleJpeg("troca.jpg", 200, 200);
        var wheel = await DragAndTap([jpg], Keys.Shift);
        Tap(Keys.Ctrl);
        var tools = await WaitFor("wheel-switched", 1500);
        Expect(tools.GetProperty("kind").GetString() == "Tools", "Ctrl should switch to Tools");
        Expect(tools.GetProperty("slices")[0].GetString() == "compress", "Tools wheel starts with compress");
        Tap(Keys.Alt);
        var actions = await WaitFor("wheel-switched", 1500);
        Expect(actions.GetProperty("kind").GetString() == "Actions", "Alt should switch to Actions");
        await MoveTo(wheel.GetProperty("centerX").GetInt32(), wheel.GetProperty("centerY").GetInt32());
        await ReleaseAndWait("cancel");
        return "Shift → Ctrl → Alt switched wheels";
    }

    private async Task<string> EscapeCancels()
    {
        string jpg = SampleJpeg("esc.jpg", 200, 200);
        var wheel = await DragAndTap([jpg], Keys.Shift);
        await MoveToSlice(wheel, "png", 1.0);
        KeyPress(0x1B);
        var cancel = await WaitFor("cancel", 1500);
        LeftUp();
        await Task.Delay(300);
        Expect(!File.Exists(Path.Combine(_workDir, "esc.png")), "Esc must not convert");
        return $"cancelled ({cancel.GetProperty("reason").GetString()})";
    }

    private async Task<string> NoTapNoWheel()
    {
        string jpg = SampleJpeg("semtoque.jpg", 100, 100);
        _window.FellThrough = false;
        StartDrag([jpg]);
        await Task.Delay(250);
        await MoveTo(_window.DropPoint.X, _window.DropPoint.Y);
        LeftUp();
        await Task.Delay(400);
        Expect(!_seen.Skip(_mark).Any(e => e.GetProperty("event").GetString() is "probe" or "wheel-shown"), "no probe without a tap");
        Expect(_window.FellThrough, "the drop should land on the harness window");
        return "a plain drag is untouched";
    }

    private async Task<string> MultiFile()
    {
        string a = SampleJpeg("a.jpg", 120, 90);
        string b = SamplePng("b.png", 90, 120);
        var wheel = await DragAndTap([a, b], Keys.Shift);
        var slices = wheel.GetProperty("slices").EnumerateArray().Select(e => e.GetString()).ToList();
        Expect(!slices.Contains("jpg") && !slices.Contains("png"), $"common targets only, got [{string.Join(",", slices)}]");
        Expect(slices.Contains("webp"), "webp is common");
        await MoveToSlice(wheel, "webp", 1.0);
        await ReleaseAndWait("drop");
        var job = await WaitFor("job-finished", 15000);
        Expect(job.GetProperty("state").GetString() == "Succeeded", $"job {job.GetProperty("error")}");
        Expect(File.Exists(Path.Combine(_workDir, "a.webp")) && File.Exists(Path.Combine(_workDir, "b.webp")), "a.webp and b.webp");
        return "2 files → webp";
    }

    private async Task<string> FarOutside()
    {
        string jpg = SampleJpeg("longe.jpg", 160, 120);
        var wheel = await DragAndTap([jpg], Keys.Shift);
        var slices = wheel.GetProperty("slices").EnumerateArray().Select(e => e.GetString()).ToList();
        string target = slices[2]!;
        await MoveToSlice(wheel, target, 2.4);
        var drop = await ReleaseAndWait("drop");
        Expect(drop.GetProperty("id").GetString() == target, $"expected {target}, got {drop.GetProperty("id")}");
        var job = await WaitFor("job-finished", 15000);
        Expect(job.GetProperty("state").GetString() == "Succeeded", $"job {job.GetProperty("error")}");
        return $"selected {target} at 2.4× the outer radius";
    }

    private async Task<string> VideoToMp3()
    {
        string video = Fixture("sample.mp4", "clipe.mp4");
        var wheel = await DragAndTap([video], Keys.Shift);
        await MoveToSlice(wheel, "mp3", 1.0);
        await ReleaseAndWait("drop");
        var job = await WaitFor("job-finished", 30000);
        Expect(job.GetProperty("state").GetString() == "Succeeded", $"job {job.GetProperty("error")}");
        string mp3 = Path.Combine(_workDir, "clipe.mp3");
        Expect(File.Exists(mp3) && new FileInfo(mp3).Length > 1000, "clipe.mp3 should exist");
        return $"clipe.mp4 → clipe.mp3 ({new FileInfo(mp3).Length} bytes)";
    }

    private async Task<string> ExtractZip()
    {
        string zip = Fixture("sample.zip", "pacote.zip");
        var wheel = await DragAndTap([zip], Keys.Ctrl);
        Expect(wheel.GetProperty("kind").GetString() == "Tools", "Ctrl opens Tools");
        await MoveToSlice(wheel, "extract", 1.0);
        await ReleaseAndWait("drop");
        var job = await WaitFor("job-finished", 15000);
        Expect(job.GetProperty("state").GetString() == "Succeeded", $"job {job.GetProperty("error")}");
        Expect(File.Exists(Path.Combine(_workDir, "pacote", "leia-me.txt")), "pacote/leia-me.txt should exist");
        return "pacote.zip extracted to pacote\\";
    }

    private async Task<string> DocxToPdf()
    {
        string docx = Fixture("sample.docx", "relatorio.docx");
        var wheel = await DragAndTap([docx], Keys.Shift);
        await MoveToSlice(wheel, "pdf", 1.0);
        await ReleaseAndWait("drop");
        var job = await WaitFor("job-finished", 90000);
        Expect(job.GetProperty("state").GetString() == "Succeeded", $"job {job.GetProperty("error")}");
        string pdf = Path.Combine(_workDir, "relatorio.pdf");
        Expect(File.Exists(pdf) && File.ReadAllBytes(pdf).Take(4).SequenceEqual("%PDF"u8.ToArray()), "relatorio.pdf should be a PDF");
        return $"relatorio.docx → relatorio.pdf ({new FileInfo(pdf).Length} bytes)";
    }

    /// <summary>Ctrl → COMPRIMIR on a PDF opens the tool window; Enter saves and the job runs (retorno de testes #1).</summary>
    private async Task<string> CompressPdfWindow()
    {
        string pdf = Fixture("sample.pdf", "contrato.pdf");
        string hashBefore = Hash(pdf);
        var wheel = await DragAndTap([pdf], Keys.Ctrl);
        Expect(wheel.GetProperty("kind").GetString() == "Tools", "Ctrl opens Tools");
        await MoveToSlice(wheel, "compress", 1.0);
        await ReleaseAndWait("drop");
        var window = await WaitFor("tool-window", 20000);
        Expect(window.GetProperty("tool").GetString() == "compress", "the Compress window should open");
        Expect(window.GetProperty("canSave").GetBoolean(), "Compress PDF can be saved as opened");
        await Task.Delay(500);
        KeyPress(0x0D); // Enter saves
        var job = await WaitFor("job-finished", 60000);
        Expect(job.GetProperty("state").GetString() == "Succeeded", $"job {job.GetProperty("error")}");
        string output = job.GetProperty("outputs")[0].GetString()!;
        Expect(File.Exists(output) && File.ReadAllBytes(output).Take(4).SequenceEqual("%PDF"u8.ToArray()), "the compressed PDF should exist");
        Expect(Hash(pdf) == hashBefore, "the original must not change");
        return $"window opened, Enter saved → {Path.GetFileName(output)}";
    }

    /// <summary>Alt → FLUTUAR puts the file on the shelf (and never moves it).</summary>
    private async Task<string> FloatToShelf()
    {
        string jpg = Fixture("sample.jpg", "lembrete.jpg");
        var wheel = await DragAndTap([jpg], Keys.Alt);
        Expect(wheel.GetProperty("kind").GetString() == "Actions", "Alt opens Actions");
        var slices = wheel.GetProperty("slices").EnumerateArray().Select(e => e.GetString()).ToList();
        Expect(slices.SequenceEqual(["share", "float", "copy", "move", "copy-path", "terminal"]), $"action order: {string.Join(",", slices)}");
        await MoveToSlice(wheel, "float", 1.0);
        await ReleaseAndWait("drop");
        var shelf = await WaitFor("shelf", 10000);
        Expect(shelf.GetProperty("count").GetInt32() >= 1, "the shelf should hold the file");
        Expect(shelf.GetProperty("paths").EnumerateArray().Any(p => string.Equals(p.GetString(), jpg, StringComparison.OrdinalIgnoreCase)), "lembrete.jpg should be on the shelf");
        Expect(File.Exists(jpg), "Flutuar never moves the file");
        return $"shelf holds {shelf.GetProperty("count").GetInt32()} item(s)";
    }

    /// <summary>
    /// Ctrl+Alt+Espaço with a file selected in Explorer opens the focused wheel; → selects the first slice and
    /// Enter converts. A second press and Esc closes it without doing anything.
    /// </summary>
    private async Task<string> GlobalHotkeyExplorer()
    {
        string jpg = Fixture("sample.jpg", "selecao.jpg");
        // "/select," is unreliable on a folder created a moment ago, so open the folder and select the file through
        // the shell view, which is the same state a user's click produces.
        var explorer = Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = $"\"{_workDir}\"", UseShellExecute = true });
        explorer?.Dispose();
        IntPtr window = IntPtr.Zero;
        for (int i = 0; i < 40 && window == IntPtr.Zero; i++)
        {
            await Task.Delay(250);
            window = Native.FindExplorer(Path.GetFileName(_workDir));
        }

        Expect(window != IntPtr.Zero, "the Explorer window should open");
        try
        {
            int seen = 0;
            for (int i = 0; i < 20 && seen != 1; i++)
            {
                await Task.Delay(300);
                seen = SelectInExplorer(Path.GetFileName(_workDir), Path.GetFileName(jpg));
            }

            Expect(seen == 1, $"Explorer should show selecao.jpg selected (harness sees {seen})");
            Native.Foreground(window);
            await Task.Delay(400);
            SendChord(0xA2, 0xA4, 0xA0, 0x7A); // the automation gesture: Ctrl+Alt+Shift+F11
            var hotkey = await WaitFor("global-hotkey", 5000);
            Expect(hotkey.GetProperty("count").GetInt32() == 1, $"the selection should have 1 item, got {hotkey.GetProperty("count")}");
            var wheel = await WaitFor("wheel-shown", 5000);
            Expect(wheel.GetProperty("kind").GetString() == "Convert", "the Convert wheel opens");
            string first = wheel.GetProperty("slices")[0].GetString()!;
            KeyPress(0x27); // →
            var selection = await WaitFor("selection", 3000);
            Expect(selection.GetProperty("id").GetString() == first, $"→ selects the first slice ({first})");
            KeyPress(0x0D); // Enter
            var job = await WaitFor("job-finished", 20000);
            Expect(job.GetProperty("state").GetString() == "Succeeded", $"job {job.GetProperty("error")}");
            string output = job.GetProperty("outputs")[0].GetString()!;
            Expect(File.Exists(output), $"{output} should exist");

            Native.Foreground(window);
            await Task.Delay(300);
            SendChord(0xA2, 0xA4, 0xA0, 0x7A);
            await WaitFor("wheel-shown", 5000);
            KeyPress(0x1B); // Esc
            var cancel = await WaitFor("cancel", 3000);
            Expect(cancel.GetProperty("reason").GetString() == "escape", "Esc closes the focused wheel");
            return $"shortcut → wheel → → Enter → {Path.GetFileName(output)}; Esc closes";
        }
        finally
        {
            Native.Close(window);
        }
    }

    /// <summary>"Abrir na Ciranda": a second launch with --open hands the file to the running instance.</summary>
    private async Task<string> OpenCommandLine()
    {
        string png = Fixture("sample.png", "menu.png");
        string exe = ArgValue("--ciranda") ?? FindCiranda();
        using (var second = Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "--open", png }, UseShellExecute = false }))
        {
            second!.WaitForExit(10000);
            Expect(second.HasExited && second.ExitCode == 0, "the second launch should forward and exit");
        }

        var wheel = await WaitFor("wheel-shown", 5000);
        Expect(wheel.GetProperty("kind").GetString() == "Convert", "the Convert wheel opens for the file");
        KeyPress(0x1B);
        var cancel = await WaitFor("cancel", 3000);
        Expect(cancel.GetProperty("reason").GetString() == "escape", "Esc closes it");
        return "second launch → focused wheel → Esc";
    }

    /// <summary>
    /// Only the wheel is drawn: just outside the disk the wheel window must let the harness window's flat
    /// background show (a theme once painted the whole window, a grey square behind the wheel).
    /// </summary>
    private async Task<string> WheelTransparentAroundDisk()
    {
        string png = Fixture("sample.png", "transparencia.png");
        var at = _window.DropPoint;
        await MoveTo(at.X, at.Y);
        string exe = ArgValue("--ciranda") ?? FindCiranda();
        using (var second = Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "--open", png }, UseShellExecute = false }))
        {
            second!.WaitForExit(10000);
        }

        var wheel = await WaitFor("wheel-shown", 5000);
        await Task.Delay(600); // entry animation
        int cx = wheel.GetProperty("centerX").GetInt32();
        int cy = wheel.GetProperty("centerY").GetInt32();
        // Diagonally beyond the disk and its shadow, but still inside the wheel window.
        int offset = (int)Math.Round(wheel.GetProperty("outerRadius").GetDouble() * 1.3);
        var seen = new List<string>();
        try
        {
            foreach (var (dx, dy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
            {
                var (r, g, b) = Native.ScreenPixel(cx + (dx * offset), cy + (dy * offset));
                seen.Add($"{r:X2}{g:X2}{b:X2}");
                Expect(Math.Abs(r - 0xF4) <= 10 && Math.Abs(g - 0xF5) <= 10 && Math.Abs(b - 0xF7) <= 10,
                    $"at ({dx * offset}, {dy * offset}) from the centre the screen is #{r:X2}{g:X2}{b:X2}, not the harness background #F4F5F7: the wheel window paints outside the wheel");
            }
        }
        finally
        {
            KeyPress(0x1B);
            await WaitFor("cancel", 3000);
        }

        return $"corners around the wheel show the background ({string.Join(" ", seen)})";
    }

    /// <summary>Opening Ciranda again brings the Settings forward.</summary>
    private async Task<string> SecondLaunchSettings()
    {
        string exe = ArgValue("--ciranda") ?? FindCiranda();
        using (var second = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false }))
        {
            second!.WaitForExit(10000);
        }

        var shown = await WaitFor("settings-shown", 8000);
        string title = shown.GetProperty("title").GetString()!;
        await Task.Delay(1500);
        IntPtr window = Native.FindWindowByTitle(title);
        Expect(window != IntPtr.Zero, $"a window titled \"{title}\" should be open");
        Native.Close(window);
        return $"\"{title}\" opened";
    }

    /// <summary>Selects <paramref name="fileName"/> in the Explorer window showing <paramref name="folderName"/>; returns the selection size.</summary>
    private static int SelectInExplorer(string folderName, string fileName)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        foreach (dynamic window in shell.Windows())
        {
            try
            {
                if ((string)window.LocationName != folderName)
                {
                    continue;
                }

                dynamic document = window.Document;
                dynamic item = document.Folder.ParseName(fileName);
                if (item is not null)
                {
                    document.SelectItem(item, 1 | 4 | 8 | 16); // select, deselect others, ensure visible, focus
                }

                return (int)document.SelectedItems().Count;
            }
            catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
            }
        }

        return -1;
    }

    private static void SendChord(params int[] keys)
    {
        foreach (int k in keys)
        {
            Native.Key(k, up: false);
            Thread.Sleep(30);
        }

        foreach (int k in keys.Reverse())
        {
            Native.Key(k, up: true);
            Thread.Sleep(20);
        }
    }

    /// <summary>Copies a generated test fixture (tests/fixtures-out) into the work dir.</summary>
    private string Fixture(string fixture, string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string root = Path.Combine(dir.FullName, "tests", "fixtures-out");
            if (Directory.Exists(root))
            {
                string? source = Directory.GetFiles(root, fixture, SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                Expect(source is not null, $"fixture {fixture} missing: run dotnet test first");
                string target = Path.Combine(_workDir, name);
                File.Copy(source!, target, overwrite: true);
                return target;
            }
        }

        throw new InvalidOperationException("tests/fixtures-out not found: run dotnet test first");
    }

    // ------------------------------------------------------------------ drag mechanics
    private int _mark;
    private Process? _ciranda;

    private async Task<JsonElement> DragAndTap(string[] files, Keys key)
    {
        StartDrag(files);
        await Task.Delay(200);
        Tap(key);
        return await WaitFor("wheel-shown", 1500);
    }

    private void StartDrag(string[] files)
    {
        Drain();
        _mark = _seen.Count;
        _window.PrepareDrag(files);
        var src = _window.SourcePoint;
        Native.SetCursorPos(src.X, src.Y);
        Thread.Sleep(30);
        Native.GetCursorPos(out var actual);
        Native.Mouse(Native.MOUSEEVENTF_LEFTDOWN);
        Thread.Sleep(20);
        Console.WriteLine($"  [harness] source={src.X},{src.Y} cursor={actual.X},{actual.Y} lbutton={(Native.GetAsyncKeyState(1) & 0x8000) != 0}");
        for (int i = 1; i <= 8; i++)
        {
            Native.MoveAbs(src.X + (i * 6), src.Y + (i * 2));
            Thread.Sleep(12);
        }
    }

    private async Task MoveToSlice(JsonElement wheel, string id, double radiusFactor)
    {
        var slices = wheel.GetProperty("slices").EnumerateArray().Select(e => e.GetString()).ToList();
        int index = slices.IndexOf(id);
        Expect(index >= 0, $"slice {id} not on the wheel");
        double angle = (-Math.PI / 2) + (index * 2 * Math.PI / slices.Count);
        double inner = wheel.GetProperty("innerRadius").GetDouble();
        double outer = wheel.GetProperty("outerRadius").GetDouble();
        double r = radiusFactor <= 1 ? (inner + outer) / 2 : outer * radiusFactor;
        int cx = wheel.GetProperty("centerX").GetInt32();
        int cy = wheel.GetProperty("centerY").GetInt32();
        var (area, scale) = _window.Dispatcher.Invoke(() => (SystemParameters.WorkArea, VisualTreeHelper.GetDpi(_window).DpiScaleX));
        int x = (int)Math.Clamp(cx + (r * Math.Cos(angle)), 5, (area.Right * scale) - 5);
        int y = (int)Math.Clamp(cy + (r * Math.Sin(angle)), 5, (area.Bottom * scale) - 5);
        await MoveTo(x, y);
        var selection = await WaitFor("selection", 1500, e => e.GetProperty("id").GetString() == id);
        Expect(selection.GetProperty("index").GetInt32() == index, "selection index");
    }

    private async Task MoveTo(int x, int y)
    {
        Native.GetCursorPos(out var start);
        const int steps = 12;
        for (int i = 1; i <= steps; i++)
        {
            Native.MoveAbs(start.X + ((x - start.X) * i / steps), start.Y + ((y - start.Y) * i / steps));
            await Task.Delay(12);
        }

        await Task.Delay(60);
    }

    private async Task<JsonElement> ReleaseAndWait(string eventName)
    {
        LeftUp();
        return await WaitFor(eventName, 2000);
    }

    private static void LeftUp() => Native.Mouse(Native.MOUSEEVENTF_LEFTUP);

    private enum Keys
    {
        Shift = 0xA0,
        Ctrl = 0xA2,
        Alt = 0xA4,
    }

    private static void Tap(Keys key) => KeyPress((int)key);

    private static void KeyPress(int vk)
    {
        Native.Key(vk, up: false);
        Thread.Sleep(45);
        Native.Key(vk, up: true);
    }

    // ------------------------------------------------------------------ automation pipe
    private async Task<bool> ConnectAsync()
    {
        string pipe = $"Ciranda-Automation-{WindowsIdentity.GetCurrent().User?.Value}";
        string exe = ArgValue("--ciranda") ?? FindCiranda();
        Console.WriteLine($"Starting {exe} --automation");
        // Ctrl+Alt+Space may belong to another app on the test machine: use a free gesture (not saved).
        _ciranda = Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "--automation", "--global-hotkey", "Ctrl+Alt+Shift+F11" }, UseShellExecute = false });
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var client = new NamedPipeClientStream(".", pipe, PipeDirection.In, PipeOptions.CurrentUserOnly);
                await client.ConnectAsync(1000);
                _ = Task.Run(() => ReadEvents(client));
                await Task.Delay(1500); // let Ciranda finish starting (hooks, prewarm)
                return true;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException)
            {
                await Task.Delay(300);
            }
        }

        return false;
    }

    private void ReadEvents(Stream stream)
    {
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            _events.Add(JsonDocument.Parse(line).RootElement.Clone());
        }
    }

    private void Drain()
    {
        while (_events.TryTake(out var e))
        {
            _seen.Add(e);
        }
    }

    private async Task<JsonElement> WaitFor(string name, int timeoutMs, Func<JsonElement, bool>? predicate = null)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            while (_events.TryTake(out var e))
            {
                _seen.Add(e);
                if (e.GetProperty("event").GetString() == name && (predicate is null || predicate(e)))
                {
                    return e;
                }
            }

            await Task.Delay(10);
        }

        var recent = string.Join(" | ", _seen.Skip(_mark).Select(e => e.GetRawText()));
        throw new TimeoutException($"timed out waiting for '{name}'. Events: {recent}");
    }

    // ------------------------------------------------------------------ samples
    private string SampleJpeg(string name, int w, int h) => Sample(name, w, h, new JpegBitmapEncoder { QualityLevel = 92 });

    private string SamplePng(string name, int w, int h) => Sample(name, w, h, new PngBitmapEncoder());

    private string Sample(string name, int w, int h, BitmapEncoder encoder)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Colors.Coral, Colors.SteelBlue, 30), null, new Rect(0, 0, w, h));
            dc.DrawEllipse(Brushes.White, null, new Point(w / 2.0, h / 2.0), w / 5.0, h / 5.0);
        }

        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        string path = Path.Combine(_workDir, name);
        using var fs = File.Create(path);
        encoder.Save(fs);
        return path;
    }

    private static string Hash(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

    private static void Expect(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private string? ArgValue(string name)
    {
        int i = Array.IndexOf(_args, name);
        return i >= 0 && i + 1 < _args.Length ? _args[i + 1] : null;
    }

    private static string FindCiranda()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string app = Path.Combine(dir.FullName, "src", "Ciranda.App", "bin");
            if (Directory.Exists(app))
            {
                return Directory.GetFiles(app, "Ciranda.exe", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).First();
            }
        }

        throw new FileNotFoundException("Ciranda.exe not found; pass --ciranda <path>.");
    }
}

/// <summary>Full-screen harness window: the drag source on the left and a fallback drop target everywhere else.</summary>
internal sealed class HarnessWindow : Window
{
    private readonly Border _source;
    private string[] _files = [];

    public HarnessWindow()
    {
        Title = "Ciranda DragHarness — não mexa no mouse";
        WindowStyle = WindowStyle.SingleBorderWindow;
        Topmost = true;
        AllowDrop = true;
        Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF5, 0xF7));
        var area = SystemParameters.WorkArea;
        Left = area.Left;
        Top = area.Top;
        Width = area.Width;
        Height = area.Height;
        _source = new Border
        {
            Width = 120,
            Height = 120,
            Background = Brushes.SteelBlue,
            CornerRadius = new CornerRadius(16),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(80, 0, 0, 0),
            Child = new TextBlock { Text = "arraste-me", Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        _source.PreviewMouseMove += OnSourceMouseMove;
        _source.PreviewMouseLeftButtonDown += (_, e) => Console.WriteLine($"  [harness] source mouse down at {e.GetPosition(_source)}");
        Content = new Grid { Children = { _source, new TextBlock { Text = "DragHarness: testes automáticos da roda em andamento. Não use o mouse nem o teclado.", Margin = new Thickness(24), FontSize = 18, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false } } };
        Drop += (_, _) => FellThrough = true;
        PreviewMouseDown += (_, e) => Console.WriteLine($"  [harness] window mouse down at {e.GetPosition(this)}");
    }

    public DragDropEffects LastDragResult { get; private set; }

    /// <summary>Set when DoDragDrop returns (the drop result is only final then).</summary>
    public ManualResetEventSlim DragFinished { get; } = new(true);

    public bool FellThrough { get; set; }

    public System.Drawing.Point SourcePoint => Dispatcher.Invoke(() => ToScreen(_source, new Point(60, 60)));

    public System.Drawing.Point DropPoint => Dispatcher.Invoke(() => ToScreen(this, new Point(ActualWidth * 0.7, ActualHeight * 0.5)));

    public void PrepareDrag(string[] files)
    {
        DragFinished.Reset();
        LastDragResult = DragDropEffects.None;
        _files = files;
    }

    private static System.Drawing.Point ToScreen(Visual v, Point p)
    {
        var s = v.PointToScreen(p);
        return new System.Drawing.Point((int)s.X, (int)s.Y);
    }

    private void OnSourceMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _files.Length == 0)
        {
            return;
        }

        var files = _files;
        _files = [];
        var data = new DataObject(DataFormats.FileDrop, files);
        // Explorer-like allowed effects: the target must still answer Copy, never Move.
        Console.WriteLine($"  [harness] DoDragDrop start ({files.Length} file(s))");
        LastDragResult = DragDrop.DoDragDrop(_source, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        Console.WriteLine($"  [harness] DoDragDrop returned {LastDragResult}");
        DragFinished.Set();
    }
}

internal static class Native
{
    public const uint MOUSEEVENTF_MOVE = 0x0001;
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public int type;
        public InputUnion U;
    }

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vk);

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT p);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint n, INPUT[] inputs, int size);

    public static void Mouse(uint flags, int dx = 0, int dy = 0)
    {
        uint sent = SendInput(1, [new INPUT { type = 0, U = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = flags } } }], Marshal.SizeOf<INPUT>());
        if (sent != 1)
        {
            Console.WriteLine($"  [harness] SendInput(mouse {flags:X}) failed: {Marshal.GetLastPInvokeError()} size={Marshal.SizeOf<INPUT>()}");
        }
    }

    /// <summary>Real (hook-visible) absolute move: SetCursorPos alone does not reach low-level mouse hooks.</summary>
    public static void MoveAbs(int x, int y)
    {
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
        int nx = (int)Math.Round((x - vx) * 65535.0 / Math.Max(1, vw - 1));
        int ny = (int)Math.Round((y - vy) * 65535.0 / Math.Max(1, vh - 1));
        Mouse(MOUSEEVENTF_MOVE | 0x8000 | 0x4000, nx, ny);
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int max);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    private static IntPtr Find(Func<string, string, bool> match)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h))
            {
                return true;
            }

            var cls = new System.Text.StringBuilder(256);
            var text = new System.Text.StringBuilder(512);
            GetClassName(h, cls, cls.Capacity);
            GetWindowText(h, text, text.Capacity);
            if (match(cls.ToString(), text.ToString()))
            {
                found = h;
                return false;
            }

            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>The Explorer window showing the folder named <paramref name="folderName"/>.</summary>
    public static IntPtr FindExplorer(string folderName) =>
        Find((cls, title) => cls == "CabinetWClass" && title.StartsWith(folderName, StringComparison.OrdinalIgnoreCase));

    public static IntPtr FindWindowByTitle(string title) => Find((_, t) => t == title);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr dc, int x, int y);

    /// <summary>One pixel of the composed screen (physical coordinates).</summary>
    public static (int R, int G, int B) ScreenPixel(int x, int y)
    {
        IntPtr dc = GetDC(IntPtr.Zero);
        try
        {
            uint c = GetPixel(dc, x, y);
            return ((int)(c & 0xFF), (int)((c >> 8) & 0xFF), (int)((c >> 16) & 0xFF));
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, dc);
        }
    }

    public static void Foreground(IntPtr hwnd) => SetForegroundWindow(hwnd);

    public static void Close(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
        {
            PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
        }
    }

    public static void Key(int vk, bool up) =>
        SendInput(1, [new INPUT { type = 1, U = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, dwFlags = up ? 2u : 0u } } }], Marshal.SizeOf<INPUT>());
}
