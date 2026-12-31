using System.Text;
using System.Text.Json;
using Argent.Domain.Toolpath;
using Argent.Recognition.Isolation.Export;

namespace Argent.Application;

/// <summary>What one export produced: the worker's response and the record written beside the files.</summary>
public sealed record ExportRunResult(ExportResponse Response, string RecordPath);

/// <summary>
/// One export, host-agnostic: project the plan onto the export wire, run one isolated worker
/// exchange, write the machine-readable record beside the stock files.
///
/// <para><b>No re-recognition, no re-nesting.</b> The plan carries every definition's source
/// path and every placement's definition, station and planned length, so export is a
/// projection of the plan: build the request, run one exchange, report what it wrote. The
/// parent never loads the CAD runtime.</para>
///
/// <para><b>No exit codes.</b> The host decides what a partial batch means; this service only
/// reports the response, so the CLI and the desktop cannot disagree about the export itself.</para>
/// </summary>
public static class ExportService
{
    /// <summary>The machine-readable record of one export, written beside the stock files.</summary>
    public const string RecordFileName = "export.json";

    private static readonly JsonSerializerOptions RecordOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// Loads the plan, exports every stock, writes export.json, returns the response.
    /// <para><paramref name="emitPreviewMesh"/> asks the worker for the desktop's 3D display mesh
    /// (<see cref="PreviewMeshFormat.FileName"/>). Off by default: a bench or CLI run that never
    /// opens the preview must not pay for it.</para>
    /// </summary>
    public static async Task<ExportRunResult> RunAsync(
        string planPath,
        string outputDirectory,
        string workerPath,
        TimeSpan timeout,
        CancellationToken cancellationToken = default,
        bool emitPreviewMesh = false,
        string? frameConvention = null,
        IReadOnlySet<(string JobId, int StockIndex)>? selectedStocks = null,
        string? exportFormat = null,
        LaserExportOptions? laserOptions = null)
    {
        // A record from an earlier run must never be mistaken for this run's output: if the
        // exchange below dies, no export.json may be left behind claiming a result set.
        DeleteStaleRecord(outputDirectory);

        // Same rule for the preview: an old mesh under a live folder would be drawn as this run's
        // nest. The worker republishes it at the end of a successful exchange.
        DeleteStalePreview(outputDirectory);

        ExportPlan plan = PlanDocument.Load(planPath);
        ExportRequest request = BuildRequest(
            plan, outputDirectory, emitPreviewMesh, frameConvention, selectedStocks, exportFormat, laserOptions);

        var exporter = new IsolatedExporter(new ExportOptions
        {
            WorkerPath = workerPath,
            Timeout = timeout,
        });

        IReadOnlyList<ExportStockResultDto> results =
            await exporter.ExportAsync(request, cancellationToken).ConfigureAwait(false);

        var response = new ExportResponse(
            ExportProtocol.ProtocolVersion, request.CorrelationId, results.ToArray());
        string recordPath = Path.Combine(outputDirectory, RecordFileName);
        WriteRecordBestEffort(recordPath, response);
        return new ExportRunResult(response, recordPath);
    }

