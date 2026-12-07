using System.Text.Json;
using Argent.Recognition.Isolation.Protocol;

namespace Argent.Recognition.Isolation.Export;

/// <summary>Configuration for the process-isolated multi-body assembly splitter.</summary>
public sealed class AssemblySplitOptions
{
    /// <summary>Absolute path to the Argent.Recognition.Worker executable.</summary>
    public required string WorkerPath { get; init; }

    /// <summary>Wall-clock budget for one assembly split exchange.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Bounded budget for confirming worker death after a timeout/cancellation.</summary>
    public TimeSpan ShutdownBudget { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Parent-facing, process-isolated STEP/IGES assembly splitter: ONE worker lifetime per
/// assembly file, launched as <c>--split-assembly &lt;req.json&gt; --response &lt;resp.json&gt;</c>.
///
/// <para>Uses the same hardened isolation discipline as <see cref="IsolatedExporter"/> and
/// <see cref="IsolatedPartPreviewer"/>: no shell, chunked stdout/stderr draining, timeout +
/// cancellation with process-tree termination and bounded exit confirmation, atomic response
/// reads, and strict output-directory containment checks on every reported part file.</para>
/// </summary>
public sealed class IsolatedAssemblySplitter
{
    private readonly AssemblySplitOptions options;

    public IsolatedAssemblySplitter(AssemblySplitOptions options)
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
    /// Splits one multi-body STEP/IGES file into deduplicated single-solid STEP files inside
    /// <paramref name="outputDirectory"/>. Returns a failed <see cref="AssemblySplitResponse"/>
    /// (with <c>Succeeded == false</c> and a clear <c>FailureReason</c>) on any validation,
    /// worker, timeout, or geometry failure.
    /// </summary>
    public async Task<AssemblySplitResponse> SplitAsync(
        string sourcePath,
        string outputDirectory,
        CancellationToken ct = default)
    {
        string correlationId = Guid.NewGuid().ToString("N");
        AssemblySplitResponse Failed(string reason) => new(
            AssemblySplitProtocol.ProtocolVersion,
            correlationId,
            Succeeded: false,
            TotalSolids: 0,
            Parts: Array.Empty<SplitPartDto>(),
            FailureReason: reason);

        if (string.IsNullOrWhiteSpace(sourcePath))
            return Failed("source assembly path is empty");
        if (!Path.IsPathFullyQualified(sourcePath))
            return Failed($"source assembly path '{sourcePath}' is not absolute");
        if (!File.Exists(sourcePath))
            return Failed($"source assembly file not found: {sourcePath}");

        if (string.IsNullOrWhiteSpace(outputDirectory))
            return Failed("output directory is empty");
        if (!Path.IsPathFullyQualified(outputDirectory))
            return Failed($"output directory '{outputDirectory}' is not absolute");

        try
        {
            Directory.CreateDirectory(outputDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Failed($"output directory '{outputDirectory}' could not be created: {ex.GetType().Name}: {ex.Message}");
        }

        var request = new AssemblySplitRequest(
            AssemblySplitProtocol.ProtocolVersion,
            correlationId,
            sourcePath,
            outputDirectory);

        string tempDir = Path.Combine(Path.GetTempPath(), "argent-split-" + Guid.NewGuid().ToString("N"));
        var state = new ExchangeState();
        try
        {
            Directory.CreateDirectory(tempDir);
            string requestPath = Path.Combine(tempDir, "request.json");
            string responsePath = Path.Combine(tempDir, "response.json");

            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(request, RecognitionProtocol.SharedOptions);
            if (payload.Length > AssemblySplitProtocol.MaxRequestBytes)
            {
                return Failed(FormattableString.Invariant(
                    $"staged split request of {payload.Length} bytes exceeds MaxRequestBytes ({AssemblySplitProtocol.MaxRequestBytes})"));
            }

            File.WriteAllBytes(requestPath, payload);
            return await RunWorkerAsync(request, requestPath, responsePath, state, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed($"assembly split exchange could not use its temp directory: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (!state.WorkerMayBeAlive)
                IsolatedProcessRunner.TryDeleteDirectory(tempDir);
        }
    }

    private async Task<AssemblySplitResponse> RunWorkerAsync(
        AssemblySplitRequest request,
        string requestPath,
        string responsePath,
        ExchangeState state,
        CancellationToken cancellationToken)
    {
        AssemblySplitResponse Failed(string reason) => new(
            AssemblySplitProtocol.ProtocolVersion,
            request.CorrelationId,
            Succeeded: false,
            TotalSolids: 0,
            Parts: Array.Empty<SplitPartDto>(),
            FailureReason: reason);

        IsolatedProcessResult run = await IsolatedProcessRunner.RunAsync(
                options.WorkerPath,
                ["--split-assembly", requestPath, "--response", responsePath],
                options.Timeout,
                options.ShutdownBudget,
                cancellationToken)
            .ConfigureAwait(false);

        if (run.Kind == IsolatedProcessOutcomeKind.StartFailed)
        {
            string reason = run.StartFailureDetail is null
                ? "assembly split worker did not start (Process.Start returned false)"
                : $"assembly split worker could not be started: {run.StartFailureDetail}";
            return Failed(reason);
        }

        if (run.Kind is IsolatedProcessOutcomeKind.TimedOut or IsolatedProcessOutcomeKind.Cancelled)
        {
            bool timedOut = run.Kind == IsolatedProcessOutcomeKind.TimedOut;
            string termination = run.TerminationConfirmed
                ? "process tree termination confirmed within the shutdown budget"
                : FormattableString.Invariant(
                    $"termination NOT CONFIRMED within {options.ShutdownBudget.TotalSeconds:F1}s — the worker may still be alive; request files retained at {Path.GetDirectoryName(responsePath)!}");
            state.WorkerMayBeAlive = run.WorkerMayBeAlive;
            string reason = (timedOut
                                ? FormattableString.Invariant($"assembly split worker exceeded the {options.Timeout.TotalSeconds:F0}s timeout")
                                : "assembly split was cancelled by the caller") + "; " + termination;
            return Failed(reason + run.FormatDiagnostic());
        }

        int exitCode = run.ExitCode;
        if (!File.Exists(responsePath))
        {
            string detail = exitCode switch
            {
                0 => "assembly split worker exited cleanly but wrote no response file",
                2 => "assembly split worker rejected the request (exit 2); no response written",
                _ => FormattableString.Invariant($"assembly split worker exited abnormally (exit code {exitCode}) before writing a response"),
            };
            return Failed(detail + run.FormatDiagnostic());
        }

        long length;
        try
        {
            length = new FileInfo(responsePath).Length;
        }
        catch (IOException ex)
        {
            return Failed($"assembly split response file unreadable: {ex.GetType().Name}: {ex.Message}");
        }

        if (length > AssemblySplitProtocol.MaxResponseBytes)
        {
            return Failed(FormattableString.Invariant(
                $"assembly split response of {length} bytes exceeds MaxResponseBytes ({AssemblySplitProtocol.MaxResponseBytes})"));
        }

        AssemblySplitResponse? response;
        try
        {
            response = JsonSerializer.Deserialize<AssemblySplitResponse>(
                File.ReadAllBytes(responsePath), RecognitionProtocol.SharedOptions);
        }
        catch (JsonException ex)
        {
            return Failed($"assembly split response was not valid JSON: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed($"assembly split response file unreadable: {ex.GetType().Name}: {ex.Message}");
        }

        string? validationError = ValidateResponse(request, response);
        if (validationError is not null)
            return Failed($"assembly split response failed validation: {validationError}");

        return response!;
    }

    internal static string? ValidateResponse(AssemblySplitRequest request, AssemblySplitResponse? response)
    {
        if (response is null)
            return "response is null";
        if (response.ProtocolVersion != AssemblySplitProtocol.ProtocolVersion)
            return FormattableString.Invariant(
                $"protocol version {response.ProtocolVersion} is not {AssemblySplitProtocol.ProtocolVersion}");
        if (!string.Equals(response.CorrelationId, request.CorrelationId, StringComparison.Ordinal))
            return "correlation id does not match the request";
        if (response.Parts is null)
            return "response carries a null parts array";

        if (!response.Succeeded)
            return null;

        if (response.TotalSolids <= 0)
            return FormattableString.Invariant($"succeeded response reported TotalSolids={response.TotalSolids}");
        if (response.Parts.Length == 0)
            return "succeeded response reported 0 parts";

        int quantitySum = 0;
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < response.Parts.Length; i++)
        {
            SplitPartDto? part = response.Parts[i];
            if (part is null)
                return FormattableString.Invariant($"parts[{i}] is null");
            if (string.IsNullOrWhiteSpace(part.Name))
                return FormattableString.Invariant($"parts[{i}] has an empty name");
            if (part.Quantity <= 0)
                return FormattableString.Invariant($"parts[{i}] ('{part.Name}') has non-positive quantity {part.Quantity}");
            if (!double.IsFinite(part.VolumeMm3) || part.VolumeMm3 <= 0)
                return FormattableString.Invariant($"parts[{i}] ('{part.Name}') has invalid volume {part.VolumeMm3}");
            if (!double.IsFinite(part.SurfaceAreaMm2) || part.SurfaceAreaMm2 <= 0)
                return FormattableString.Invariant($"parts[{i}] ('{part.Name}') has invalid surface area {part.SurfaceAreaMm2}");
            if (!double.IsFinite(part.LengthApproxMm) || part.LengthApproxMm <= 0)
                return FormattableString.Invariant($"parts[{i}] ('{part.Name}') has invalid approximate length {part.LengthApproxMm}");

            if (string.IsNullOrWhiteSpace(part.OutputPath) || !IsInsideDirectory(request.OutputDirectory, part.OutputPath))
                return FormattableString.Invariant($"parts[{i}] ('{part.Name}') path '{part.OutputPath}' is outside output directory");
            if (!seenPaths.Add(part.OutputPath))
                return FormattableString.Invariant($"parts[{i}] ('{part.Name}') duplicates output path '{part.OutputPath}'");
            if (!File.Exists(part.OutputPath) || FileLength(part.OutputPath) is not > 0)
                return FormattableString.Invariant($"parts[{i}] ('{part.Name}') file '{part.OutputPath}' is missing or empty");

            quantitySum += part.Quantity;
        }

        if (quantitySum != response.TotalSolids)
        {
            return FormattableString.Invariant(
                $"sum of part quantities ({quantitySum}) does not equal TotalSolids ({response.TotalSolids})");
        }

        return null;
    }

    private static long? FileLength(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsInsideDirectory(string directory, string candidate)
    {
        try
        {
            string root = Path.GetFullPath(directory);
            if (!root.EndsWith(Path.DirectorySeparatorChar))
                root += Path.DirectorySeparatorChar;

            string full = Path.GetFullPath(candidate);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
                                       or PathTooLongException or IOException)
        {
            return false;
        }
    }

    private sealed class ExchangeState
    {
        public bool WorkerMayBeAlive { get; set; }
    }
}
