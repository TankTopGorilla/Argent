using System.Diagnostics;
using System.Text;
using System.Text.Json;
using TPNA_V2.Recognition.Isolation.Protocol;

namespace TPNA_V2.Recognition.Isolation.Export;

/// <summary>Configuration for the process-isolated export entry point.</summary>
public sealed class ExportOptions
{
    /// <summary>Absolute path to the TPNA_V2.Recognition.Worker executable. The worker owns
    /// the OCCT native runtime in its own output directory; the parent never needs it.</summary>
    public required string WorkerPath { get; init; }

    /// <summary>Wall-clock budget for one export exchange (import + measure + write).</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Bounded budget for confirming worker death after a timeout/cancellation.</summary>
    public TimeSpan ShutdownBudget { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Parent-facing, process-isolated STEP export: ONE worker lifetime per request.
///
/// <para><b>Lifecycle.</b> Validate the request → create the output directory (parent-side,
/// so the worker never picks a location) → stage a versioned request file in a temp
/// directory → start the worker WITHOUT a shell (arguments as a list) → drain stdout/stderr
/// in fixed-size chunks (never line-assembled, so a native flood cannot deadlock the
/// parent) → wait with timeout + <see cref="CancellationToken"/> → on expiry kill the whole
/// process tree and confirm the exit within <see cref="ExportOptions.ShutdownBudget"/> →
/// read, size-check, parse and structurally validate the response → return the validated
/// results. The temp directory is removed afterwards unless a worker may still be alive.</para>
///
/// <para><b>Trust boundary.</b> The parent trusts nothing the worker says about a file: a
/// "Written" result must carry a path inside the requested output directory, counts equal to
/// the request's placement count and a real bbox interval (see
/// <see cref="ExportValidator.ValidateResponse"/>). Any violation, crash, timeout or
/// cancellation throws <see cref="ExportProtocolException"/> — partial results are never
/// returned, so a caller can never mistake a half-finished batch for a finished one.</para>
///
/// <para><b>Why a sibling of the recognizer rather than a shared base class.</b> The two
/// wrappers differ in their arguments, outcome model and failure semantics (the recognizer
/// maps worker-level failures onto per-part statuses; export is all-or-nothing). Sharing the
/// launch/drain code would require refactoring the recognizer, which is out of scope for
/// this task; the process discipline itself is intentionally identical.</para>
/// </summary>
public sealed class IsolatedExporter
{
    private const int DrainChunkBytes = 4096;
    private const int StderrRetentionChars = 4096;

    private readonly ExportOptions options;

    public IsolatedExporter(ExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.WorkerPath))
            throw new ArgumentException("WorkerPath is required.", nameof(options));
        if (options.Timeout <= TimeSpan.Zero)
            throw new ArgumentException("Timeout must be positive.", nameof(options));
        if (options.ShutdownBudget <= TimeSpan.Zero)
            throw new ArgumentException("ShutdownBudget must be positive.", nameof(options));
        this.options = options;
    }

