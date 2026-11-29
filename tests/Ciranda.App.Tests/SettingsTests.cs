using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using Ciranda.App.Settings;
using Ciranda.Core.Settings;
using Ciranda.Engines;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace Ciranda.App.Tests;

public sealed class SettingsTests
{
    [Fact]
    public void Startup_and_context_menu_are_written_and_removed_under_the_given_root()
    {
        string scratch = $@"Software\Ciranda.Tests\{Guid.NewGuid():N}";
        using var root = Registry.CurrentUser.CreateSubKey(scratch);
        try
        {
            var system = new SystemIntegration(() => @"C:\Programas\Ciranda\Ciranda.exe", root);
            system.IsStartupEnabled().Should().BeFalse();
            system.IsContextMenuEnabled().Should().BeFalse();

            system.SetStartup(true);
            system.SetContextMenu(true);

            system.IsStartupEnabled().Should().BeTrue();
            system.IsContextMenuEnabled().Should().BeTrue();
            using (var run = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                run!.GetValue("Ciranda").Should().Be("\"C:\\Programas\\Ciranda\\Ciranda.exe\" --startup");
            }

            using (var command = root.OpenSubKey(@"Software\Classes\Directory\shell\Ciranda\command"))
            {
                command!.GetValue(null).Should().Be("\"C:\\Programas\\Ciranda\\Ciranda.exe\" --open \"%1\"");
            }

            using (var verb = root.OpenSubKey(@"Software\Classes\*\shell\Ciranda"))
            {
                verb!.GetValue("MultiSelectModel").Should().Be("Player");
                ((string)verb.GetValue("MUIVerb")!).Should().NotBeNullOrWhiteSpace();
            }

            system.SetStartup(false);
            system.SetContextMenu(false);
            system.IsStartupEnabled().Should().BeFalse();
            system.IsContextMenuEnabled().Should().BeFalse();
            root.OpenSubKey(@"Software\Classes\*\shell\Ciranda").Should().BeNull();
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Settings_window_builds_every_page()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ciranda-settings-tests", Guid.NewGuid().ToString("N")[..8]);
        try
        {
            RunOnSta(() =>
            {
                var store = new SettingsStore(Path.Combine(folder, "settings.json"), NullLogger<SettingsStore>.Instance);
                var settings = new Services.SettingsService(store);
                var engines = new EngineLocator(() => settings.Current.Engines, NullLogger<EngineLocator>.Instance);
                string scratch = $@"Software\Ciranda.Tests\{Guid.NewGuid():N}";
                using var root = Registry.CurrentUser.CreateSubKey(scratch);
                try
                {
                    var context = new SettingsContext(settings, engines, new SystemIntegration(() => "Ciranda.exe", root), () => { }, _ => null);
                    var window = new SettingsWindow(context);
                    window.Content.Should().NotBeNull();
                    foreach (var page in new System.Windows.Controls.Page[]
                    {
                        new GeneralPage(context), new ShortcutsPage(context), new AppearancePage(context), new OutputPage(context),
                        new QualityPage(context), new EnginesPage(context), new FormatsPage(), new AboutPage(context),
                    })
                    {
                        page.Content.Should().NotBeNull();
                    }

                    window.Close();
                }
                finally
                {
                    Registry.CurrentUser.DeleteSubKeyTree(scratch, throwOnMissingSubKey: false);
                }
            });
        }
        finally
        {
            try
            {
                Directory.Delete(folder, true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void Appearance_preview_renders_both_wheel_styles()
    {
        RunOnSta(() =>
        {
            foreach (var style in Enum.GetValues<WheelStyle>())
            {
                var bitmap = Wheel.WheelPreview.RenderOne(style, dark: false, System.Windows.Media.Colors.DodgerBlue, WheelSize.Medium);
                bitmap.PixelWidth.Should().BeGreaterThan(100);
            }
        });
    }

    [Fact]
    public void Tap_key_labels_are_readable()
    {
        ShortcutsPage.KeyLabel("CapsLock").Should().Be("Caps Lock");
        ShortcutsPage.KeyLabel("Shift").Should().Be("Shift");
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
