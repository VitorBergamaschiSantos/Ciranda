using System.Globalization;
using Ciranda.Core.Catalog;
using Ciranda.Core.Engines;

namespace Ciranda.Core.Tests;

/// <summary>Engine availability double: everything available unless listed as missing.</summary>
internal sealed class FakeEngines(params EngineId[] missing) : IEngineAvailability
{
    public EngineStatus GetStatus(EngineId id) =>
        missing.Contains(id) ? new EngineStatus(id, EngineState.Missing) : new EngineStatus(id, id.IsBuiltIn() ? EngineState.BuiltIn : EngineState.System);
}

/// <summary>Switches the UI culture for the duration of a test.</summary>
internal sealed class CultureScope : IDisposable
{
    private readonly CultureInfo _ui = CultureInfo.CurrentUICulture;
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public CultureScope(string name)
    {
        CultureInfo.CurrentUICulture = new CultureInfo(name);
        CultureInfo.CurrentCulture = new CultureInfo(name);
    }

    public void Dispose()
    {
        CultureInfo.CurrentUICulture = _ui;
        CultureInfo.CurrentCulture = _culture;
    }
}

/// <summary>A fresh temporary directory deleted at the end of the test.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ciranda-tests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name, string content = "x")
    {
        string p = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllText(p, content);
        return p;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