    /// <summary>
    /// Runs one export exchange and returns the validated per-stock results, in the worker's
    /// order. Throws <see cref="ExportProtocolException"/> when the exchange produced no
    /// trustworthy result set; never returns a partial batch.
    /// </summary>
    public async Task<IReadOnlyList<ExportStockResultDto>> ExportAsync(
        ExportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The parent owns the output location. Create it BEFORE validation (the contract
        // requires an existing directory) so a path problem is a parent-side error rather
        // than a worker failure — and never create anything for a path that is not absolute.
        if (!string.IsNullOrWhiteSpace(request.OutputDirectory) &&
            Path.IsPathFullyQualified(request.OutputDirectory))
        {
            try
            {
                Directory.CreateDirectory(request.OutputDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new ExportProtocolException(
                    $"output directory '{request.OutputDirectory}' could not be created: " +
                    $"{ex.GetType().Name}: {ex.Message}",
                    Array.Empty<string>());
            }
        }

        var requestViolations = ExportValidator.Validate(request);
        if (!requestViolations.IsEmpty)
            throw new ExportProtocolException("export request is invalid", requestViolations);

        string tempDir = Path.Combine(Path.GetTempPath(), "tpna-export-" + Guid.NewGuid().ToString("N"));
        var state = new ExchangeState();
        try
        {
            Directory.CreateDirectory(tempDir);
            string requestPath = Path.Combine(tempDir, "request.json");
            string responsePath = Path.Combine(tempDir, "response.json");

            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(request,
                RecognitionProtocol.SharedOptions);
            if (payload.Length > ExportProtocol.MaxRequestBytes)
            {
                throw new ExportProtocolException(
                    $"staged request of {payload.Length} bytes exceeds MaxRequestBytes " +
                    $"({ExportProtocol.MaxRequestBytes})",
                    Array.Empty<string>());
            }

            File.WriteAllBytes(requestPath, payload);
            return await RunWorkerAsync(request, requestPath, responsePath, state, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ExportProtocolException(
                $"export exchange could not use its temp directory: {ex.GetType().Name}: {ex.Message}",
                Array.Empty<string>());
        }
        finally
        {
            if (!state.WorkerMayBeAlive)
                TryDeleteDirectory(tempDir);
        }
    }

    private async Task<IReadOnlyList<ExportStockResultDto>> RunWorkerAsync(
        ExportRequest request,
        string requestPath,
        string responsePath,
        ExchangeState state,
        CancellationToken cancellationToken)
    {
        var stderr = new BoundedTail(StderrRetentionChars);

        var startInfo = new ProcessStartInfo
        {
            FileName = options.WorkerPath,
            UseShellExecute = false,   // NEVER a shell: arguments travel as list elements
            CreateNoWindow = true,
            RedirectStandardOutput = true,   // drained continuously — a native flood can
            RedirectStandardError = true,    // never fill a pipe and deadlock either side
        };
        startInfo.ArgumentList.Add("--export");
        startInfo.ArgumentList.Add(requestPath);
        startInfo.ArgumentList.Add("--response");
        startInfo.ArgumentList.Add(responsePath);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                throw new ExportProtocolException(
                    "export worker did not start (Process.Start returned false)", Array.Empty<string>());
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new ExportProtocolException(
                $"export worker could not be started: {ex.GetType().Name}: {ex.Message}", Array.Empty<string>());
        }

        Task drainOut = DrainAsync(process.StandardOutput.BaseStream, sink: null);
        Task drainErr = DrainAsync(process.StandardError.BaseStream, stderr);

        bool timedOut = false, cancelled = false, terminationConfirmed = false;
        using (var timeoutCts = new CancellationTokenSource(options.Timeout))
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
                terminationConfirmed = AttemptTerminate(process);
            }
        }

        // Bounded drain completion: after a real exit the pipes reach EOF promptly; if the
        // worker survived, wait at most the shutdown budget and keep what was retained.
        await Task.WhenAny(Task.WhenAll(drainOut, drainErr), Task.Delay(options.ShutdownBudget))
            .ConfigureAwait(false);

        if (timedOut || cancelled)
        {
            string termination = terminationConfirmed
                ? "process tree termination confirmed within the shutdown budget"
                : $"termination NOT CONFIRMED within {options.ShutdownBudget.TotalSeconds:F1}s — the worker " +
                  $"may still be alive; request files retained at {Path.GetDirectoryName(responsePath)!}";
            state.WorkerMayBeAlive = !terminationConfirmed;
            string reason = (timedOut
                                ? $"export worker exceeded the {options.Timeout.TotalSeconds:F0}s timeout"
                                : "export was cancelled by the caller") + "; " + termination;
            throw new ExportProtocolException(reason + Diagnostic(stderr), Array.Empty<string>());
        }

        int exitCode = process.ExitCode;
        if (!File.Exists(responsePath))
        {
            string detail = exitCode switch
            {
                0 => "worker exited cleanly but wrote no response file",
                2 => "worker rejected the request (exit 2); no response written",
                _ => $"worker exited abnormally (exit code {exitCode}) before writing a response",
            };
            throw new ExportProtocolException(detail + Diagnostic(stderr), Array.Empty<string>());
        }

        long length;
        try
        {
            length = new FileInfo(responsePath).Length;
        }
        catch (IOException ex)
        {
            throw new ExportProtocolException(
                $"response file unreadable: {ex.GetType().Name}: {ex.Message}", Array.Empty<string>());
        }

        if (length > ExportProtocol.MaxResponseBytes)
        {
            throw new ExportProtocolException(
                $"response of {length} bytes exceeds MaxResponseBytes ({ExportProtocol.MaxResponseBytes})",
                Array.Empty<string>());
        }

        ExportResponse? response;
        try
        {
            response = JsonSerializer.Deserialize<ExportResponse>(
                File.ReadAllBytes(responsePath), RecognitionProtocol.SharedOptions);
        }
        catch (JsonException ex)
        {
            throw new ExportProtocolException(
                $"response was not valid JSON: {ex.Message}", Array.Empty<string>());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ExportProtocolException(
                $"response file unreadable: {ex.GetType().Name}: {ex.Message}", Array.Empty<string>());
        }

        var violations = ExportValidator.ValidateResponse(request, response);
        if (!violations.IsEmpty)
            throw new ExportProtocolException("export response failed validation", violations);

        return response!.Results;
    }

