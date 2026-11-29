using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Ciranda.App.Infrastructure;
using Ciranda.App.Localization;
using Ciranda.Core.Settings;
using Microsoft.Win32;
using Wpf.Ui.Appearance;

namespace Ciranda.App.Settings;

/// <summary>
/// Per-user Windows integration: start with Windows (HKCU Run), "Abrir na Ciranda" in the Explorer context menu
/// (HKCU\Software\Classes), theme, restart. Registry entries are only written when the user flips the switch in
/// Settings or the installer creates them, so a development build never registers itself by just running.
/// </summary>
public sealed class SystemIntegration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Ciranda";
    private static readonly string[] MenuRoots = [@"Software\Classes\*\shell\Ciranda", @"Software\Classes\Directory\shell\Ciranda"];

    private readonly Func<string> _executable;
    private readonly RegistryKey _root;

    /// <param name="root">HKCU; tests pass a scratch key so nothing reaches the real Run key or context menu.</param>
    public SystemIntegration(Func<string>? executable = null, RegistryKey? root = null)
    {
        _executable = executable ?? (() => AppPaths.ExecutablePath);
        _root = root ?? Registry.CurrentUser;
    }

    public Action? RestartRequested { get; set; }

    public string StartupCommand => $"\"{_executable()}\" --startup";

    public string OpenCommand => $"\"{_executable()}\" --open \"%1\"";

    public bool IsStartupEnabled()
    {
        using var key = _root.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string value && value.Contains(Path.GetFileName(_executable()), StringComparison.OrdinalIgnoreCase);
    }

    public void SetStartup(bool enabled)
    {
        using var key = _root.CreateSubKey(RunKey);
        if (enabled)
        {
            key.SetValue(ValueName, StartupCommand);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    public bool IsContextMenuEnabled()
    {
        using var key = _root.OpenSubKey(MenuRoots[0] + @"\command");
        return key?.GetValue(null) is string command && command.Contains(Path.GetFileName(_executable()), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Classic verb, so on Windows 11 it sits under "Mostrar mais opções" (the compact menu only lists packaged
    /// IExplorerCommand handlers). "Player" makes Explorer pass a multi-selection to one launch where it can.
    /// </summary>
    public void SetContextMenu(bool enabled)
    {
        foreach (var root in MenuRoots)
        {
            if (!enabled)
            {
                _root.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
                continue;
            }

            using var verb = _root.CreateSubKey(root);
            verb.SetValue("MUIVerb", UiText.Get("Shell_OpenInCiranda"));
            verb.SetValue("Icon", $"\"{_executable()}\",0");
            verb.SetValue("MultiSelectModel", "Player");
            using var command = verb.CreateSubKey("command");
            command.SetValue(null, OpenCommand);
        }
    }

    public void Restart() => RestartRequested?.Invoke();

    public static void ApplyTheme(ThemePreference theme)
    {
        switch (theme)
        {
            case ThemePreference.Light:
                ApplicationThemeManager.Apply(ApplicationTheme.Light);
                break;
            case ThemePreference.Dark:
                ApplicationThemeManager.Apply(ApplicationTheme.Dark);
                break;
            default:
                ApplicationThemeManager.ApplySystemTheme();
                break;
        }
    }

    public static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();

    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folder }, UseShellExecute = false })?.Dispose();
    }
}

/// <summary>Reads the items selected in the foreground Explorer window or on the desktop (Shell.Application).</summary>
public static class ExplorerSelection
{
    private const int CsidlDesktop = 0;
    private const int SwcDesktop = 8;
    private const int SwfoNeedDispatch = 1;

    /// <summary>Selected paths in the Explorer window that has the focus (or on the desktop); empty when none.</summary>
    public static IReadOnlyList<string> FromForegroundWindow()
    {
        IntPtr foreground = GetForegroundWindow();
        string className = ClassName(foreground);
        try
        {
            if (className is "Progman" or "WorkerW")
            {
                return Desktop();
            }

            if (className is not ("CabinetWClass" or "ExploreWClass"))
            {
                Serilog.Log.Debug("Explorer selection: the foreground window is {Class}, not Explorer", className);
                return [];
            }

            var shellWindows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
            string title = WindowText(foreground);
            dynamic? match = null;
            int count = shellWindows.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic? window = shellWindows.Item(i);
                if (window is null)
                {
                    continue;
                }

                try
                {
                    if ((long)window.HWND != foreground.ToInt64())
                    {
                        continue;
                    }

                    // Windows 11 tabs share the top-level window: the title names the active tab.
                    string name = window.LocationName ?? string.Empty;
                    if (match is null || (name.Length > 0 && title.StartsWith(name, StringComparison.CurrentCultureIgnoreCase)))
                    {
                        match = window;
                    }
                }
                catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {
                }
            }

            IReadOnlyList<string> result = match is null ? [] : (IReadOnlyList<string>)Paths(match.Document);
            Serilog.Log.Debug("Explorer selection: foreground {Class} \"{Title}\", {Windows} shell window(s), matched {Matched}, {Count} item(s)",
                className, title, count, match is not null, result.Count);
            return result;
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
        {
            Serilog.Log.Warning(ex, "Could not read the Explorer selection");
            return [];
        }
    }

    private static IReadOnlyList<string> Desktop()
    {
        var shellWindows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
        object location = CsidlDesktop;
        object root = Missing.Value;
        dynamic? desktop = shellWindows.FindWindowSW(ref location, ref root, SwcDesktop, out _, SwfoNeedDispatch);
        return desktop is null ? [] : Paths(desktop.Document);
    }

    private static IReadOnlyList<string> Paths(dynamic document)
    {
        var paths = new List<string>();
        dynamic items = document.SelectedItems();
        int count = items.Count;
        for (int i = 0; i < count; i++)
        {
            string? path = items.Item(i)?.Path;
            if (!string.IsNullOrEmpty(path) && (File.Exists(path) || Directory.Exists(path)))
            {
                paths.Add(path);
            }
        }

        return paths;
    }

    private static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : string.Empty;
    }

    private static string WindowText(IntPtr hwnd)
    {
        var sb = new StringBuilder(512);
        return GetWindowText(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : string.Empty;
    }

    [ComImport]
    [Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }

        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? Item(object index);

        [return: MarshalAs(UnmanagedType.IUnknown)]
        object NewEnum();

        int Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass);

        int RegisterPending(int threadId, ref object pvarloc, ref object pvarlocRoot, int swClass);

        void Revoke(int cookie);

        void OnNavigate(int cookie, ref object pvarLoc);

        void OnActivated(int cookie, [MarshalAs(UnmanagedType.VariantBool)] bool active);

        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? FindWindowSW(ref object pvarloc, ref object pvarlocRoot, int swClass, out int hwnd, int swfwOptions);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
}
