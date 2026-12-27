using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Argent.Domain.Toolpath;
using Argent.Geometry;
using Argent.Geometry.Export;
using Argent.Recognition.Isolation.Export;
using Argent.Recognition.Isolation.Protocol;

namespace Argent.Recognition.Worker;

/// <summary>
/// Child-process entry point for the isolated STEP export. All OCCT work — import, measure,
/// transform, compound, STEP write — happens in this process; a native fault kills only this
/// worker and the parent's <c>IsolatedExporter</c> reports a failed exchange.
///
/// <para><b>Launch contract</b> (the parent starts this executable WITHOUT a shell, arguments
/// as a list):</para>
/// <list type="bullet">
/// <item><c>--export &lt;request.json&gt; --response &lt;response.json&gt;</c> — absolute paths.</item>
/// <item>Exit 0: a validated response file was published atomically.</item>
/// <item>Exit 2: the request was missing/unreadable/out-of-contract, or the response would
/// exceed its size limit — NO response file, so the parent fails the whole batch.</item>
/// <item>Any other exit: abnormal fault — NO response file.</item>
/// </list>
///
/// <para><b>Native runtime.</b> OcctSharp's own build targets place its 62 native DLLs in
/// <c>occt/</c> next to this executable, and the wrapper resolves them itself - there is no
/// hand-written native loader and no DLL directory registration in this process any more.</para>
/// </summary>
internal static class ExportEntry
{
    public static int Run(string requestPath, string responsePath)
    {
        if (string.IsNullOrEmpty(requestPath) || string.IsNullOrEmpty(responsePath))
        {
            Console.Error.WriteLine("usage: --export <request.json> --response <response.json>");
            return 2;
        }

        ExportRequest? request;
        try
        {
            var info = new FileInfo(requestPath);
            if (!info.Exists || info.Length == 0 || info.Length > ExportProtocol.MaxRequestBytes)
            {
                Console.Error.WriteLine("export request file missing, empty, or over MaxRequestBytes");
                return 2;
            }

            request = JsonSerializer.Deserialize<ExportRequest>(
                File.ReadAllBytes(requestPath), RecognitionProtocol.SharedOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"export request unreadable: {ex.GetType().Name}: {ex.Message}");
            return 2;
        }

        ImmutableArray<string> violations = ExportValidator.Validate(request);
        if (!violations.IsEmpty)
        {
            Console.Error.WriteLine("export request failed contract validation: " +
                                    string.Join("; ", violations));
            return 2;
        }

        ExportResponse response = RunStocks(request!);

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(response, RecognitionProtocol.SharedOptions);
        if (payload.Length > ExportProtocol.MaxResponseBytes)
        {
            Console.Error.WriteLine(
                $"export response of {payload.Length} bytes exceeds MaxResponseBytes " +
                $"({ExportProtocol.MaxResponseBytes})");
            return 2;
        }

        // Publish atomically: a torn write never lands under the final name.
        string tempPath = responsePath + ".tmp";
        File.WriteAllBytes(tempPath, payload);
        File.Move(tempPath, responsePath, overwrite: true);
        return 0;
    }

    /// <summary>The OCCT-bearing half: one stock per requested stock (STEP and/or laser G-code), fail-closed per stock.</summary>
    private static ExportResponse RunStocks(ExportRequest request)
    {
        Directory.CreateDirectory(request.OutputDirectory);

        string exportFormat = request.Format ?? ExportProtocol.FormatStep;
        bool includesGCode = ExportProtocol.IncludesGCode(exportFormat);
        LaserExportOptions? baseLaserOptions = null;

        if (request.Laser is not null)
        {
            if (!request.Laser.TryToDomain(out LaserExportOptions parsedLaser, out string? laserErr))
            {
                var badResults = new ExportStockResultDto[request.Stocks.Length];
                for (int s = 0; s < request.Stocks.Length; s++)
                {
                    ExportStockDto stock = request.Stocks[s];
                    badResults[s] = new ExportStockResultDto(
                        stock.Index, stock.JobId, ExportProtocol.FailedStatus,
                        $"invalid laser configuration: {laserErr}", null,
                        0, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
                        Array.Empty<string>());
                }

                return new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId, badResults);
            }

            baseLaserOptions = parsedLaser;
        }

        var results = new ExportStockResultDto[request.Stocks.Length];

        // The display mesh is collected only when the request asked for it, so an unflagged export
        // pays nothing. One entry per stock that was actually written: a failed stock has no bodies.
        List<PreviewStockMesh>? preview = request.EmitPreviewMesh ? new List<PreviewStockMesh>() : null;

