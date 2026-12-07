using System.Text.Json;
using Argent.Recognition.Isolation.Protocol;

namespace Argent.Recognition.Isolation.Export;

/// <summary>Configuration for the process-isolated export entry point.</summary>
public sealed class ExportOptions
{
    /// <summary>Absolute path to the Argent.Recognition.Worker executable. The worker owns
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

        string tempDir = Path.Combine(Path.GetTempPath(), "argent-export-" + Guid.NewGuid().ToString("N"));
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
                IsolatedProcessRunner.TryDeleteDirectory(tempDir);
        }
    }

    private async Task<IReadOnlyList<ExportStockResultDto>> RunWorkerAsync(
        ExportRequest request,
        string requestPath,
        string responsePath,
        ExchangeState state,
        CancellationToken cancellationToken)
    {
        IsolatedProcessResult run = await IsolatedProcessRunner.RunAsync(
                options.WorkerPath,
                ["--export", requestPath, "--response", responsePath],
                options.Timeout,
                options.ShutdownBudget,
                cancellationToken)
            .ConfigureAwait(false);

        if (run.Kind == IsolatedProcessOutcomeKind.StartFailed)
        {
            string reason = run.StartFailureDetail is null
                ? "export worker did not start (Process.Start returned false)"
                : $"export worker could not be started: {run.StartFailureDetail}";
            throw new ExportProtocolException(reason, Array.Empty<string>());
        }

        if (run.Kind is IsolatedProcessOutcomeKind.TimedOut or IsolatedProcessOutcomeKind.Cancelled)
        {
            bool timedOut = run.Kind == IsolatedProcessOutcomeKind.TimedOut;
            string termination = run.TerminationConfirmed
                ? "process tree termination confirmed within the shutdown budget"
                : $"termination NOT CONFIRMED within {options.ShutdownBudget.TotalSeconds:F1}s — the worker " +
                  $"may still be alive; request files retained at {Path.GetDirectoryName(responsePath)!}";
            state.WorkerMayBeAlive = run.WorkerMayBeAlive;
            string reason = (timedOut
                                ? $"export worker exceeded the {options.Timeout.TotalSeconds:F0}s timeout"
                                : "export was cancelled by the caller") + "; " + termination;
            throw new ExportProtocolException(reason + run.FormatDiagnostic(), Array.Empty<string>());
        }

        int exitCode = run.ExitCode;
        if (!File.Exists(responsePath))
        {
            string detail = exitCode switch
            {
                0 => "worker exited cleanly but wrote no response file",
                2 => "worker rejected the request (exit 2); no response written",
                _ => $"worker exited abnormally (exit code {exitCode}) before writing a response",
            };
            throw new ExportProtocolException(detail + run.FormatDiagnostic(), Array.Empty<string>());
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

    /// <summary>Tracks whether a worker whose death could not be confirmed may still hold the temp files.</summary>
    private sealed class ExchangeState
    {
        public bool WorkerMayBeAlive { get; set; }
    }
}
