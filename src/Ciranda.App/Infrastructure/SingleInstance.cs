using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Ciranda.App.Infrastructure;

/// <summary>
/// One Ciranda per user session: a named mutex decides who is primary, and a named pipe forwards the
/// command line of later launches ("Abrir na Ciranda", or just opening the app again) to the primary.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private static readonly string UserId = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
    private static readonly string MutexName = $@"Local\Ciranda-{UserId}";
    private static readonly string PipeName = $"Ciranda-{UserId}";

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();

    /// <summary>Fixed-name mutex the installer checks (AppMutex) to ask for Ciranda to be closed first.</summary>
    public const string InstallerMutexName = "CirandaRunning";

    private readonly Mutex _installerMutex = new(initiallyOwned: false, InstallerMutexName);

    private SingleInstance(Mutex mutex) => _mutex = mutex;

    /// <summary>Returns the primary-instance guard, or null when another instance already runs.</summary>
    public static SingleInstance? TryAcquire()
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (createdNew)
        {
            return new SingleInstance(mutex);
        }

        try
        {
            // The previous owner may have crashed without releasing it.
            if (mutex.WaitOne(0))
            {
                return new SingleInstance(mutex);
            }
        }
        catch (AbandonedMutexException)
        {
            return new SingleInstance(mutex);
        }

        mutex.Dispose();
        return null;
    }

    /// <summary>Sends the arguments to the primary instance. Returns false if it did not answer.</summary>
    public static bool SendToPrimary(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(args));
            client.Write(payload);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Starts listening for forwarded command lines; <paramref name="onMessage"/> runs on a background thread.</summary>
    public void StartServer(Action<string[]> onMessage)
    {
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var ms = new MemoryStream();
                    await server.CopyToAsync(ms, token).ConfigureAwait(false);
                    var args = JsonSerializer.Deserialize<string[]>(ms.ToArray()) ?? [];
                    onMessage(args);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                    Serilog.Log.Warning(ex, "Single-instance pipe message ignored");
                }
            }
        }, token);
    }

    public void Dispose()
    {
        _installerMutex.Dispose();
        _cts.Cancel();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
        }

        _mutex.Dispose();
        _cts.Dispose();
    }
}
