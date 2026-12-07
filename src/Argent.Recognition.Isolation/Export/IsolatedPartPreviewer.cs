namespace Argent.Recognition.Isolation.Export;

/// <summary>Configuration for the process-isolated single-part preview.</summary>
public sealed class PartPreviewOptions
{
    /// <summary>Absolute path to the Argent.Recognition.Worker executable. The worker owns the
    /// OCCT native runtime in its own output directory; the parent never needs it.</summary>
    public required string WorkerPath { get; init; }

    /// <summary>
    /// Wall-clock budget for ONE part. Short on purpose: the dialog previews a row the operator just
    /// clicked, so a stuck part must become "unavailable, here is why" rather than a frozen window —
    /// unlike an export, whose budget is minutes because a batch is being written.
    /// </summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Bounded budget for confirming worker death after a timeout/cancellation.</summary>
    public TimeSpan ShutdownBudget { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// The result of one preview exchange: either a validated mesh, or the sentence a caller shows instead
/// of an empty viewport.
/// </summary>
public sealed record PartPreviewOutcome(PreviewMeshFile? File, string Reason)
{
    /// <summary>True exactly when a validated mesh is available.</summary>
    public bool IsAvailable => File is not null;

    /// <summary>The parsed body, when there is exactly one; null otherwise.</summary>
    public PreviewBodyMesh? Body =>
        File is { Stocks.Length: > 0 } file && file.Stocks[0] is { Bodies.Length: > 0 } stock
            ? stock.Bodies[0]
            : null;

    /// <summary>Triangles in the preview, 0 when unavailable.</summary>
    public int TriangleCount => File?.TriangleCount ?? 0;

    /// <summary>A preview that produced no trustworthy mesh, with the reason it did not.</summary>
    public static PartPreviewOutcome Unavailable(string reason) =>
        new(null, string.IsNullOrWhiteSpace(reason) ? "3D preview unavailable for this part" : reason);
}

/// <summary>
/// Parent-facing, process-isolated single-PART preview: ONE worker lifetime per part, launched as
/// <c>--preview &lt;part&gt; --response &lt;job.json&gt;</c>.
///
/// <para><b>Why a sibling of <see cref="IsolatedExporter"/> instead of a shared base class.</b> The
/// exchange discipline (no shell, chunked draining, timeout plus confirmed termination, atomic
/// publish) is intentionally identical, but the RESULT is different in kind: export is all-or-nothing
/// across a batch, while a preview is one part that either draws or reports why not — and never
/// throws. A dialog that a malformed part could crash would be a worse dialog than one that shows a
/// sentence, so every failure here is a <see cref="PartPreviewOutcome"/>.</para>
///
/// <para><b>Trust boundary.</b> The payload crosses as JSON and is validated by
/// <see cref="PreviewMeshJson"/> — the same reader the desktop view uses — so the parent can never
/// accept a shape the view would reject.</para>
/// </summary>
public sealed class IsolatedPartPreviewer
{
    private readonly PartPreviewOptions options;

    public IsolatedPartPreviewer(PartPreviewOptions options)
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
    /// Meshes one source part and returns its payload, or the reason it could not be meshed. Never
    /// throws for a part-level failure; a caller may draw an unavailable result and keep going.
    /// </summary>
    public async Task<PartPreviewOutcome> PreviewAsync(
        string sourcePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            return PartPreviewOutcome.Unavailable("no part file was given");
        if (!File.Exists(sourcePath))
            return PartPreviewOutcome.Unavailable($"part file not found: {sourcePath}");

        string tempDir = Path.Combine(Path.GetTempPath(), "argent-preview-" + Guid.NewGuid().ToString("N"));
        string responsePath = Path.Combine(tempDir, "preview.json");
        bool workerMayBeAlive = false;
        try
        {
            Directory.CreateDirectory(tempDir);
            var (outcome, alive) = await RunWorkerAsync(sourcePath, responsePath, cancellationToken).ConfigureAwait(false);
            workerMayBeAlive = alive;
            return outcome;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return PartPreviewOutcome.Unavailable(
                $"the preview exchange could not use its temp directory: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (!workerMayBeAlive)
                IsolatedProcessRunner.TryDeleteDirectory(tempDir);
        }
    }

    private async Task<(PartPreviewOutcome Outcome, bool WorkerMayBeAlive)> RunWorkerAsync(
        string sourcePath, string responsePath, CancellationToken cancellationToken)
    {
        IsolatedProcessResult run = await IsolatedProcessRunner.RunAsync(
                options.WorkerPath,
                ["--preview", sourcePath, "--response", responsePath],
                options.Timeout,
                options.ShutdownBudget,
                cancellationToken)
            .ConfigureAwait(false);

        if (run.Kind == IsolatedProcessOutcomeKind.StartFailed)
        {
            string reason = run.StartFailureDetail is null
                ? "the preview worker did not start"
                : $"the preview worker could not be started: {run.StartFailureDetail}";
            return (PartPreviewOutcome.Unavailable(reason), false);
        }

        if (run.Kind is IsolatedProcessOutcomeKind.TimedOut or IsolatedProcessOutcomeKind.Cancelled)
        {
            bool timedOut = run.Kind == IsolatedProcessOutcomeKind.TimedOut;
            string termination = run.TerminationConfirmed
                ? "process tree terminated"
                : $"termination NOT confirmed within {options.ShutdownBudget.TotalSeconds:F1}s — request files retained at {Path.GetDirectoryName(responsePath)!}";
            return (PartPreviewOutcome.Unavailable(
                (timedOut
                    ? $"preview exceeded the {options.Timeout.TotalSeconds:F0}s budget"
                    : "preview was cancelled") + "; " + termination + run.FormatDiagnostic()),
                run.WorkerMayBeAlive);
        }

        int exitCode = run.ExitCode;

        if (exitCode != 0 || !File.Exists(responsePath))
        {
            // The worker names its own reason on stderr; it is the operator's sentence, so it is
            // quoted unchanged rather than replaced by a generic one.
            string worker = run.StderrSnapshot is { Length: > 0 } text
                ? text.Trim()
                : exitCode == 0
                    ? "the preview worker wrote no payload"
                    : $"the preview worker exited with code {exitCode} and gave no reason";
            return (PartPreviewOutcome.Unavailable(worker), false);
        }

        long length;
        try
        {
            length = new FileInfo(responsePath).Length;
        }
        catch (IOException ex)
        {
            return (PartPreviewOutcome.Unavailable(
                $"preview payload unreadable: {ex.GetType().Name}: {ex.Message}"), false);
        }

        if (length > PreviewMeshFormat.MaxPayloadBytes)
        {
            return (PartPreviewOutcome.Unavailable(
                $"preview payload of {length} bytes exceeds the {PreviewMeshFormat.MaxPayloadBytes}-byte limit"), false);
        }

        PreviewMeshLoad load = PreviewMeshJson.Read(responsePath);
        return (load.IsAvailable
            ? new PartPreviewOutcome(load.File, string.Empty)
            : PartPreviewOutcome.Unavailable(load.Message), false);
    }
}
