using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Ciranda.Core.Catalog;
using Ciranda.Core.Engines;
using Ciranda.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Ciranda.Engines;

/// <summary>
/// Finds every engine: bundled (engines/ next to the app, or the repo's engines/ during development) →
/// installed on the system (PATH, registry, COM) → missing. Results are cached until <see cref="Refresh"/>.
/// </summary>
public sealed class EngineLocator : IEngineAvailability
{
    private readonly Func<EngineSettings> _settings;
    private readonly ILogger<EngineLocator> _logger;
    private readonly ConcurrentDictionary<EngineId, EngineStatus> _cache = new();
    private readonly Dictionary<EngineId, Func<EngineStatus>> _probes;

    public EngineLocator(Func<EngineSettings> settings, ILogger<EngineLocator> logger, string? enginesRoot = null)
    {
        _settings = settings;
        _logger = logger;
        EnginesRoot = enginesRoot ?? FindEnginesRoot();
        _probes = new()
        {
            [EngineId.Ffmpeg] = () => LocateExecutable(EngineId.Ffmpeg, _settings().FfmpegPath, Path.Combine("ffmpeg", "ffmpeg.exe"), "ffmpeg.exe",
                extraCheck: p => File.Exists(Path.Combine(Path.GetDirectoryName(p)!, "ffprobe.exe")) ? null : "ffprobe.exe não encontrado ao lado do ffmpeg.exe"),
            [EngineId.Pandoc] = () => LocateExecutable(EngineId.Pandoc, _settings().PandocPath, Path.Combine("pandoc", "pandoc.exe"), "pandoc.exe"),
            [EngineId.Qpdf] = () => LocateExecutable(EngineId.Qpdf, _settings().QpdfPath, Path.Combine("qpdf", "bin", "qpdf.exe"), "qpdf.exe"),
            [EngineId.LibreOffice] = LocateLibreOffice,
            [EngineId.Word] = () => LocateOffice(EngineId.Word, "Word.Application"),
            [EngineId.PowerPoint] = () => LocateOffice(EngineId.PowerPoint, "PowerPoint.Application"),
            [EngineId.Excel] = () => LocateOffice(EngineId.Excel, "Excel.Application"),
            [EngineId.WebView2] = LocateWebView2,
            [EngineId.WindowsOcr] = LocateWindowsOcr,
            [EngineId.FaceDetector] = LocateFaceDetector,
            [EngineId.Tesseract] = LocateTesseract,
            [EngineId.HeifEncoder] = () => ImageCapabilities.ProbeHeifEncoder(),
            [EngineId.AvifEncoder] = () => ImageCapabilities.ProbeAvifEncoder(() => GetStatus(EngineId.Ffmpeg), FfmpegPath),
        };
    }

    /// <summary>Folder that holds bundled engines (may not exist).</summary>
    public string EnginesRoot { get; }

    public string? FfmpegPath => GetStatus(EngineId.Ffmpeg) is { IsAvailable: true, Path: { } p } ? p : null;

    public string? FfprobePath => FfmpegPath is { } f ? Path.Combine(Path.GetDirectoryName(f)!, "ffprobe.exe") : null;

    public string? PandocPath => GetStatus(EngineId.Pandoc) is { IsAvailable: true, Path: { } p } ? p : null;

    public string? QpdfPath => GetStatus(EngineId.Qpdf) is { IsAvailable: true, Path: { } p } ? p : null;

    public string? SofficePath => GetStatus(EngineId.LibreOffice) is { IsAvailable: true, Path: { } p } ? p : null;

    public string? TessdataPath => GetStatus(EngineId.Tesseract) is { IsAvailable: true, Path: { } p } ? p : null;

    /// <summary>Raised after <see cref="Refresh"/> so the UI can rebuild wheels and the Engines page.</summary>
    public event Action? Changed;

    public EngineStatus GetStatus(EngineId id)
    {
        if (id.IsBuiltIn())
        {
            return new EngineStatus(id, EngineState.BuiltIn, Version: BuiltInVersion(id));
        }

        return _cache.GetOrAdd(id, Probe);
    }