        for (int s = 0; s < request.Stocks.Length; s++)
        {
            ExportStockDto stock = request.Stocks[s];
            string stem = $"{Sanitize(stock.JobId)}_{stock.Index:000}";
            string stepPath = Path.Combine(request.OutputDirectory, stem + ".step");
            string gcodePath = Path.Combine(request.OutputDirectory, stem + ".nc");
            string toolpathJsonPath = Path.Combine(request.OutputDirectory, stem + ".toolpath.json");

            try
            {
                var items = new List<ExportPartInput>(stock.Items.Length);
                foreach (ExportItemDto item in stock.Items)
                    items.Add(new ExportPartInput(
                        item.InstanceId,
                        item.SourcePath,
                        item.StartMm,
                        item.ExpectedLengthMm,
                        item.IsReversed,
                        item.AllowedOverlapBeforeMm,
                        item.RollDegrees,
                        item.CommonCutPartnerId,
                        item.IsTailPiece));

                LaserExportOptions? stockLaserOptions = baseLaserOptions;
                if (includesGCode)
                {
                    LaserExportOptions effective = baseLaserOptions ?? LaserExportOptions.Default;
                    if (effective.KerfMm == 0.0 && stock.KerfMm > 0.0)
                        effective = effective with { KerfMm = stock.KerfMm };
                    stockLaserOptions = effective;
                }

                ExportStockOutcome outcome = PartExporter.WriteStock(
                    stock.Index, stock.JobId, stepPath, items, stock.StockLengthMm,
                    emitMesh: request.EmitPreviewMesh,
                    frameConvention: request.FrameConvention,
                    exportFormat: exportFormat,
                    laserOptions: stockLaserOptions,
                    gcodePath: gcodePath,
                    toolpathJsonPath: toolpathJsonPath,
                    startGapMm: stock.StartGapMm,
                    headTrimMm: stock.HeadTrimMm,
                    kerfMm: stock.KerfMm,
                    rightClampDeadzoneMm: stock.RightClampDeadzoneMm,
                    allowClampTailRecovery: stock.AllowClampTailRecovery);
                results[s] = ToWire(outcome);

                if (preview is not null && !outcome.MeshBodies.IsDefaultOrEmpty)
                {
                    string displayFileName = Path.GetFileName(outcome.Path ?? outcome.GCodePath ?? stepPath);
                    preview.Add(new PreviewStockMesh(
                        stock.JobId,
                        stock.Index,
                        displayFileName,
                        stock.StockLengthMm,
                        outcome.MeshBodies.ToArray()));
                }
            }
            catch (Exception ex)
            {
                // Managed failure inside one stock must not lose the rest of the batch — but
                // it must also never leave a plausible-looking file behind.
                DeleteStockArtifactsQuietly(stepPath, gcodePath, toolpathJsonPath);
                results[s] = new ExportStockResultDto(
                    stock.Index, stock.JobId, ExportProtocol.FailedStatus,
                    $"export threw {ex.GetType().Name}: {ex.Message}", null,
                    0, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
                    Array.Empty<string>());
            }
        }

        if (request.EmitPreviewMesh)
        {
            PublishPreview(request.OutputDirectory, preview ?? new List<PreviewStockMesh>());
        }

        return new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId, results);
    }

    /// <summary>
    /// Writes <see cref="PreviewMeshFormat.FileName"/> for the desktop's 3D view, atomically. The
    /// preview is a convenience beside the deliverable: a failure is reported on stderr and never
    /// fails the exchange, because every STEP file on disk is already correct.
    ///
    /// <para>A request for a mesh that produced nothing DELETES any earlier payload, so the desktop
    /// can never draw an old nest under this run's name.</para>
    /// </summary>
    private static void PublishPreview(string outputDirectory, List<PreviewStockMesh> stocks)
    {
        string path = Path.Combine(outputDirectory, PreviewMeshFormat.FileName);

        if (stocks.Count == 0)
        {
            DeleteQuietly(path);
            Console.Error.WriteLine("preview: no stock produced a display mesh; no preview.json written");
            return;
        }

        var file = PreviewMeshFile.Create(stocks.ToArray());
        if (PreviewMeshJson.TryWriteAtomic(path, file, out long bytes, out string? error))
        {
            Console.WriteLine(
                $"preview: {bytes} bytes, stocks={stocks.Count}, bodies={file.BodyCount}, " +
                $"triangles={file.TriangleCount}, out={path}");
            return;
        }

        Console.Error.WriteLine($"preview: preview.json not written: {error}");
        DeleteQuietly(path);
    }

    private static ExportStockResultDto ToWire(ExportStockOutcome outcome) =>
        new(
            outcome.Index,
            outcome.JobId,
            outcome.Status,
            outcome.FailureReason,
            outcome.Path,
            outcome.PlacedCount,
            outcome.SolidCount,
            outcome.BBoxXMin, outcome.BBoxXMax,
            outcome.BBoxYMin, outcome.BBoxYMax,
            outcome.BBoxZMin, outcome.BBoxZMax,
            outcome.Warnings.IsDefault ? Array.Empty<string>() : outcome.Warnings.ToArray(),
            outcome.GCodePath,
            outcome.ToolpathJsonPath,
            outcome.ToolpathSummary);

    /// <summary>
    /// File-name component safe on every Windows target: <c>[A-Za-z0-9._-]</c> only, runs of
    /// replaced characters collapsed to a single underscore. An all-replaced job id falls back
    /// to <c>job</c> so the file name is never empty.
    /// </summary>
    internal static string Sanitize(string jobId)
    {
        var builder = new StringBuilder(jobId.Length);
        bool lastReplaced = false;
        foreach (char c in jobId)
        {
            bool allowed = c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9')
                           or '.' or '_' or '-';
            if (allowed)
            {
                builder.Append(c);
                lastReplaced = false;
            }
            else if (!lastReplaced)
            {
                builder.Append('_');
                lastReplaced = true;
            }
        }

        string sanitized = builder.ToString().Trim('_', '.');
        return sanitized.Length == 0 ? "job" : sanitized;
    }

    private static void DeleteStockArtifactsQuietly(string stepPath, string gcodePath, string toolpathJsonPath)
    {
        DeleteQuietly(stepPath + ".tmp");
        DeleteQuietly(stepPath);
        DeleteQuietly(gcodePath + ".tmp");
        DeleteQuietly(gcodePath);
        DeleteQuietly(toolpathJsonPath + ".tmp");
        DeleteQuietly(toolpathJsonPath);
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup; the stock is reported failed either way.
        }
    }
}
