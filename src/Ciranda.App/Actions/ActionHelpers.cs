using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Ciranda.Core.Settings;
using Ciranda.Interop.Display;

namespace Ciranda.App.Actions;

/// <summary>"Copiar" and "Copiar caminho": what goes on the clipboard.</summary>
public static class FileClipboard
{
    /// <summary>Files ready to paste in Explorer: CF_HDROP plus "Preferred DropEffect" = Copy.</summary>
    public static DataObject CreateFileDrop(IReadOnlyList<string> paths)
    {
        var data = new DataObject();
        var list = new StringCollection();
        list.AddRange(paths.Select(p => p.TrimEnd('\\')).ToArray());
        data.SetFileDropList(list);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes((int)DragDropEffects.Copy)));
        return data;
    }

    /// <summary>Full paths as text, one per line.</summary>
    public static string PathsText(IReadOnlyList<string> paths) => string.Join("\r\n", paths.Select(p => p.TrimEnd('\\')));

    /// <summary>The clipboard is briefly locked by other apps at times; retry before giving up.</summary>
    public static bool TrySet(object data)
    {
        for (int i = 0; i < 10; i++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(50);
            }
        }

        Serilog.Log.Warning("Clipboard stayed busy; nothing copied");
        return false;
    }
}

/// <summary>A small click-through confirmation that fades in beside the cursor ("Copiado").</summary>
public sealed class CursorToast : Window
{
    private CursorToast(string text, Color accent)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        IsHitTestVisible = false;
        Opacity = 0;
        Content = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(accent),
            Padding = new Thickness(14, 7, 14, 8),
            Margin = new Thickness(10),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.3 },
            Child = new TextBlock
            {
                Text = text,
                Foreground = Brushes.White,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
            },
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            const int GwlExStyle = -20, Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
            SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | Transparent | ToolWindow | NoActivate);
        };
    }

    public static void Show(string text)
    {
        var accent = Wpf.Ui.Appearance.ApplicationAccentColorManager.GetColorizationColor();
        var toast = new CursorToast(text, accent);
        var (x, y) = ScreenInfo.CursorPosition();
        double s = ScreenInfo.MonitorAt(x, y).Scale;
        toast.Left = (x / s) + 12;
        toast.Top = (y / s) + 14;
        toast.Show();
        bool animate = SystemParameters.ClientAreaAnimation;
        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(animate ? 120 : 1));
        toast.BeginAnimation(OpacityProperty, fadeIn);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(animate ? 260 : 1));
            fadeOut.Completed += (_, _) => toast.Close();
            toast.BeginAnimation(OpacityProperty, fadeOut);
        };
        timer.Start();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}

/// <summary>"Terminal": opens the folder (or the file's folder) in the preferred terminal.</summary>
public static class TerminalLauncher
{
    /// <summary>The folder to open: the item itself when it is a folder, else its parent.</summary>
    public static string FolderFor(IReadOnlyList<string> paths)
    {
        string first = paths[0].TrimEnd('\\');
        if (first.Length == 2 && first[1] == ':')
        {
            return first + "\\"; // drive root
        }

        return Directory.Exists(first) ? first : Path.GetDirectoryName(first) ?? first;
    }

    /// <summary>
    /// Windows Terminal ("wt -d") when preferred and installed; otherwise PowerShell 7, Windows PowerShell or
    /// cmd. <paramref name="find"/> resolves an executable name to a path (null when missing).
    /// </summary>
    public static ProcessStartInfo BuildStartInfo(string folder, TerminalPreference preference, Func<string, string?> find)
    {
        string? wt = find("wt.exe");
        string? pwsh = find("pwsh.exe");
        var effective = preference switch
        {
            TerminalPreference.WindowsTerminal when wt is null => pwsh is null ? TerminalPreference.WindowsPowerShell : TerminalPreference.PowerShell7,
            TerminalPreference.PowerShell7 when pwsh is null => TerminalPreference.WindowsPowerShell,
            _ => preference,
        };
        var info = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = false };
        if (folder.Length < 248)
        {
            info.WorkingDirectory = folder;
        }

        switch (effective)
        {
            case TerminalPreference.WindowsTerminal:
                info.FileName = wt!;
                info.ArgumentList.Add("-d");
                info.ArgumentList.Add(folder.Replace(";", "\\;", StringComparison.Ordinal)); // ";" separates wt commands
                break;
            case TerminalPreference.CommandPrompt:
                info.FileName = find("cmd.exe") ?? "cmd.exe";
                info.ArgumentList.Add("/K");
                break;
            default:
                info.FileName = effective == TerminalPreference.PowerShell7 ? pwsh! : find("powershell.exe") ?? "powershell.exe";
                info.ArgumentList.Add("-NoExit");
                info.ArgumentList.Add("-Command");
                info.ArgumentList.Add($"Set-Location -LiteralPath '{folder.Replace("'", "''", StringComparison.Ordinal)}'");
                break;
        }

        return info;
    }

    /// <summary>Finds wt.exe (an app execution alias), pwsh.exe and the inbox shells.</summary>
    public static string? Find(string exe)
    {
        var candidates = new List<string>();
        if (exe == "wt.exe")
        {
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe"));
        }
        else if (exe == "pwsh.exe")
        {
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"));
        }
        else if (exe == "powershell.exe")
        {
            candidates.Add(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));
        }
        else if (exe == "cmd.exe")
        {
            candidates.Add(Path.Combine(Environment.SystemDirectory, "cmd.exe"));
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                candidates.Add(Path.Combine(dir, exe));
            }
            catch (ArgumentException)
            {
                // Malformed PATH entry.
            }
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    public static void Open(IReadOnlyList<string> paths, TerminalPreference preference)
    {
        string folder = FolderFor(paths);
        var info = BuildStartInfo(folder, preference, Find);
        Serilog.Log.Information("Opening {Terminal} in {Folder}", info.FileName, folder);
        using var process = Process.Start(info);
    }
}
