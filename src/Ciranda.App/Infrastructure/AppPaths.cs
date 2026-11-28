using Ciranda.Core.Settings;

namespace Ciranda.App.Infrastructure;

/// <summary>Well-known folders. Everything machine-local lives under %LOCALAPPDATA%\Ciranda.</summary>
public static class AppPaths
{
    public static string LocalData { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ciranda");

    public static string Logs { get; } = Path.Combine(LocalData, "logs");

    /// <summary>Virtual files (e.g. Outlook attachments) are materialised here before converting.</summary>
    public static string Incoming { get; } = Path.Combine(LocalData, "incoming");

    public static string SettingsFile => SettingsStore.DefaultPath;

    public static string Downloads
    {
        get
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(profile, "Downloads");
        }
    }

    public static string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Ciranda.exe");
}