    /// <summary>
    /// Projects the plan onto the export wire. The plan reader has already proven every
    /// placement names a definition with an absolute source path, so the lookups here are
    /// total; a missing one would be a reader bug, not user input.
    /// </summary>
    internal static ExportRequest BuildRequest(
        ExportPlan plan,
        string outputDirectory,
        bool emitPreviewMesh = false,
        string? frameConvention = null,
        IReadOnlySet<(string JobId, int StockIndex)>? selectedStocks = null,
        string? exportFormat = null,
        LaserExportOptions? laserOptions = null)
    {
        string? normalizedFormat = null;
        if (exportFormat is not null)
        {
            string candidate = exportFormat.Trim().ToLowerInvariant();
            if (!ExportProtocol.IsKnownFormat(candidate))
            {
                throw new ArgumentException(
                    $"unknown export format '{exportFormat}' (expected '{ExportProtocol.FormatStep}', '{ExportProtocol.FormatGCode}', or '{ExportProtocol.FormatBoth}')",
                    nameof(exportFormat));
            }

            normalizedFormat = candidate;
        }

        LaserExportConfigDto? laserConfig = null;
        if (ExportProtocol.IncludesGCode(normalizedFormat) || laserOptions is not null)
        {
            LaserExportOptions effectiveLaser = laserOptions ?? LaserExportOptions.Default;
            if (effectiveLaser.KerfMm == 0 && plan.KerfMm > 0)
                effectiveLaser = effectiveLaser with { KerfMm = plan.KerfMm };

            var laserErrors = effectiveLaser.Validate();
            if (!laserErrors.IsEmpty)
            {
                throw new ArgumentException(
                    "invalid laser export options: " + string.Join("; ", laserErrors),
                    nameof(laserOptions));
            }

            laserConfig = LaserExportConfigDto.FromDomain(effectiveLaser);
        }

        var byDefinition = plan.Definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);

        IEnumerable<ExportStockDto> query = plan.Jobs
            .SelectMany(job => job.Stocks
                .Where(stock => selectedStocks is null || selectedStocks.Contains((job.Id, stock.Index)))
                .Select(stock => new ExportStockDto(
                    stock.Index,
                    job.Id,
                    stock.StockLengthMm > 0 ? stock.StockLengthMm : plan.StockLengthMm,
                    stock.Placements.Select(p => new ExportItemDto(
                        p.InstanceId,
                        byDefinition[p.DefinitionId].SourcePath!,
                        p.StartMm,
                        p.LengthMm,
                        p.IsReversed,
                        // The overlap the exporter may grant before this item is exactly the
                        // verified negative profile advance, for a shared cut AND for a separately
                        // cut interlock ("tuck"). The partner id stays null for a tuck (the plan
                        // reader only keeps it on a verified shared boundary), so a tuck never
                        // names a common-cut partner.
                        p.ProfileAdvanceMm < 0 ? -p.ProfileAdvanceMm : 0,
                        p.RollDegrees,
                        CommonCutPartnerId: p.CommonCutPartnerId,
                        IsTailPiece: p.IsTailPiece)).ToArray(),
                    StartGapMm: plan.StartGapMm,
                    HeadTrimMm: plan.HeadTrimMm,
                    KerfMm: plan.KerfMm,
                    RightClampDeadzoneMm: plan.RightClampDeadzoneMm,
                    AllowClampTailRecovery: plan.AllowClampTailRecovery)));

        ExportStockDto[] stocks = query.ToArray();
        if (selectedStocks is not null && stocks.Length == 0)
            throw new InvalidOperationException("no stocks selected for export");

