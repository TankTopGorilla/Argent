using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;
using TPNA_V2.Recognition.Isolation.Protocol;

namespace TPNA_V2.Recognition.Isolation;

/// <summary>Configuration for the process-isolated recognition entry point.</summary>
public sealed class IsolatedRecognitionOptions
{
    /// <summary>Absolute path to the TPNA_V2.Recognition.Worker executable (production) or a
    /// controlled stand-in (tests). The worker carries its own OCCT native runtime in its
    /// own output directory — nothing OCCT-related is ever required by the parent.</summary>
    public required string WorkerPath { get; init; }

    /// <summary>Wall-clock budget for one worker request. On expiry the worker process tree
    /// is terminated and awaited, and every input reports <see cref="RecognitionStatus.WorkerTimeout"/>
    /// — never a geometry verdict.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Separate, bounded SHUTDOWN budget: after a timeout/cancellation the parent gives the
    /// worker this long to die (kill issued + exit observed) before reporting that
    /// termination could NOT be confirmed. Stream-drain waits after process exit are
    /// bounded by it as well. Never unbounded — the caller can always make progress.
    /// </summary>
    public TimeSpan ShutdownBudget { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// The parent-facing, process-isolated recognition entry point: a narrow request/response
/// boundary around the existing CAD-to-domain pipeline (one worker lifetime per request —
/// deliberately no pool and no parallel-execution framework).
///
/// <para><b>Lifecycle.</b> Stage a versioned request file → start the worker without a shell
/// (arguments as a list) → drain its stdout/stderr in fixed-size chunks (no line assembly;
/// a native flood can never deadlock the parent) → wait with timeout +
/// <see cref="CancellationToken"/> → on timeout/cancel terminate the process tree and
/// confirm exit within the separate, bounded <see cref="IsolatedRecognitionOptions.ShutdownBudget"/>
/// (reporting explicitly when confirmation fails) → classify the outcome:
/// validated response / ProtocolFailed / WorkerCrashed / WorkerTimeout / WorkerCancelled /
/// WorkerStartFailed. Temp files are removed best-effort afterwards — and deliberately
/// RETAINED while a worker may still be alive.</para>
///
/// <para><b>Trust boundary (documented per requirement).</b> Structural RESPONSE VALIDATION
/// happens in <c>Protocol.ResponseValidator</c> (version, correlation id, exact expected
/// input-id set, payload shape, size limits). AUTHORIZED CONSTRUCTION of domain contour
/// evidence — the only place a <c>ContourIdentity</c> is ever minted — happens afterwards,
/// parent-side, in <see cref="ContourEvidence.Assign"/> + <see cref="DomainMapper.ToOutcome"/>
/// below, from the measured profile arrays carried as evidence. Nothing from the wire is
/// ever treated as a pre-verified identity string, and OCCT types never appear in any
/// parent-facing contract.</para>
///
/// <para><b>Failure semantics.</b> Every non-success path reports its status for ALL inputs
/// (batch-level classification — a request either answered for its inputs or none of it
/// did; inputs are never silently dropped). Failed requests produce no group-ready
/// definitions, and a worker/runtime/protocol failure is never reported as evidence that a
/// part's geometry is invalid.</para>
/// </summary>
public sealed class IsolatedPartRecognizer
{
    internal const int StreamRetentionChars = 4096;
    private const int DrainChunkBytes = 4096;
    private readonly IsolatedRecognitionOptions options;

    // ---- Narrow test seam: the KILL step of shutdown. Production always kills the whole
    // process tree; a test may substitute a controlled refusal to exercise the
    // unconfirmed-termination reporting path WITHOUT leaving a real orphan behind (such a
    // test captures the Process from the seam and is responsible for reaping it itself).
    internal Func<Process, bool>? TerminateOverride { get; set; }

    public IsolatedPartRecognizer(IsolatedRecognitionOptions options)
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
    /// Runs one isolated recognition request for the given parts and returns one outcome per
    /// input, in input order. Never throws for worker-side failures: crashes, timeouts,
    /// cancellation, protocol violations and start failures are reported as their explicit
    /// <see cref="RecognitionStatus"/> values. Throws only for caller contract violations
    /// (null arguments, invalid options set at construction).
    /// </summary>
    public async Task<IReadOnlyList<RecognitionOutcome>> RecognizeBatchAsync(
        IReadOnlyList<(PartDefinitionId Id, string Name, string Path)> parts,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0)
            return Array.Empty<RecognitionOutcome>();

        if (cancellationToken.IsCancellationRequested)
            return BatchFailure(parts, RecognitionStatus.WorkerCancelled,
                "recognition was cancelled before the worker was started");

        // Caller contract: request ids must be unique BEFORE anything is staged or the
        // worker is launched — duplicates would make response-id matching ambiguous.
        // Duplicates throw ArgumentException (a caller programming error), so no worker
        // process is ever spawned for an invalid request.
        var uniqueIds = new HashSet<string>(StringComparer.Ordinal);
        foreach ((PartDefinitionId id, string _, string _) in parts)
        {
            if (!uniqueIds.Add(id.Value))
                throw new ArgumentException(
                    $"Duplicate part-definition id '{id.Value}' — request ids must be unique; no worker was launched.",
                    nameof(parts));
        }

        string correlationId = Guid.NewGuid().ToString("N");
        string tempDir = Path.Combine(Path.GetTempPath(), "tpna-iso-" + correlationId);
        bool workerMayBeAlive = false;
        try
        {
            Directory.CreateDirectory(tempDir);
            string requestPath = Path.Combine(tempDir, "request.json");
            string responsePath = Path.Combine(tempDir, "response.json");

            var request = new RecognitionRequest(
                RecognitionProtocol.ProtocolVersion,
                correlationId,
                parts.Select(p => new PartRequestInput(p.Id.Value, p.Name, p.Path)).ToArray());
            byte[] requestPayload =
                JsonSerializer.SerializeToUtf8Bytes(request, RecognitionProtocol.SharedOptions);
            if (requestPayload.Length > RecognitionProtocol.MaxRequestBytes)
                return BatchFailure(parts, RecognitionStatus.EnvironmentFailed,
                    $"staged request of {requestPayload.Length} bytes exceeds MaxRequestBytes " +
                    $"({RecognitionProtocol.MaxRequestBytes}) — parent-side staging failure");

            File.WriteAllBytes(requestPath, requestPayload);
            var (outcomes, alive) = await RunWorkerAsync(
                    parts, requestPath, responsePath, correlationId, cancellationToken)
                .ConfigureAwait(false);
            workerMayBeAlive = alive;
            return outcomes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BatchFailure(parts, RecognitionStatus.EnvironmentFailed,
                $"parent could not stage request/response files: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            // Never delete files a still-running worker may be using: if termination could
            // NOT be confirmed, the temp directory is deliberately retained and the
            // outcome's reason states the retained path.
            if (!workerMayBeAlive)
                TryDeleteDirectory(tempDir);
        }
    }

    private async Task<(IReadOnlyList<RecognitionOutcome> Outcomes, bool WorkerMayBeAlive)> RunWorkerAsync(
        IReadOnlyList<(PartDefinitionId Id, string Name, string Path)> parts,
        string requestPath,
        string responsePath,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var stdout = new OutputCollector();
        var stderr = new OutputCollector();

        var startInfo = new ProcessStartInfo
        {
            FileName = options.WorkerPath,
            UseShellExecute = false,   // NEVER a shell: arguments travel as list elements
            CreateNoWindow = true,
            RedirectStandardOutput = true,   // drained continuously — a chatty/native flood
            RedirectStandardError = true,    // can never fill a pipe and deadlock the parent
        };
        startInfo.ArgumentList.Add("--request");
        startInfo.ArgumentList.Add(requestPath);
        startInfo.ArgumentList.Add("--response");
        startInfo.ArgumentList.Add(responsePath);

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
                return (BatchFailure(parts, RecognitionStatus.WorkerStartFailed,
                    "worker process did not start (Process.Start returned false)"), false);
        }
        catch (Exception ex)
        {
            return (BatchFailure(parts, RecognitionStatus.WorkerStartFailed,
                $"worker process could not be started: {ex.GetType().Name}: {ex.Message}"), false);
        }

        // Fixed-size CHUNK drain (not BeginOutputReadLine): no line assembly at all, so an
        // arbitrarily large unterminated line flows through in DrainChunkBytes pieces
        // instead of accumulating unbounded inside the reader; the pipe is always emptied.
        // Retention of diagnostics is bounded separately inside the collector.
        Task drainOut = DrainAsync(process.StandardOutput.BaseStream, stdout);
        Task drainErr = DrainAsync(process.StandardError.BaseStream, stderr);

        // Precedence (exactly ONE classification per call, decided after a single await):
        // cancellation observed during the wait wins over timeout (checked first below);
        // timeout wins over exit/response classification; a process that exits before any
        // token fires is classified by its exit/response. The flags are set only inside
        // this one catch block, so there is no double-classification race even when the
        // process exits while cancellation is being delivered.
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
                terminationConfirmed = AttemptTerminate(process);   // kill + BOUNDED confirm
            }
        }