    /// <summary>
    /// Kill step + bounded confirmation. Returns true only when the exit was actually
    /// OBSERVED within the shutdown budget; a refused kill is reported, never hidden.
    /// </summary>
    private bool AttemptTerminate(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Exited between the check and the kill — the confirmation below decides.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Kill refused — the bounded confirmation below decides.
        }

        try
        {
            return process.WaitForExit(Math.Max(1, (int)options.ShutdownBudget.TotalMilliseconds));
        }
        catch (InvalidOperationException)
        {
            return true;   // already exited
        }
    }

    /// <summary>
    /// Drains one redirected stream in fixed-size chunks. Never assembles lines (a huge
    /// unterminated line cannot accumulate), never blocks the child, and only swallows
    /// teardown races.
    /// </summary>
    private static async Task DrainAsync(Stream stream, BoundedTail? sink)
    {
        byte[] buffer = new byte[DrainChunkBytes];
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false)) > 0)
                sink?.AppendChunk(Encoding.UTF8.GetString(buffer, 0, read));
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException)
        {
            // Process/pipe teardown raced the read — diagnostics only.
        }
    }

    private static string Diagnostic(BoundedTail stderr) =>
        stderr.Snapshot() is { Length: > 0 } text ? " | worker output: " + text : string.Empty;

    private static void TryDeleteDirectory(string path)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when (attempt < 2 && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(50);   // the worker may still be releasing handles
            }
            catch (Exception)
            {
                return;             // temp-only contents; never fail the caller over cleanup
            }
        }
    }

    /// <summary>Tracks whether a worker whose death could not be confirmed may still hold the temp files.</summary>
    private sealed class ExchangeState
    {
        public bool WorkerMayBeAlive { get; set; }
    }

    /// <summary>Keeps only the tail of a stream for diagnostics; never blocks the reader.</summary>
    private sealed class BoundedTail
    {
        private readonly object gate = new();
        private readonly int limit;
        private string tail = string.Empty;
        private long totalChars;

        public BoundedTail(int limit) => this.limit = limit;

        public void AppendChunk(string chunk)
        {
            lock (gate)
            {
                totalChars += chunk.Length;
                tail += chunk;
                if (tail.Length > limit) tail = tail[^limit..];
            }
        }

        public string? Snapshot()
        {
            lock (gate)
            {
                if (totalChars == 0) return null;
                return totalChars <= tail.Length ? tail.Trim() : $"… {tail.Trim()} ({totalChars} chars total)";
            }
        }
    }
}