    public bool IsAvailable(EngineId id) => GetStatus(id).IsAvailable;

    public IReadOnlyList<EngineStatus> All() => Enum.GetValues<EngineId>().Select(GetStatus).ToList();

    /// <summary>Clears the cache (after the user installs LibreOffice or changes a path) and re-probes in the background.</summary>
    public void Refresh()
    {
        _cache.Clear();
        _ = Task.Run(() =>
        {
            foreach (var id in _probes.Keys)
            {
                GetStatus(id);
            }

            Changed?.Invoke();
        });
    }

    /// <summary>Probes every engine once, off the UI thread (called at startup).</summary>
    public Task WarmUpAsync() => Task.Run(() =>
    {
        foreach (var id in _probes.Keys)
        {
            var s = GetStatus(id);
            _logger.LogInformation("Engine {Engine}: {State} {Path} {Version} {Detail}", id, s.State, s.Path, s.Version, s.Detail);
        }
    });

    private EngineStatus Probe(EngineId id)
    {
        try
        {
            return _probes.TryGetValue(id, out var probe) ? probe() : new EngineStatus(id, EngineState.Missing);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Probe for {Engine} failed", id);
            return new EngineStatus(id, EngineState.Unsupported, Detail: ex.Message);
        }
    }

    private EngineStatus LocateExecutable(EngineId id, string? overridePath, string bundledRelative, string exeName, Func<string, string?>? extraCheck = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            if (File.Exists(overridePath))
            {
                string? problem = extraCheck?.Invoke(overridePath);
                return problem is null
                    ? new EngineStatus(id, EngineState.System, overridePath, FileVersion(overridePath))
                    : new EngineStatus(id, EngineState.Unsupported, overridePath, Detail: problem);
            }

            _logger.LogWarning("Configured path for {Engine} does not exist: {Path}", id, overridePath);
        }

        string bundled = Path.Combine(EnginesRoot, bundledRelative);
        if (File.Exists(bundled))
        {
            string? problem = extraCheck?.Invoke(bundled);
            if (problem is null)
            {
                return new EngineStatus(id, EngineState.Bundled, bundled, StampVersion(bundled) ?? FileVersion(bundled));
            }
        }

        if (FindOnPath(exeName) is { } onPath && extraCheck?.Invoke(onPath) is null)
        {
            return new EngineStatus(id, EngineState.System, onPath, FileVersion(onPath));
        }

