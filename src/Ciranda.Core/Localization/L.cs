using System.Globalization;
using System.Resources;

namespace Ciranda.Core.Localization;

/// <summary>Localized strings for Core (tool names, suffixes, captions, error messages). Neutral language is pt-BR.</summary>
public static class L
{
    private static readonly ResourceManager Resources = new("Ciranda.Core.Localization.Strings", typeof(L).Assembly);

    public static string Get(string key) => TryGet(key) ?? key;

    public static string? TryGet(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture);

    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>Uppercase wheel label of a tool or action ("COMPRIMIR").</summary>
    public static string ToolLabel(string toolId) => Get($"Tool_{toolId}_Label");

    /// <summary>Sentence-case name of a tool or action ("Comprimir"), used in captions and window titles.</summary>
    public static string ToolName(string toolId) => Get($"Tool_{toolId}_Name");
}
