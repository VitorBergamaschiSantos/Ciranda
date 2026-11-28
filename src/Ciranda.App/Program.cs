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
            ApplyLanguage();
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

    /// <summary>Applies the language from settings before any window is created.</summary>
    private static void ApplyLanguage()
    {
        string language;
        try
        {
            language = new SettingsStore(SettingsStore.DefaultPath).Load().General.Language;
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
