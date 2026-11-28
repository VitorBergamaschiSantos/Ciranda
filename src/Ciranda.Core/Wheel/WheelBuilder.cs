using Ciranda.Core.Catalog;
using Ciranda.Core.Engines;
using Ciranda.Core.Localization;

namespace Ciranda.Core.Wheel;

/// <summary>One slice of the wheel.</summary>
/// <param name="Id">Format id, tool id or action id.</param>
/// <param name="Kind">What the slice does.</param>
/// <param name="Label">Text on the slice (uppercase).</param>
/// <param name="Caption">Text under the wheel ("Converter para PNG", "Comprimir").</param>
/// <param name="IconKey">Semantic icon key for tools/actions, null for formats.</param>
/// <param name="Enabled">False when a required engine is missing.</param>
/// <param name="DisabledReason">Tooltip text when disabled.</param>
/// <param name="MissingEngines">Engines that would enable the slice (drives the "Como instalar" button).</param>
/// <param name="Mode">Direct or Window for tools; null for formats/actions.</param>
public sealed record WheelSlice(
    string Id,
    SliceKind Kind,
    string Label,
    string Caption,
    string? IconKey,
    bool Enabled,
    string? DisabledReason,
    IReadOnlyList<EngineId> MissingEngines,
    ToolMode? Mode = null);

/// <summary>A fully resolved wheel for a selection.</summary>
/// <param name="Kind">The wheel actually shown (may differ from the requested one, e.g. folders always get Actions).</param>
/// <param name="Category">Common category of the selection, or null for folders/mixed selections.</param>
/// <param name="Slices">Slices in clockwise order starting at the top.</param>
/// <param name="CenterText">File name (single item) or "3 arquivos".</param>
/// <param name="Items">The classified selection.</param>
public sealed record WheelModel(
    WheelKind Kind,
    Category? Category,
    IReadOnlyList<WheelSlice> Slices,
    string CenterText,
    IReadOnlyList<ClassifiedItem> Items)
{
    public bool IsEmpty => Slices.Count == 0;
}

/// <summary>
/// Extra availability check applied after engine checks: returns a reason to disable an otherwise enabled
/// slice (e.g. a feature the running build does not implement), or null to keep it.
/// </summary>
public delegate string? SliceGate(Category? category, IReadOnlyList<ClassifiedItem> items, WheelSlice slice);

/// <summary>Builds wheels from the <see cref="FormatCatalog"/> for a given selection.</summary>
public static class WheelBuilder
{
    public static WheelModel Build(WheelKind requested, IReadOnlyList<ClassifiedItem> items, IEngineAvailability engines, SliceGate? gate = null)
    {
        var model = BuildUngated(requested, items, engines);
        if (gate is null || model.IsEmpty)
        {
            return model;
        }

        var slices = model.Slices
            .Select(s => s.Enabled && gate(model.Category, items, s) is { } reason ? s with { Enabled = false, DisabledReason = reason } : s)
            .ToList();
        return model with { Slices = slices };
    }

    private static WheelModel BuildUngated(WheelKind requested, IReadOnlyList<ClassifiedItem> items, IEngineAvailability engines)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(engines);
        if (items.Count == 0)
        {
            return new WheelModel(requested, null, [], string.Empty, items);
        }

        string center = items.Count == 1
            ? Path.GetFileName(items[0].Path.TrimEnd('\\', '/'))
            : items.All(i => !i.IsDirectory) ? L.Format("Center_Files", items.Count) : L.Format("Center_Items", items.Count);

        var category = CommonCategory(items);
        if (requested == WheelKind.Actions || category is null)
        {
            // Folders, unknown formats and mixed selections only offer file actions.
            return new WheelModel(WheelKind.Actions, category, BuildActions(), center, items);
        }

        var definition = FormatCatalog.GetCategory(category.Value);
        var slices = requested == WheelKind.Convert
            ? BuildConvert(definition, items, engines)
            : BuildTools(definition, items, engines);

