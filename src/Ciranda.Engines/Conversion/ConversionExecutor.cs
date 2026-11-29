using Ciranda.Core.Catalog;
using Ciranda.Core.Engines;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Settings;
using Microsoft.Extensions.Logging;

namespace Ciranda.Engines.Conversion;

/// <summary>Runs a tool (Compress, Trim, Extract…) for a selection. One runner per tool family.</summary>
public interface IToolRunner
{
    bool Supports(Category category, string toolId);

    Task<JobResult> RunAsync(ToolRequest request, CancellationToken cancellationToken);
}

/// <summary>Inputs and helpers handed to a tool runner.</summary>
public sealed class ToolRequest
{
    public required IReadOnlyList<string> Inputs { get; init; }

    public required Category Category { get; init; }

    public required ToolOperation Operation { get; init; }

    public required Func<string, OutputPlan> PlanFor { get; init; }

    public required CirandaSettings Settings { get; init; }

    public required Action<double?, string?> Report { get; init; }
}

/// <summary>The job executor: validates inputs, resolves catalog routes and dispatches to converters and tools.</summary>
public sealed class ConversionExecutor : IJobExecutor
{
    private readonly IReadOnlyList<IConverter> _converters;
    private readonly IReadOnlyList<IToolRunner> _tools;
    private readonly IEngineAvailability _engines;
    private readonly Func<CirandaSettings> _settings;
    private readonly ILogger<ConversionExecutor> _logger;

    public ConversionExecutor(IEnumerable<IConverter> converters, IEnumerable<IToolRunner> tools, IEngineAvailability engines,
        Func<CirandaSettings> settings, ILogger<ConversionExecutor> logger)
    {
        _converters = converters.ToList();
        _tools = tools.ToList();
        _engines = engines;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>The converter that implements a catalog route, if any (used by the coverage test).</summary>
    public IConverter? FindConverter(Category category, string routeName) => _converters.FirstOrDefault(c => c.Supports(category, routeName));

    public IToolRunner? FindTool(Category category, string toolId) => _tools.FirstOrDefault(t => t.Supports(category, toolId));

    public Task<JobResult> ExecuteAsync(Job job, IJobContext context, CancellationToken cancellationToken) =>
        job.Request.Operation switch
        {
            ConvertOperation convert => ConvertAllAsync(job.Request, convert, context, cancellationToken),
            ToolOperation tool => RunToolAsync(job.Request, tool, context, cancellationToken),
            MoveOperation move => MoveAsync(job.Request, move, context, cancellationToken),
            _ => throw new NotSupportedException(job.Request.Operation.GetType().Name),
        };

    private async Task<JobResult> ConvertAllAsync(JobRequest request, ConvertOperation convert, IJobContext context, CancellationToken ct)
    {
        var settings = _settings();
        var outputs = new List<string>();
        var notes = new HashSet<string>();
        int count = request.Inputs.Count;
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string input = request.Inputs[i];
            InputValidator.EnsureReadable(input);
            var item = FileClassifier.Classify(input);
            if (item.Category is not { } category || item.Format is null)
            {
                throw new CirandaException(L.Format("Error_Unsupported", Path.GetFileName(input)), filePath: input);
            }

            var definition = FormatCatalog.GetCategory(category);
            if (!definition.TargetsFor(item.Format.Id).Contains(convert.TargetFormatId))
            {
                throw new CirandaException(L.Format("Error_Unsupported", Path.GetFileName(input)), $"{item.Format.Id} → {convert.TargetFormatId} is not in the catalog", input);
            }

            var resolution = RouteResolver.Resolve(definition, item.Format.Id, convert.TargetFormatId, _engines);
            if (resolution.Route is not { } route)
            {
                throw new CirandaException(resolution.DisabledReason ?? L.Format("Error_Unsupported", Path.GetFileName(input)), filePath: input);
            }

            var converter = FindConverter(category, route.Name)
                ?? throw new InvalidOperationException($"No converter implements {category}/{route.Name}.");
            var plan = OutputPlan.For(input, request.OutputDirectory, settings.Output.ConflictStyle);
            if (plan.Note is not null)
            {
                notes.Add(plan.Note);
            }

            int index = i;
            var ctx = new ConversionContext
            {
                InputPath = input,
                FromFormat = item.Format.Id,
                ToFormat = convert.TargetFormatId,
                Category = category,
                Route = route,
                Output = plan,
                Quality = settings.Quality,
                Options = convert.Options ?? new Dictionary<string, string>(),
                Report = (fraction, stage) => context.Report((index + (fraction ?? 0.5)) / count, stage),
            };
            _logger.LogInformation("Converting {Input} {From}→{To} via {Route}", input, item.Format.Id, convert.TargetFormatId, route.Name);
            outputs.AddRange(await converter.ConvertAsync(ctx, ct).ConfigureAwait(false));
            notes.UnionWith(ctx.Notes);
        }

        return new JobResult(outputs, notes.Count > 0 ? string.Join(Environment.NewLine, notes) : null);
    }

    private async Task<JobResult> MoveAsync(JobRequest request, MoveOperation move, IJobContext context, CancellationToken ct) =>
        new(await Actions.FileMover.MoveAsync(request.Inputs, move.Destination, context, ct, _settings().Output.ConflictStyle).ConfigureAwait(false));

    private async Task<JobResult> RunToolAsync(JobRequest request, ToolOperation tool, IJobContext context, CancellationToken ct)
    {
        foreach (var input in request.Inputs)
        {
            InputValidator.EnsureReadable(input);
        }

        var items = request.Inputs.Select(FileClassifier.Classify).ToList();
        var category = Core.Wheel.WheelBuilder.CommonCategory(items)
            ?? throw new CirandaException(L.Format("Error_Unsupported", Path.GetFileName(request.Inputs[0])), filePath: request.Inputs[0]);
        var definition = FormatCatalog.GetCategory(category);
        var entry = definition.Tools.Concat(definition.MultiTools).FirstOrDefault(t => t.Id == tool.ToolId)
            ?? throw new CirandaException(L.Format("Error_Unsupported", Path.GetFileName(request.Inputs[0])), $"Tool {tool.ToolId} not in {category}");
        var missing = entry.Engines.Where(e => !_engines.IsAvailable(e)).ToList();
        if (missing.Count > 0)
        {
            throw new CirandaException(EngineInfo.DescribeMissing([missing]));
        }

        var runner = FindTool(category, tool.ToolId) ?? throw new InvalidOperationException($"No tool runner implements {category}/{tool.ToolId}.");
        var settings = _settings();
        var request2 = new ToolRequest
        {
            Inputs = request.Inputs,
            Category = category,
            Operation = tool,
            PlanFor = input => OutputPlan.For(input, request.OutputDirectory, settings.Output.ConflictStyle),
            Settings = settings,
            Report = context.Report,
        };
        _logger.LogInformation("Running tool {Tool} on {Count} {Category} file(s)", tool.ToolId, request.Inputs.Count, category);
        return await runner.RunAsync(request2, ct).ConfigureAwait(false);
    }
}

public static class InputValidator
{
    /// <summary>Throws a human error for missing or empty inputs (folders such as RTFD bundles are allowed).</summary>
    public static void EnsureReadable(string path)
    {
        if (Directory.Exists(path))
        {
            return;
        }

        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new CirandaException(L.Format("Error_NotFound", Path.GetFileName(path)), filePath: path);
        }

        if (info.Length == 0)
        {
            throw new CirandaException(L.Format("Error_Empty", info.Name), filePath: path);
        }
    }
}
