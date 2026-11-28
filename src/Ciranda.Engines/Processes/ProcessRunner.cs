using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;

namespace Ciranda.Engines.Processes;

/// <summary>Options for one external process run.</summary>
public sealed class ProcessRunOptions
{
    public string? WorkingDirectory { get; init; }

    /// <summary>Hard limit for the whole run (null = none).</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>Kill the process if it prints nothing on stdout/stderr for this long (null = never).</summary>
    public TimeSpan? StallTimeout { get; init; }

    public Action<string>? OnStdoutLine { get; init; }

    public Action<string>? OnStderrLine { get; init; }

    /// <summary>Display name for error messages ("FFmpeg").</summary>
    public string EngineName { get; init; } = "processo";

    public IReadOnlyDictionary<string, string?>? Environment { get; init; }

    public Encoding OutputEncoding { get; init; } = new UTF8Encoding(false);
}

/// <summary>Exit code plus the captured output (stdout fully, stderr as a bounded tail).</summary>
public sealed record ProcessResult(int ExitCode, string Stdout, string StderrTail);

/// <summary>
/// Runs external engines safely: arguments always go through <see cref="ProcessStartInfo.ArgumentList"/>,
/// every child joins a Job Object with KILL_ON_JOB_CLOSE (nothing survives Ciranda), cancellation kills the
/// whole tree, and timeouts become human errors.
/// </summary>
public static class ProcessRunner
{
    private const int StderrTailLines = 60;

    public static async Task<ProcessResult> RunAsync(string executable, IEnumerable<string> arguments, ProcessRunOptions options, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = options.OutputEncoding,
            StandardErrorEncoding = options.OutputEncoding,
            WorkingDirectory = options.WorkingDirectory ?? Path.GetDirectoryName(executable) ?? string.Empty,
        };
        foreach (var argument in arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        if (options.Environment is not null)
        {
            foreach (var (key, value) in options.Environment)
            {
                psi.Environment[key] = value;
            }
        }

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var stdout = new StringBuilder();
        var stderr = new Queue<string>(StderrTailLines);
        long lastActivity = Environment.TickCount64;
        var outputDone = new TaskCompletionSource();
        var errorDone = new TaskCompletionSource();

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                outputDone.TrySetResult();
                return;
            }

            Interlocked.Exchange(ref lastActivity, Environment.TickCount64);
            lock (stdout)
            {
                stdout.AppendLine(e.Data);
            }

            options.OnStdoutLine?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                errorDone.TrySetResult();
                return;
            }

            Interlocked.Exchange(ref lastActivity, Environment.TickCount64);
            lock (stderr)
            {
                if (stderr.Count == StderrTailLines)
                {
                    stderr.Dequeue();
                }

                stderr.Enqueue(e.Data);
            }

            options.OnStderrLine?.Invoke(e.Data);
        };

        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new CirandaException(L.Format("Error_EngineMissing", options.EngineName), $"{executable}: {ex.Message}", inner: ex);
        }

        ChildProcessJob.Instance.Assign(process);
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutCts = options.Timeout is { } t ? new CancellationTokenSource(t) : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        bool stalled = false;
        try
        {
            var exited = process.WaitForExitAsync(linked.Token);
            if (options.StallTimeout is { } stall)
            {
                while (!exited.IsCompleted)
                {
                    await Task.WhenAny(exited, Task.Delay(1000, linked.Token)).ConfigureAwait(false);
                    if (!exited.IsCompleted && Environment.TickCount64 - Interlocked.Read(ref lastActivity) > stall.TotalMilliseconds)
                    {
                        stalled = true;
                        break;
                    }
                }
            }

            if (stalled)
            {
                Kill(process);
                throw new CirandaException(L.Format("Error_Timeout", options.EngineName), $"No output for {options.StallTimeout}.\n{Tail(stderr)}");
            }

            await exited.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            if (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new CirandaException(L.Format("Error_Timeout", options.EngineName), $"Timeout {options.Timeout}.\n{Tail(stderr)}");
            }

            throw;
        }

        // Drain the redirected streams before reading the buffers.
        await Task.WhenAll(outputDone.Task, errorDone.Task).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false);
        string stdoutText;
        lock (stdout)
        {
            stdoutText = stdout.ToString();
        }

        return new ProcessResult(process.ExitCode, stdoutText, Tail(stderr));
    }

    private static string Tail(Queue<string> stderr)
    {
        lock (stderr)
        {
            return string.Join(Environment.NewLine, stderr);
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }
}

/// <summary>
/// One Job Object for the whole app with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE: when Ciranda exits (even if it
/// crashes), Windows closes the handle and terminates every engine still running.
/// </summary>
public sealed class ChildProcessJob
{
    public static ChildProcessJob Instance { get; } = new();

    private readonly IntPtr _handle;

    private ChildProcessJob()
    {
        _handle = CreateJobObjectW(IntPtr.Zero, null);
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE },
        };
        int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, buffer, false);
            SetInformationJobObject(_handle, JobObjectExtendedLimitInformation, buffer, (uint)size);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public bool Assign(Process process)
    {
        try
        {
            return AssignProcessToJobObject(_handle, process.Handle);
        }
        catch (InvalidOperationException)
        {
            return false; // already exited
        }
    }

    /// <summary>True when <paramref name="process"/> belongs to Ciranda's job (used by tests).</summary>
    public bool Contains(Process process) => IsProcessInJob(process.Handle, _handle, out bool result) && result;

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(IntPtr processHandle, IntPtr jobHandle, out bool result);
}