        // Bounded stream-drain completion: after a real exit the pipes reach EOF promptly;
        // if the worker survived (kill refused) we wait at most the shutdown budget and
        // then proceed with whatever diagnostics were retained — never an unbounded wait.
        await AwaitDrainAsync(drainOut, drainErr).ConfigureAwait(false);

        if (timedOut || cancelled)
        {
            string termination = terminationConfirmed
                ? "process tree termination confirmed within the shutdown budget"
                : $"termination NOT CONFIRMED within {options.ShutdownBudget.TotalSeconds:F1}s — the worker " +
                  $"process may still be alive; request files retained at {Path.GetDirectoryName(responsePath)!}";
            string reason = timedOut
                ? $"worker exceeded the {options.Timeout.TotalSeconds:F0}s timeout; {termination}"
                : $"recognition was cancelled by the caller; {termination}";
            RecognitionStatus status = timedOut
                ? RecognitionStatus.WorkerTimeout
                : RecognitionStatus.WorkerCancelled;
            return (BatchFailure(parts, status, reason + Diagnostic(stderr)), !terminationConfirmed);
        }

        int exitCode = process.ExitCode;

        if (!File.Exists(responsePath))
        {
            // Classification contract: exit 0 without a response is a protocol slip, exit 2
            // is the worker's documented request/response contract failure, anything else is
            // an abnormal fault (native AV included — it never reaches managed code).
            if (exitCode == 0)
                return (BatchFailure(parts, RecognitionStatus.ProtocolFailed,
                    "worker exited cleanly but wrote no response file" + Diagnostic(stderr)), false);
            if (exitCode == 2)
                return (BatchFailure(parts, RecognitionStatus.ProtocolFailed,
                    "worker could not read/parse the request or fit the response (exit 2); no response written" +
                    Diagnostic(stderr)), false);
            return (BatchFailure(parts, RecognitionStatus.WorkerCrashed,
                $"worker exited abnormally (exit code {exitCode}) before writing a response" +
                Diagnostic(stderr)), false);
        }

