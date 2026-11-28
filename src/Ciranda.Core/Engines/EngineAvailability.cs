using Ciranda.Core.Catalog;
using Ciranda.Core.Localization;

namespace Ciranda.Core.Engines;

public enum EngineState
{
    /// <summary>Compiled into the app (managed library or our own code).</summary>
    BuiltIn,

    /// <summary>Shipped in the app's engines/ folder.</summary>
    Bundled,

    /// <summary>Found installed on the system (PATH, registry, COM).</summary>
    System,

    /// <summary>Not found. Dependent slices are disabled with an explanation.</summary>
    Missing,

    /// <summary>Present but unusable on this machine (e.g. HEIF extension without the HEVC encoder).</summary>
    Unsupported,
}

/// <summary>Where an engine was found and whether it can be used.</summary>
public sealed record EngineStatus(EngineId Id, EngineState State, string? Path = null, string? Version = null, string? Detail = null)
{
    public bool IsAvailable => State is EngineState.BuiltIn or EngineState.Bundled or EngineState.System;
}

/// <summary>Answers "can engine X be used right now?". Implemented by the EngineLocator.</summary>
public interface IEngineAvailability
{
    EngineStatus GetStatus(EngineId id);

    bool IsAvailable(EngineId id) => GetStatus(id).IsAvailable;
}

/// <summary>Outcome of choosing a conversion route.</summary>
/// <param name="Route">The first route whose engines are all available, or null.</param>
/// <param name="MissingAlternatives">When no route is available: for each candidate route, the engines it is missing.</param>
public sealed record RouteResolution(ConversionRoute? Route, IReadOnlyList<IReadOnlyList<EngineId>> MissingAlternatives)
{
    public bool IsAvailable => Route is not null;

    /// <summary>Distinct engines that would unlock at least one route.</summary>
    public IReadOnlyList<EngineId> MissingEngines => MissingAlternatives.SelectMany(a => a).Distinct().ToList();

    /// <summary>Human explanation such as "Requer Microsoft PowerPoint ou LibreOffice".</summary>
    public string? DisabledReason => IsAvailable ? null : EngineInfo.DescribeMissing(MissingAlternatives);
}

public static class RouteResolver
{
    public static RouteResolution Resolve(CategoryDefinition category, string from, string to, IEngineAvailability engines)
    {
        var missing = new List<IReadOnlyList<EngineId>>();
        foreach (var route in category.RoutesFor(from, to))
        {
            var lacking = route.Engines.Where(e => !engines.IsAvailable(e)).ToList();
            if (lacking.Count == 0)
            {
                return new RouteResolution(route, []);
            }

            missing.Add(lacking);
        }

        if (missing.Count == 0)
        {
            throw new InvalidOperationException($"Catalog has no route for {category.Category} {from} → {to}.");
        }

        // Prefer showing the alternatives that need the fewest extra engines.
        int min = missing.Min(m => m.Count);
        var best = missing.Where(m => m.Count == min)
            .Select(m => (IReadOnlyList<EngineId>)m.ToList())
            .DistinctBy(m => string.Join(',', m))
            .ToList();
        return new RouteResolution(null, best);
    }
}

/// <summary>Display names and install hints for engines.</summary>
public static class EngineInfo
{
    public static string DisplayName(EngineId id) => L.Get($"Engine_{id}");

    /// <summary>Install instructions for optional engines, or null when the engine ships with the app.</summary>
    public static string? InstallHint(EngineId id) => L.TryGet($"Engine_{id}_Install");

    /// <summary>Web page or Store link with installation instructions, when one exists.</summary>
    public static string? InstallUrl(EngineId id) => id switch
    {
        EngineId.LibreOffice => "https://www.libreoffice.org/download/download-libreoffice/",
        EngineId.Word or EngineId.PowerPoint or EngineId.Excel => "https://www.microsoft.com/microsoft-365",
        EngineId.HeifEncoder => "ms-windows-store://pdp/?ProductId=9NMZLZ57R3T7",
        EngineId.WebView2 => "https://developer.microsoft.com/microsoft-edge/webview2/",
        EngineId.WindowsOcr => "ms-settings:regionlanguage",
        _ => null,
    };

    public static string DescribeMissing(IReadOnlyList<IReadOnlyList<EngineId>> alternatives)
    {
        var parts = alternatives
            .Select(a => string.Join(" + ", a.Select(DisplayName)))
            .Distinct()
            .ToList();
        return L.Format("Disabled_Requires", string.Join(L.Get("Disabled_Or"), parts));
    }
}
