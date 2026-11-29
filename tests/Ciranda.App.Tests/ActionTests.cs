using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using Ciranda.App.Actions;
using Ciranda.Core.Settings;

namespace Ciranda.App.Tests;

public sealed class ActionTests
{
    private static string? Fake(string exe, params string[] present) => present.Contains(exe) ? $@"C:\fake\{exe}" : null;

    [Fact]
    public void Terminal_prefers_Windows_Terminal_with_the_folder()
    {
        var info = TerminalLauncher.BuildStartInfo(@"C:\Users\Ana\Música;Rock", TerminalPreference.WindowsTerminal, e => Fake(e, "wt.exe", "pwsh.exe"));

        info.FileName.Should().EndWith("wt.exe");
        info.ArgumentList.Should().Equal("-d", @"C:\Users\Ana\Música\;Rock");
        info.UseShellExecute.Should().BeFalse();
    }

    [Fact]
    public void Without_Windows_Terminal_it_falls_back_to_PowerShell()
    {
        var info = TerminalLauncher.BuildStartInfo(@"C:\Pasta d'Água", TerminalPreference.WindowsTerminal, e => Fake(e, "powershell.exe"));

        info.FileName.Should().EndWith("powershell.exe");
        info.ArgumentList.Should().Equal("-NoExit", "-Command", @"Set-Location -LiteralPath 'C:\Pasta d''Água'");
        info.WorkingDirectory.Should().Be(@"C:\Pasta d'Água");
    }

    [Fact]
    public void PowerShell_7_is_used_when_preferred_and_installed()
    {
        TerminalLauncher.BuildStartInfo(@"C:\x", TerminalPreference.PowerShell7, e => Fake(e, "pwsh.exe", "powershell.exe")).FileName.Should().EndWith("pwsh.exe");
        TerminalLauncher.BuildStartInfo(@"C:\x", TerminalPreference.PowerShell7, e => Fake(e, "powershell.exe")).FileName.Should().EndWith("powershell.exe");
    }

    [Fact]
    public void Terminal_opens_the_folder_of_a_file_or_the_folder_itself()
    {
        string dir = Path.GetTempPath().TrimEnd('\\');
        TerminalLauncher.FolderFor([dir]).Should().Be(dir);
        TerminalLauncher.FolderFor([Path.Combine(dir, "não-existe.txt")]).Should().Be(dir);
        TerminalLauncher.FolderFor(["C:"]).Should().Be(@"C:\");
    }

    [Fact]
    public void Copy_puts_files_with_preferred_effect_copy()
    {
        RunOnSta(() =>
        {
            var data = FileClipboard.CreateFileDrop([@"C:\a\foto.jpg", @"C:\a\Pasta\"]);
            data.GetFileDropList().Cast<string>().Should().Equal(@"C:\a\foto.jpg", @"C:\a\Pasta");
            var effect = (MemoryStream)data.GetData("Preferred DropEffect")!;
            BitConverter.ToInt32(effect.ToArray()).Should().Be((int)DragDropEffects.Copy);
        });
    }

    [Fact]
    public void Copy_path_is_one_full_path_per_line()
    {
        FileClipboard.PathsText([@"C:\a\b.txt", @"D:\Fotos\"]).Should().Be("C:\\a\\b.txt\r\nD:\\Fotos");
    }

    [Fact]
    public void Shelf_items_describe_files_and_folders()
    {
        string file = Path.Combine(Path.GetTempPath(), $"ciranda-shelf-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, "conteúdo");
        try
        {
            RunOnSta(() =>
            {
                var item = new ShelfItem(file);
                item.Name.Should().Be(Path.GetFileName(file));
                item.Detail.Should().NotBeEmpty();
                new ShelfItem(Path.GetTempPath()).Name.Should().NotBeEmpty();
                Ciranda.Interop.Shell.ShellImages.Get(file, 48).Should().NotBeNull("Explorer always has at least the file type icon");
            });
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static void RunOnSta(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