        // ---- EXPLICIT response-then-abnormal-exit policy: a present response file is
        // always validated and the validation result decides — even when the worker exited
        // abnormally afterwards. Retaining fully validated evidence is the documented
        // policy; the abnormal exit code and stderr are preserved below as execution
        // diagnostics on every outcome (the execution is never presented as clean).
        // An invalid/torn response fails closed (ProtocolFailed) regardless of exit code.
        long length;
        try
        {
            length = new FileInfo(responsePath).Length;
        }
        catch (IOException ex)
        {
            return (BatchFailure(parts, RecognitionStatus.ProtocolFailed,
                $"response file unreadable: {ex.GetType().Name}: {ex.Message}"), false);
        }

        if (length > RecognitionProtocol.MaxResponseBytes)
            return (BatchFailure(parts, RecognitionStatus.ProtocolFailed,
                $"response of {length} bytes exceeds MaxResponseBytes ({RecognitionProtocol.MaxResponseBytes})"), false);

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(responsePath);
        }
        catch (IOException ex)
        {
            return (BatchFailure(parts, RecognitionStatus.ProtocolFailed,
                $"response file unreadable: {ex.GetType().Name}: {ex.Message}"), false);
        }

        ProtocolValidationResult validation = ResponseValidator.Validate(
            bytes, correlationId, parts.Select(p => p.Id.Value));
        if (!validation.IsSuccess)
            return (BatchFailure(parts, RecognitionStatus.ProtocolFailed,
                "response failed protocol validation: " +
                string.Join("; ", validation.Failures.Select(f => $"{f.Code}: {f.Message}"))), false);

        // Execution diagnostics for the response-then-abnormal-exit policy (see above):
        // retained evidence, but the abnormal exit is never presented as clean.
        List<string>? execDiagnostics = null;
        if (exitCode != 0)
        {
            execDiagnostics = new List<string>
            {
                $"exec: worker exited abnormally (exit code {exitCode}) after publishing this " +
                "response — retained under the documented response-then-abnormal-exit policy " +
                "(execution diagnostic, not a geometry verdict)",
            };
            string? stderrTail = stderr.Snapshot();
            if (stderrTail is not null)
                execDiagnostics.Add("exec stderr: " + stderrTail);
        }

        var response = JsonSerializer.Deserialize<RecognitionResponse>(bytes, RecognitionProtocol.SharedOptions)!;
        try
        {
            return (MapValidated(parts, response.Results, execDiagnostics), false);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException
                                       or InvalidCastException or ArgumentException)
        {
            // Narrow defensive boundary: expected malformed-data/conversion failures turn
            // into ProtocolFailed for the WHOLE batch (never group-ready). Unrelated
            // programming defects (NullReferenceException, NotImplementedException, …) are
            // deliberately NOT caught here and still surface loudly as bugs.
            return (BatchFailure(parts, RecognitionStatus.ProtocolFailed,
                $"response could not be mapped to domain objects: {ex.GetType().Name}: {ex.Message}"), false);
        }
    }

    /// <summary>
    /// Validated response → outcomes. THIS is where authorized construction occurs: raw
    /// observations are reconstructed from validated structural evidence, then
    /// <see cref="ContourEvidence.Assign"/> mints each part's identity from its own measured
    /// profile arrays (parent-side, never from a wire-supplied identity), then
    /// <see cref="DomainMapper.ToOutcome"/> produces the group-ready definition or the
    /// fail-closed review reason.
    /// </summary>
    private static IReadOnlyList<RecognitionOutcome> MapValidated(
        IReadOnlyList<(PartDefinitionId Id, string Name, string Path)> parts,
        PartRecognitionResult[] results,
        IReadOnlyList<string>? execDiagnostics)
    {
        var byId = new Dictionary<string, PartRecognitionResult>(StringComparer.Ordinal);
        foreach (PartRecognitionResult r in results)
            byId[r.PartDefinitionId] = r;   // validator guarantees no duplicates

        var observations = new List<PartObservation>(parts.Count);
        foreach (var (id, name, path) in parts)
        {
            _ = name;
            PartObservation obs = byId.TryGetValue(id.Value, out PartRecognitionResult? r)
                ? WireObservations.ToObservation(r)
                // The validator already proved the id sets are equal, so this branch is
                // unreachable; kept as fail-closed defense (never a silent drop).
                : new PartObservation(path, FormatOf(path), RecognitionStatus.ProtocolFailed,
                    "validated response did not contain this input id", null, null, null,
                    false, null, null, ImmutableArray<string>.Empty);

            // Preserve execution diagnostics (abnormal exit after a valid response) as
            // evidence on every outcome — the run is never presented as clean.
            if (execDiagnostics is { Count: > 0 })
                obs = obs with { Evidence = obs.Evidence.AddRange(execDiagnostics) };

            observations.Add(obs);
        }

        ImmutableArray<PartObservation> assigned = ContourEvidence.Assign(observations);

        var outcomes = new List<RecognitionOutcome>(parts.Count);
        for (int i = 0; i < parts.Count; i++)
            outcomes.Add(DomainMapper.ToOutcome(assigned[i], parts[i].Id, parts[i].Name));
        return outcomes;
    }

    /// <summary>All inputs report the same batch-level non-success status. The outcome's
    /// definition is always null (never group-ready) and the review reason carries the
    /// status + evidence — never a claim about the part's geometry.</summary>
    private static IReadOnlyList<RecognitionOutcome> BatchFailure(
        IReadOnlyList<(PartDefinitionId Id, string Name, string Path)> parts,
        RecognitionStatus status,
        string reason)
    {
        var outcomes = new List<RecognitionOutcome>(parts.Count);
        foreach (var (id, name, path) in parts)
        {
            var observation = new PartObservation(path, FormatOf(path), status, reason,
                null, null, null, false, null, null, ImmutableArray.Create(reason));
            outcomes.Add(DomainMapper.ToOutcome(observation, id, name));
        }
        return outcomes;
    }

    private static string FormatOf(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".igs" or ".iges" ? "IGES" : "STEP";

    private static string Diagnostic(OutputCollector stderr) =>
        stderr.Snapshot() is { Length: > 0 } s ? " | worker output: " + s : string.Empty;

    /// <summary>
    /// Kill step + bounded confirmation. Returns TRUE only when process exit was actually
    /// OBSERVED within the shutdown budget — the sole basis on which callers may claim
    /// "terminated". A refused/failed kill never blocks: the bounded wait decides, and a
    /// false result is reported explicitly (never hidden).
    /// </summary>
    private bool AttemptTerminate(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                // Issuance is advisory (and test-seam replaceable); confirmation below is
                // authoritative — an exit that raced the kill still confirms.
                if (TerminateOverride is not null)
                    TerminateOverride(process);
                else
                    process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Exited between the check and the kill — confirmation still decides.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Kill refused — confirmation below decides (bounded, never unbounded).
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
    /// unterminated line cannot accumulate), never blocks the child (the pipe is always
    /// emptied), and swallows only teardown races (stream disposed while reading).
    /// </summary>
    private static async Task DrainAsync(Stream stream, OutputCollector collector)
    {
        byte[] buffer = new byte[DrainChunkBytes];
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false)) > 0)
                collector.AppendChunk(System.Text.Encoding.UTF8.GetString(buffer, 0, read));
        }
        catch (ObjectDisposedException)
        {
            // Process/pipe teardown raced the read — diagnostics only, nothing to do.
        }
        catch (InvalidOperationException)
        {
            // Same teardown race (stream already closed).
        }
        catch (IOException)
        {
            // Pipe torn down mid-read (worker still alive case) — keep retained diagnostics.
        }
    }

    /// <summary>
    /// Waits for both drains to complete — bounded by the shutdown budget, never
    /// unbounded. If the worker survived (kill refused) the drains may not finish; we
    /// proceed with the diagnostics retained so far.
    /// </summary>
    private async Task AwaitDrainAsync(Task drainOut, Task drainErr)
    {
        await Task.WhenAny(
            Task.WhenAll(drainOut, drainErr),
            Task.Delay(options.ShutdownBudget)).ConfigureAwait(false);
    }

    private static void TryDeleteDirectory(string path)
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
                Thread.Sleep(50);   // the worker may still be releasing handles
            }
            catch (Exception)
            {
                return;             // temp-only contents; never fail the caller over cleanup
            }
        }
    }

    /// <summary>
    /// Receives drain chunks unconditionally — reading never blocks or throws, so a
    /// stderr/stdout flood (line-terminated or not) can never fill the pipe and deadlock
    /// the parent — while retaining only a bounded head+tail copy (plus the true total)
    /// for diagnostics. Internal so the retention bound is directly testable.
    /// </summary>
    internal sealed class OutputCollector
    {
        private readonly object gate = new();
        private string head = string.Empty;
        private string tail = string.Empty;
        private long totalChars;

        public void AppendChunk(string chunk)
        {
            lock (gate)
            {
                totalChars += chunk.Length;
                if (head.Length < StreamRetentionChars)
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

        private static string Cut(string s, bool fromEnd) =>
            s.Length <= StreamRetentionChars
                ? s
                : fromEnd ? s[^StreamRetentionChars..] : s[..StreamRetentionChars];
    }
}