        if (slices.Count == 0)
        {
            // e.g. Ctrl over a document (no tools) or a selection with no common target.
            return new WheelModel(WheelKind.Actions, category, BuildActions(), center, items);
        }

        return new WheelModel(requested, category, slices, center, items);
    }

    /// <summary>The category shared by every item, or null if any item is a folder, unknown, or from another category.</summary>
    public static Category? CommonCategory(IReadOnlyList<ClassifiedItem> items)
    {
        Category? common = null;
        foreach (var item in items)
        {
            if (item.IsDirectory || item.Category is null)
            {
                return null;
            }

            if (common is null)
            {
                common = item.Category;
            }
            else if (common != item.Category)
            {
                return null;
            }
        }

        return common;
    }

    private static List<WheelSlice> BuildConvert(CategoryDefinition definition, IReadOnlyList<ClassifiedItem> items, IEngineAvailability engines)
    {
        var sourceFormats = items.Select(i => i.Format!.Id).Distinct().ToList();

        // Targets common to every source format, in catalog (wheel) order.
        var targets = definition.ConvertTargets
            .Where(t => sourceFormats.All(src => definition.TargetsFor(src).Contains(t)))
            .ToList();

        var slices = new List<WheelSlice>(targets.Count);
        foreach (var target in targets)
        {
            var format = FormatCatalog.GetFormat(target);
            RouteResolution? blocking = null;
            foreach (var src in sourceFormats)
            {
                var resolution = RouteResolver.Resolve(definition, src, target, engines);
                if (!resolution.IsAvailable)
                {
                    blocking = resolution;
                    break;
                }
            }

            string? reason = blocking?.DisabledReason;
            if (blocking is not null && target == "heic")
            {
                reason = L.Get("Disabled_HeicEncoderHint");
            }

            slices.Add(new WheelSlice(
                Id: target,
                Kind: SliceKind.Format,
                Label: format.Label,
                Caption: L.Format("Caption_ConvertTo", format.Label),
                IconKey: null,
                Enabled: blocking is null,
                DisabledReason: reason,
                MissingEngines: blocking?.MissingEngines ?? []));
        }

        return slices;
    }

    private static List<WheelSlice> BuildTools(CategoryDefinition definition, IReadOnlyList<ClassifiedItem> items, IEngineAvailability engines)
    {
        bool multi = items.Count > 1;
        var sourceFormats = items.Select(i => i.Format!.Id).Distinct().ToList();

        IEnumerable<(ToolEntry Tool, SliceKind Kind)> candidates = multi
            ? definition.Tools.Where(t => t.SupportsMultiple).Select(t => (t, SliceKind.Tool))
                .Concat(definition.MultiTools.Select(t => (t, SliceKind.MultiTool)))
            : definition.Tools.Select(t => (t, SliceKind.Tool));

        var slices = new List<WheelSlice>();
        foreach (var (tool, kind) in candidates)
        {
            if (tool.AllowedInputs is { } allowed && !sourceFormats.All(allowed.Contains))
            {
                continue;
            }

            var missing = tool.Engines.Where(e => !engines.IsAvailable(e)).ToList();
            slices.Add(new WheelSlice(
                Id: tool.Id,
                Kind: kind,
                Label: L.ToolLabel(tool.Id),
                Caption: L.ToolName(tool.Id),
                IconKey: tool.Id,
                Enabled: missing.Count == 0,
                DisabledReason: missing.Count == 0 ? null : EngineInfo.DescribeMissing([missing]),
                MissingEngines: missing,
                Mode: tool.Mode));
        }

        return slices;
    }

    private static List<WheelSlice> BuildActions() =>
        FormatCatalog.Actions
            .Select(a => new WheelSlice(a.Id, SliceKind.Action, L.ToolLabel(a.Id), L.ToolName(a.Id), a.Id, true, null, []))
            .ToList();
}
