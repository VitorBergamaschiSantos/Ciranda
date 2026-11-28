using System.Globalization;
using System.Resources;

namespace Ciranda.App.Localization;

/// <summary>UI strings of the app (pt-BR neutral, English satellite).</summary>
public static class UiText
{
    private static readonly ResourceManager Resources = new("Ciranda.App.Localization.Strings", typeof(UiText).Assembly);

    public static string Get(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    public static string Format(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, Get(key), args);
}
