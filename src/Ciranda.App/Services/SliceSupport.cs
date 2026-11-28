using Ciranda.Core.Catalog;
using Ciranda.Core.Engines;
using Ciranda.Core.Localization;
using Ciranda.Core.Wheel;
using Ciranda.Engines.Conversion;

namespace Ciranda.App.Services;

/// <summary>
/// Disables (with a reason) slices whose implementation is not present in this build, so the user never
/// drops on something that would only fail. Engine availability is handled by <see cref="WheelBuilder"/>.
/// </summary>
public sealed class SliceSupport
{
    private readonly ConversionExecutor _executor;
    private readonly IEnumerable<ISliceHandler> _handlers;
    private readonly IEngineAvailability _engines;

    public SliceSupport(ConversionExecutor executor, IEnumerable<ISliceHandler> handlers, IEngineAvailability engines)
    {
        _executor = executor;
        _handlers = handlers;
        _engines = engines;
    }

    public string? Gate(Category? category, IReadOnlyList<ClassifiedItem> items, WheelSlice slice) =>
        IsImplemented(category, items, slice) ? null : L.Get("Disabled_NotAvailable");

    public bool IsImplemented(Category? category, IReadOnlyList<ClassifiedItem> items, WheelSlice slice)
    {
        switch (slice.Kind)
        {
            case SliceKind.Format when category is { } c:
                var definition = FormatCatalog.GetCategory(c);
                foreach (var from in items.Select(i => i.Format?.Id).OfType<string>().Distinct())
                {
                    var route = RouteResolver.Resolve(definition, from, slice.Id, _engines).Route;
                    if (route is null || _executor.FindConverter(c, route.Name) is null)
                    {
                        return false;
                    }
                }

                return true;
            case SliceKind.Tool or SliceKind.MultiTool when slice.Mode == ToolMode.Direct && category is { } c:
                return _executor.FindTool(c, slice.Id) is not null;
            default:
                return _handlers.Any(h => h.CanHandle(slice, category));
        }
    }
}
