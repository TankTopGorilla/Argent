using System.Diagnostics;
using System.Text;

namespace Argent.Recognition.Isolation;

internal enum IsolatedProcessOutcomeKind
{
    Exited,
    StartFailed,
    TimedOut,
    Cancelled,
}

internal readonly record struct IsolatedProcessResult(
    IsolatedProcessOutcomeKind Kind,
    int ExitCode,
    bool TerminationConfirmed,
    string? StartFailureDetail,
    string? StderrSnapshot)
{
    public bool WorkerMayBeAlive =>
        (Kind is IsolatedProcessOutcomeKind.TimedOut or IsolatedProcessOutcomeKind.Cancelled) &&
        !TerminationConfirmed;

    public string FormatDiagnostic() =>
        StderrSnapshot is { Length: > 0 } text ? " | worker output: " + text : string.Empty;
}

/// <summary>
/// Shared process-isolation runner used by recognition, export, preview, and assembly-split
/// parent wrappers. Enforces a single hardened lifecycle across all four IPC boundaries:
/// <list type="bullet">
/// <item>No shell (<see cref="ProcessStartInfo.UseShellExecute"/> is false; arguments travel
/// via <see cref="ProcessStartInfo.ArgumentList"/>).</item>
/// <item>Fixed-chunk stdout/stderr draining (no line assembly — an unterminated native flood
/// can never fill a pipe or grow unbounded).</item>
/// <item>Bounded head+tail diagnostic retention.</item>
/// <item>Timeout + cancellation with whole-process-tree kill and bounded shutdown confirmation.</item>
/// <item>Retry-on-delete temp-directory cleanup that callers skip whenever
/// <see cref="IsolatedProcessResult.WorkerMayBeAlive"/> is true.</item>
/// </list>
/// </summary>
internal static class IsolatedProcessRunner
{
    internal const int StreamRetentionChars = 4096;
    private const int DrainChunkBytes = 4096;

    public static async Task<IsolatedProcessResult> RunAsync(
        string workerPath,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        TimeSpan shutdownBudget,
        CancellationToken cancellationToken,
        Func<Process, bool>? terminateOverride = null,
        bool captureStdout = false)
    {
        var stdout = captureStdout ? new BoundedOutputCollector(StreamRetentionChars) : null;
        var stderr = new BoundedOutputCollector(StreamRetentionChars);

        var startInfo = new ProcessStartInfo
        {
            FileName = workerPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in arguments)
            startInfo.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                return new IsolatedProcessResult(
                    IsolatedProcessOutcomeKind.StartFailed,
                    ExitCode: -1,
                    TerminationConfirmed: true,
                    StartFailureDetail: null,
                    StderrSnapshot: null);
        }
        catch (Exception ex)
        {
            return new IsolatedProcessResult(
                IsolatedProcessOutcomeKind.StartFailed,
                ExitCode: -1,
                TerminationConfirmed: true,
                StartFailureDetail: $"{ex.GetType().Name}: {ex.Message}",
                StderrSnapshot: null);
        }

        Task drainOut = DrainAsync(process.StandardOutput.BaseStream, stdout);
        Task drainErr = DrainAsync(process.StandardError.BaseStream, stderr);

        // Precedence (exactly ONE classification per call, decided after a single await):
        // cancellation observed during the wait wins over timeout; timeout wins over exit/response.
        bool timedOut = false, cancelled = false, terminationConfirmed = false;
        using (var timeoutCts = new CancellationTokenSource(timeout))
        using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token))
        {
            try
            {
                await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancelled = cancellationToken.IsCancellationRequested;
                timedOut = !cancelled;
                terminationConfirmed = AttemptTerminate(process, shutdownBudget, terminateOverride);
            }
        }

        await Task.WhenAny(Task.WhenAll(drainOut, drainErr), Task.Delay(shutdownBudget))
            .ConfigureAwait(false);

        if (cancelled)
        {
            return new IsolatedProcessResult(
                IsolatedProcessOutcomeKind.Cancelled,
                ExitCode: -1,
                TerminationConfirmed: terminationConfirmed,
                StartFailureDetail: null,
                StderrSnapshot: stderr.Snapshot());
        }

        if (timedOut)
        {
            return new IsolatedProcessResult(
                IsolatedProcessOutcomeKind.TimedOut,
                ExitCode: -1,
                TerminationConfirmed: terminationConfirmed,
                StartFailureDetail: null,
                StderrSnapshot: stderr.Snapshot());
        }

        return new IsolatedProcessResult(
            IsolatedProcessOutcomeKind.Exited,
            ExitCode: process.ExitCode,
            TerminationConfirmed: true,
            StartFailureDetail: null,
            StderrSnapshot: stderr.Snapshot());
    }

    /// <summary>
    /// Best-effort temp directory cleanup with brief retries for handles still winding down
    /// right after worker exit. Never call when <see cref="IsolatedProcessResult.WorkerMayBeAlive"/> is true.
    /// </summary>
    public static void TryDeleteDirectory(string path)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when (attempt < 2 &&
                                       (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(50);
            }
            catch (Exception)
            {
                return;
            }
        }
    }

    private static bool AttemptTerminate(
        Process process,
        TimeSpan shutdownBudget,
        Func<Process, bool>? terminateOverride)
    {
        try
        {
            if (!process.HasExited)
            {
                if (terminateOverride is not null)
                    terminateOverride(process);
                else
                    process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Exited between the check and the kill — confirmation below still decides.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Kill refused — bounded confirmation below still decides.
        }

        try
        {
            return process.WaitForExit(Math.Max(1, (int)shutdownBudget.TotalMilliseconds));
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private static async Task DrainAsync(Stream stream, BoundedOutputCollector? collector)
    {
        byte[] buffer = new byte[DrainChunkBytes];
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false)) > 0)
                collector?.AppendChunk(Encoding.UTF8.GetString(buffer, 0, read));
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException)
        {
            // Process/pipe teardown raced the read — keep retained diagnostics.
        }
    }

    /// <summary>
    /// Receives drain chunks unconditionally — reading never blocks or throws — while retaining
    /// only a bounded head+tail copy (plus the true total char count) for diagnostics.
    /// </summary>
    internal sealed class BoundedOutputCollector
    {
        private readonly object gate = new();
        private readonly int limit;
        private string head = string.Empty;
        private string tail = string.Empty;
        private long totalChars;

        public BoundedOutputCollector(int limit = StreamRetentionChars) => this.limit = limit;

        public void AppendChunk(string chunk)
        {
            lock (gate)
            {
                totalChars += chunk.Length;
                if (head.Length < limit)
                    head = Cut(head + chunk, fromEnd: false);
                tail = Cut(tail + chunk, fromEnd: true);
            }
        }

        public string? Snapshot()
        {
            lock (gate)
            {
                if (totalChars == 0)
                    return null;
                return totalChars <= head.Length
                    ? head.Trim()
                    : $"{head.Trim()} … {tail.Trim()} ({totalChars} chars total)";
            }
        }

        private string Cut(string s, bool fromEnd) =>
            s.Length <= limit
                ? s
                : fromEnd ? s[^limit..] : s[..limit];
    }
}