        return new EngineStatus(id, EngineState.Missing);
    }

    private EngineStatus LocateLibreOffice()
    {
        string? configured = _settings().LibreOfficePath;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return new EngineStatus(EngineId.LibreOffice, EngineState.System, configured, FileVersion(configured));
        }

        var candidates = new List<string>();
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(@"SOFTWARE\LibreOffice\UNO\InstallPath");
                if (key?.GetValue(null) is string dir)
                {
                    candidates.Add(Path.Combine(dir, "soffice.exe"));
                }
            }
        }

        foreach (var pf in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            candidates.Add(Path.Combine(Environment.GetFolderPath(pf), "LibreOffice", "program", "soffice.exe"));
        }

        if (FindOnPath("soffice.exe") is { } onPath)
        {
            candidates.Add(onPath);
        }

        var found = candidates.FirstOrDefault(File.Exists);
        return found is null
            ? new EngineStatus(EngineId.LibreOffice, EngineState.Missing)
            : new EngineStatus(EngineId.LibreOffice, EngineState.System, found, FileVersion(found!));
    }

    private static EngineStatus LocateOffice(EngineId id, string progId)
    {
        using var clsidKey = Registry.ClassesRoot.OpenSubKey($@"{progId}\CLSID");
        if (clsidKey?.GetValue(null) is not string clsid)
        {
            return new EngineStatus(id, EngineState.Missing);
        }

        string? server = null;
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
            using var local = root.OpenSubKey($@"CLSID\{clsid}\LocalServer32");
            if (local?.GetValue(null) is string cmd)
            {
                server = ExtractExePath(cmd);
                if (server is not null && File.Exists(server))
                {
                    break;
                }
            }
        }

        // Click-to-Run registers the server under a virtualised path; trust the ProgID if CurVer exists.
        using var curVer = Registry.ClassesRoot.OpenSubKey($@"{progId}\CurVer");
        string? version = curVer?.GetValue(null) as string;
        if (server is not null && File.Exists(server))
        {
            return new EngineStatus(id, EngineState.System, server, FileVersion(server) ?? version);
        }

        return version is not null
            ? new EngineStatus(id, EngineState.System, null, version)
            : new EngineStatus(id, EngineState.Missing, Detail: "ProgID registrado sem servidor COM");
    }

    private static EngineStatus LocateWebView2()
    {
        try
        {
            string? version = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString();
            return string.IsNullOrEmpty(version)
                ? new EngineStatus(EngineId.WebView2, EngineState.Missing)
                : new EngineStatus(EngineId.WebView2, EngineState.System, Version: version);
        }
        catch (Exception ex) when (ex is Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException or DllNotFoundException)
        {
            return new EngineStatus(EngineId.WebView2, EngineState.Missing, Detail: ex.Message);
        }
    }

    private static EngineStatus LocateWindowsOcr()
    {
        var languages = Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages;
        return languages.Count == 0
            ? new EngineStatus(EngineId.WindowsOcr, EngineState.Missing, Detail: "Nenhum idioma de OCR instalado")
            : new EngineStatus(EngineId.WindowsOcr, EngineState.System, Version: string.Join(", ", languages.Select(l => l.LanguageTag)));
    }

    private static EngineStatus LocateFaceDetector() =>
        Windows.Media.FaceAnalysis.FaceDetector.IsSupported
            ? new EngineStatus(EngineId.FaceDetector, EngineState.System)
            : new EngineStatus(EngineId.FaceDetector, EngineState.Unsupported, Detail: "FaceDetector não é suportado neste dispositivo");

    private EngineStatus LocateTesseract()
    {
        string tessdata = Path.Combine(EnginesRoot, "tessdata");
        bool hasData = Directory.Exists(tessdata) && Directory.EnumerateFiles(tessdata, "*.traineddata").Any();
        return hasData
            ? new EngineStatus(EngineId.Tesseract, EngineState.Bundled, tessdata, StampVersion(Path.Combine(tessdata, "x")))
            : new EngineStatus(EngineId.Tesseract, EngineState.Missing, Detail: "engines/tessdata ausente");
    }

    /// <summary>engines/ next to the executable; during development, the repository's engines/ folder.</summary>
    public static string FindEnginesRoot()
    {
        string baseDir = AppContext.BaseDirectory;
        string nextToApp = Path.Combine(baseDir, "engines");
        if (Directory.Exists(nextToApp))
        {
            return nextToApp;
        }

        for (var dir = new DirectoryInfo(baseDir); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "engines");
            if (File.Exists(Path.Combine(candidate, "engines.json")))
            {
                return candidate;
            }
        }

        return nextToApp;
    }

    internal static string? FindOnPath(string exeName)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim('"'), exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
            }
        }

        return null;
    }

    private static string? ExtractExePath(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : null;
        }

        int exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? command[..(exe + 4)] : command;
    }

    private static string? FileVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return string.IsNullOrWhiteSpace(info.ProductVersion) ? info.FileVersion : info.ProductVersion;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Reads engines/&lt;id&gt;/.stamp written by fetch.ps1.</summary>
    private string? StampVersion(string bundledFile)
    {
        try
        {
            var relative = Path.GetRelativePath(EnginesRoot, bundledFile);
            string id = relative.Split(Path.DirectorySeparatorChar)[0];
            string stamp = Path.Combine(EnginesRoot, id, ".stamp");
            if (!File.Exists(stamp))
            {
                return null;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(stamp));
            return doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static string? BuiltInVersion(EngineId id)
    {
        var type = id switch
        {
            EngineId.Magick => typeof(ImageMagick.MagickImage),
            _ => null,
        };
        return type?.Assembly.GetName().Version?.ToString(3);
    }
}
