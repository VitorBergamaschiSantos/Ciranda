using System.Runtime.InteropServices;
using System.Security;
using Ciranda.App.Infrastructure;
using Ciranda.App.Localization;
using Ciranda.App.Services;
using Ciranda.Core.Jobs;
using Ciranda.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Ciranda.App.Hud;

/// <summary>
/// Windows toast notifications for an unpackaged app: the AppUserModelID is registered under
/// HKCU\Software\Classes\AppUserModelId (display name + icon). Clicking uses protocol activation with
/// file: URIs, so no COM activator is needed: the body opens the result, the button opens its folder.
/// </summary>
public sealed class ToastService
{
    public const string AppId = "Ciranda.App";
    private static readonly TimeSpan LongTask = TimeSpan.FromSeconds(5);

    private readonly SettingsService _settings;
    private readonly ILogger<ToastService> _logger;
    private ToastNotifier? _notifier;

    public ToastService(SettingsService settings, ILogger<ToastService> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    /// <summary>Registers the AUMID and tags this process with it (also groups taskbar entries).</summary>
    public void Register()
    {
        try
        {
            SetCurrentProcessExplicitAppUserModelID(AppId);
            string icon = Path.Combine(AppPaths.LocalData, "ciranda-toast.png");
            if (!File.Exists(icon))
            {
                Directory.CreateDirectory(AppPaths.LocalData);
                using var source = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Ciranda;component/Assets/ciranda-64.png"))?.Stream;
                if (source is not null)
                {
                    using var target = File.Create(icon);
                    source.CopyTo(target);
                }
            }

            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppId}");
            key.SetValue("DisplayName", "Ciranda");
            key.SetValue("IconUri", icon);
            key.SetValue("IconBackgroundColor", "00000000");
            _notifier = ToastNotificationManager.CreateToastNotifier(AppId);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException or SecurityException)
        {
            _logger.LogWarning(ex, "Toast notifications are unavailable");
        }
    }

    /// <summary>Notifies a finished job according to the user's preference.</summary>
    public void Notify(Job job)
    {
        var mode = _settings.Current.General.Notifications;
        bool failed = job.State == JobState.Failed;
        bool longTask = job.CompletedAt - job.CreatedAt > LongTask;
        if (_notifier is null || mode == NotificationMode.Never || job.State == JobState.Canceled ||
            (mode == NotificationMode.LongTasksAndErrors && !failed && !longTask))
        {
            return;
        }

        try
        {
            string? output = job.Result?.Outputs.FirstOrDefault();
            string title = failed ? UiText.Get("Toast_Failed") : UiText.Get("Toast_Done");
            string body = failed ? job.Error?.UserMessage ?? job.DisplayName : Path.GetFileName(output?.TrimEnd('\\') ?? job.DisplayName);
            string launch = output is not null ? new Uri(output).AbsoluteUri : string.Empty;
            string actions = string.Empty;
            if (output is not null)
            {
                string folder = new Uri((Path.GetDirectoryName(output) ?? output) + Path.DirectorySeparatorChar).AbsoluteUri;
                actions = $"""<actions><action content="{Escape(UiText.Get("Hud_ShowInExplorer"))}" activationType="protocol" arguments="{Escape(folder)}"/></actions>""";
            }

            string xml = $"""
                <toast activationType="protocol" launch="{Escape(launch)}">
                  <visual><binding template="ToastGeneric"><text>{Escape(title)}</text><text>{Escape(body)}</text></binding></visual>
                  {actions}
                </toast>
                """;
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            _notifier.Show(new ToastNotification(doc));
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or UriFormatException)
        {
            _logger.LogWarning(ex, "Could not show the toast for {Job}", job.Id);
        }
    }

    /// <summary>A plain informational toast (unless notifications are off).</summary>
    public void ShowInfo(string title, string body)
    {
        if (_notifier is null || _settings.Current.General.Notifications == NotificationMode.Never)
        {
            return;
        }

        try
        {
            var doc = new XmlDocument();
            doc.LoadXml($"""<toast><visual><binding template="ToastGeneric"><text>{Escape(title)}</text><text>{Escape(body)}</text></binding></visual></toast>""");
            _notifier.Show(new ToastNotification(doc));
        }
        catch (Exception ex) when (ex is COMException or ArgumentException)
        {
            _logger.LogWarning(ex, "Could not show an informational toast");
        }
    }

    private static string Escape(string s) => SecurityElement.Escape(s) ?? string.Empty;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
