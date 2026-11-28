namespace Ciranda.Engines.Documents;

/// <summary>
/// A short, ASCII-only scratch folder (%TEMP%\ciranda\xxxxxxxx). Office, LibreOffice and Pandoc get copies of the
/// input there, so long paths, emoji and odd characters never reach them; results are then moved into the
/// atomic output. Deleted on dispose.
/// </summary>
public sealed class WorkDir : IDisposable
{
    public WorkDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ciranda", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    /// <summary>Copies the input as "in.&lt;ext&gt;" (directories such as RTFD bundles are copied recursively).</summary>
    public string Stage(string input, string extension)
    {
        string target = File("in." + extension.TrimStart('.'));
        if (Directory.Exists(input))
        {
            CopyDirectory(input, target);
        }
        else
        {
            System.IO.File.Copy(input, target, overwrite: true);
        }

        return target;
    }

    public void Dispose()
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }

                return;
            }
            catch (IOException)
            {
                Thread.Sleep(200 * (i + 1)); // Office may still hold a handle for a moment after Quit
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(200 * (i + 1));
            }
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            System.IO.File.Copy(file, System.IO.Path.Combine(target, System.IO.Path.GetFileName(file)), overwrite: true);
        }

        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(dir, System.IO.Path.Combine(target, System.IO.Path.GetFileName(dir)));
        }
    }
}