        return new ExportRequest(
            ExportProtocol.ProtocolVersion,
            Guid.NewGuid().ToString("N"),
            outputDirectory,
            stocks,
            emitPreviewMesh,
            frameConvention,
            Format: normalizedFormat,
            Laser: laserConfig);
    }

    /// <summary>
    /// Deletes a record left by an earlier run before the exchange starts, so a run that dies
    /// mid-flight cannot leave a stale <c>export.json</c> looking like its result.
    /// </summary>
    private static void DeleteStaleRecord(string outputDirectory)
    {
        DeleteStale(outputDirectory, RecordFileName, "export.json");
    }

    /// <summary>
    /// Deletes a mesh left by an earlier run, for the same reason: the view reads the folder, not
    /// the exchange, so an old payload would be drawn as this run's nest. The worker republishes it.
    /// </summary>
    private static void DeleteStalePreview(string outputDirectory)
    {
        DeleteStale(outputDirectory, PreviewMeshFormat.FileName, "preview.json");
    }

    private static void DeleteStale(string outputDirectory, string fileName, string label)
    {
        string path = Path.Combine(outputDirectory, fileName);
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Deleting is best-effort; the write below still overwrites the file in place.
            Console.Error.WriteLine($"warning: could not remove stale {label}: " + ex.Message);
        }
    }

    /// <summary>
    /// Writes the record atomically beside the stock files via a temp file rename. The record is a
    /// convenience; failing to write it is a warning, never a failed batch, so it must not fail
    /// the export.
    /// </summary>
    private static void WriteRecordBestEffort(string recordPath, ExportResponse response)
    {
        string? tempPath = null;
        try
        {
            string directory = Path.GetDirectoryName(recordPath)!;
            Directory.CreateDirectory(directory);

            tempPath = Path.Combine(
                directory,
                $"{Path.GetFileName(recordPath)}.{Guid.NewGuid():N}.tmp");

            File.WriteAllText(
                tempPath,
                BuildRecordJson(response),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            File.Move(tempPath, recordPath, overwrite: true);
            tempPath = null;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("warning: could not write export.json: " + ex.Message);
            if (tempPath is not null)
            {
                try
                {
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }
    }

    private sealed record RecordToolpathSummary(
        int ContourCount,
        int PierceCount,
        double? CutLengthMm,
        double? RapidLengthMm,
        double? EstimatedTimeSec,
        int CommonCutSavedCount,
        double? MaxBevelAngleDeg,
        string PostProcessor,
        string Kinematics,
        string RotaryAxis);

    /// <summary>
    /// The record projection of one stock. Bounds are nullable because a failed stock carries
    /// <c>double.NaN</c> on the wire (the fail-closed sentinel), and a record that refuses to
    /// serialize would erase the "a stock failed, reason printed" contract.
    /// </summary>
    private sealed record RecordStock(
        int Index, string JobId, string Status, string? FailureReason, string? Path,
        int PlacedCount, int SolidCount,
        double? BBoxXMin, double? BBoxXMax, double? BBoxYMin,
        double? BBoxYMax, double? BBoxZMin, double? BBoxZMax,
        string[] Warnings,
        string? GCodePath,
        string? ToolpathJsonPath,
        RecordToolpathSummary? ToolpathSummary);

    private static double? FiniteOrNull(double value) => double.IsFinite(value) ? value : null;

    /// <summary>
    /// Serializes the record with the same top-level shape as the wire response, but with
    /// <c>null</c> bounds for every stock that was not written.
    /// </summary>
    internal static string BuildRecordJson(ExportResponse response)
    {
        RecordStock[] stocks = response.Results.Select(r => new RecordStock(
            r.Index, r.JobId, r.Status, r.FailureReason, r.Path,
            r.PlacedCount, r.SolidCount,
            r.Status == ExportProtocol.WrittenStatus ? FiniteOrNull(r.BBoxXMin) : null,
            r.Status == ExportProtocol.WrittenStatus ? FiniteOrNull(r.BBoxXMax) : null,
            r.Status == ExportProtocol.WrittenStatus ? FiniteOrNull(r.BBoxYMin) : null,
            r.Status == ExportProtocol.WrittenStatus ? FiniteOrNull(r.BBoxYMax) : null,
            r.Status == ExportProtocol.WrittenStatus ? FiniteOrNull(r.BBoxZMin) : null,
            r.Status == ExportProtocol.WrittenStatus ? FiniteOrNull(r.BBoxZMax) : null,
            r.Warnings,
            r.GCodePath,
            r.ToolpathJsonPath,
            r.ToolpathSummary is { } summary
                ? new RecordToolpathSummary(
                    summary.ContourCount,
                    summary.PierceCount,
                    FiniteOrNull(summary.CutLengthMm),
                    FiniteOrNull(summary.RapidLengthMm),
                    FiniteOrNull(summary.EstimatedTimeSec),
                    summary.CommonCutSavedCount,
                    FiniteOrNull(summary.MaxBevelAngleDeg),
                    summary.PostProcessor,
                    summary.Kinematics,
                    summary.RotaryAxis)
                : null)).ToArray();

        return JsonSerializer.Serialize(
            new
            {
                protocolVersion = response.ProtocolVersion,
                correlationId = response.CorrelationId,
                results = stocks,
            },
            RecordOptions);
    }
}
