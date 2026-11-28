using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Serilog;

namespace Ciranda.App.Infrastructure;

/// <summary>
/// Test-only event stream for tools/DragHarness. Enabled with <c>--automation</c>: a named pipe broadcasts one
/// JSON object per line (probe, wheel-shown, selection, drop, cancel, job-finished). Disabled = zero cost.
/// </summary>
public sealed class AutomationChannel : IDisposable
{
    public static readonly string PipeName = $"Ciranda-Automation-{WindowsIdentity.GetCurrent().User?.Value}";

    private readonly BlockingCollection<string> _queue = new(1024);
    private readonly CancellationTokenSource _cts = new();
    private Thread? _thread;

    public bool Enabled { get; private set; }

    public void Enable()
    {
        if (Enabled)
        {
            return;
        }

        Enabled = true;
        _thread = new Thread(Pump) { IsBackground = true, Name = "Ciranda.Automation" };
        _thread.Start();
        Log.Information("Automation channel enabled on pipe {Pipe}", PipeName);
    }

    public void Publish(string eventName, object? data = null)
    {
        if (!Enabled)
        {
            return;
        }

        var payload = new Dictionary<string, object?> { ["event"] = eventName, ["t"] = Environment.TickCount64 };
        if (data is not null)
        {
            foreach (var prop in data.GetType().GetProperties())
            {
                payload[char.ToLowerInvariant(prop.Name[0]) + prop.Name[1..]] = prop.GetValue(data);
            }
        }

        _queue.TryAdd(JsonSerializer.Serialize(payload));
    }

    private void Pump()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(PipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                server.WaitForConnectionAsync(_cts.Token).GetAwaiter().GetResult();
                using var writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };
                while (server.IsConnected)
                {
                    if (_queue.TryTake(out var line, 250, _cts.Token))
                    {
                        writer.WriteLine(line);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // Client went away; wait for the next one.
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _thread?.Join(TimeSpan.FromSeconds(1));
        _cts.Dispose();
        _queue.Dispose();
    }
}
