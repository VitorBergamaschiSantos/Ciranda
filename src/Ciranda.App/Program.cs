using System.Globalization;
using Ciranda.App.Infrastructure;
using Ciranda.Core.Settings;
using Serilog;

namespace Ciranda.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Logging.Configure();
        args = WaitForPreviousInstance(args);
        using var instance = SingleInstance.TryAcquire();
        if (instance is null)
        {
            // Another Ciranda is running: forward the request (bring Settings forward by default) and exit.
            bool delivered = SingleInstance.SendToPrimary(args.Length > 0 ? args : ["--settings"]);
            Log.Information("Secondary launch forwarded={Delivered} args={Args}", delivered, string.Join(" ", args));
            Log.CloseAndFlush();
            return delivered ? 0 : 1;
        }

        try
        {
            ApplyLanguage(args);
            var app = new App(instance, args);
            app.InitializeComponent();
            return app.Run();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Fatal error during startup");
            return 2;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    /// <summary>"--wait-pid N" (restart after a language change): wait for the old instance to exit first.</summary>
    private static string[] WaitForPreviousInstance(string[] args)
    {
        int index = Array.IndexOf(args, "--wait-pid");
        if (index < 0 || index + 1 >= args.Length)
        {
            return args;
        }

        if (int.TryParse(args[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid))
        {
            try
            {
                using var previous = System.Diagnostics.Process.GetProcessById(pid);
                previous.WaitForExit(15_000);
            }
            catch (ArgumentException)
            {
                // Already gone.
            }
        }

        return args.Where((_, i) => i != index && i != index + 1).ToArray();
    }

    /// <summary>Applies the language from settings before any window is created.</summary>
    private static void ApplyLanguage(string[] args)
    {
        string language;
        int forced = Array.IndexOf(args, "--lang");
        try
        {
            // "--lang pt-BR|en" overrides the setting for this run only (README renders, automation).
            language = forced >= 0 && forced + 1 < args.Length ? args[forced + 1] : new SettingsStore(SettingsStore.DefaultPath).Load().General.Language;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            language = "system";
        }

        var culture = language switch
        {
            "pt-BR" => new CultureInfo("pt-BR"),
            "en" => new CultureInfo("en"),
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt" ? new CultureInfo("pt-BR") : new CultureInfo("en"),
        };
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}
