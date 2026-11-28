using Ciranda.Core.Catalog;
using Ciranda.Core.Engines;
using Ciranda.Core.Jobs;
using Ciranda.Fixtures;

namespace Ciranda.Engines.Tests;

/// <summary>
/// The conversion matrix: one case per (input → target) pair of the catalog's Convert wheels. Each case
/// converts a real sample file and validates the output. Pairs whose engine is missing on this machine are
/// reported as SKIPPED with the reason, never as passed.
/// </summary>
public class ConversionMatrixTests
{
    /// <summary>Every category of the catalog.</summary>
    private static readonly HashSet<Category> Covered = [.. Enum.GetValues<Category>()];

    public static IEnumerable<object[]> Pairs() =>
        FormatCatalog.AllConversionPairs()
            .Where(p => Covered.Contains(p.Category))
            .Select(p => new object[] { p.Category, p.From, p.To });

    [SkippableTheory]
    [MemberData(nameof(Pairs))]
    public async Task Converts(Category category, string from, string to)
    {
        var resolution = RouteResolver.Resolve(FormatCatalog.GetCategory(category), from, to, Engines.Locator);
        Skip.If(!resolution.IsAvailable, $"{category} {from}→{to}: {resolution.DisabledReason}");
        string? sample = SampleFiles.For(from);
        Skip.If(sample is null, $"This machine cannot produce a {from} sample.");

        using var dir = new TempDir();
        string input = dir.Combine("amostra." + Path.GetFileName(sample).Split('.', 2)[1]);
        CopyItem(sample, input);

        var job = await Engines.ConvertAsync(input, to);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        string output = job.Result!.Outputs.Should().ContainSingle().Subject;
        Path.GetDirectoryName(output).Should().Be(dir.Path, "outputs go next to the original");
        await OutputValidator.ValidateAsync(category, from, to, input, output);
        Directory.GetFileSystemEntries(dir.Path, "*", new EnumerationOptions { AttributesToSkip = 0 }).Should().HaveCount(2, "no temporary files are left behind");
    }

    internal static void CopyItem(string source, string target)
    {
        if (Directory.Exists(source))
        {
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(source))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            }
        }
        else
        {
            File.Copy(source, target);
        }
    }

    [Fact]
    public void Every_catalog_route_has_a_converter()
    {
        var executor = Engines.Executor();
        foreach (var category in Covered)
        {
            foreach (var route in FormatCatalog.GetCategory(category).Routes)
            {
                executor.FindConverter(category, route.Name).Should().NotBeNull($"{category}/{route.Name}");
            }
        }
    }
}
