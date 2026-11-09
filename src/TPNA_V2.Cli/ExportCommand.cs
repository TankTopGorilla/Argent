using System.Globalization;
using System.Text;
using System.Text.Json;
using TPNA_V2.Application;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Cli;

/// <summary>
/// <c>tpna export --plan &lt;plan.json&gt; --out &lt;dir&gt;</c>: one STEP file per stock.
///
/// <para><b>No re-recognition, no re-nesting.</b> The plan carries every definition's source
/// path and every placement's definition, station and planned length, so export is a
/// projection of the plan onto the isolated exporter: build the request, run one worker
/// exchange, report what it wrote. The parent never loads the CAD runtime.</para>
///
/// <para><b>Exit codes.</b> 0 = every stock written, 1 = a plan exists but at least one
/// stock failed, 2 = usage error, unreadable/invalid plan or a failed exchange.</para>
/// </summary>
public static class ExportCommand
{
    /// <summary>The machine-readable record of one export, written beside the stock files.</summary>
    public const string RecordFileName = "export.json";

    private static readonly HashSet<string> KnownOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--plan", "--out", "--worker", "--timeout", "--help",
    };

    private static readonly JsonSerializerOptions RecordOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) ||
            args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            PrintUsage();
            return 0;
        }

        try
        {
            Parse(args, out string planPath, out string outputDirectory, out string? workerPath, out TimeSpan timeout);

            // A record from an earlier run must never be mistaken for this run's output: if the
            // exchange below dies, no export.json may be left behind claiming a result set.
            DeleteStaleRecord(outputDirectory);

            ExportPlan plan = PlanDocument.Load(planPath);
            ExportRequest request = BuildRequest(plan, outputDirectory);

            var exporter = new IsolatedExporter(new ExportOptions
            {
                WorkerPath = WorkerPathResolver.Resolve(workerPath),
                Timeout = timeout,
            });

            IReadOnlyList<ExportStockResultDto> results =
                await exporter.ExportAsync(request, cancellationToken).ConfigureAwait(false);

            int written = results.Count(r =>
                string.Equals(r.Status, ExportProtocol.WrittenStatus, StringComparison.Ordinal));
            int failed = results.Count - written;

            // The record is a convenience beside the stock files; failing to write it is a
            // warning, never a failed batch, so it must not change the exit code below.
            try
            {
                WriteRecord(outputDirectory, new ExportResponse(
                    ExportProtocol.ProtocolVersion, request.CorrelationId, results.ToArray()));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("warning: could not write export.json: " + ex.Message);
            }

            foreach (ExportStockResultDto result in results)
            {
                if (!string.Equals(result.Status, ExportProtocol.WrittenStatus, StringComparison.Ordinal))
                    Console.Error.WriteLine(
                        $"stock {result.Index} ('{result.JobId}') not written: {result.FailureReason}");
            }

            Console.WriteLine($"stocks={results.Count} written={written} failed={failed} out={outputDirectory}");
            return failed == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 2;
        }
    }

    /// <summary>
    /// Projects the plan onto the export wire. The plan reader has already proven every
    /// placement names a definition with an absolute source path, so the lookups here are
    /// total; a missing one would be a reader bug, not user input.
    /// </summary>
    private static ExportRequest BuildRequest(ExportPlan plan, string outputDirectory)
    {
        var byDefinition = plan.Definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);

        ExportStockDto[] stocks = plan.Jobs
            .SelectMany(job => job.Stocks.Select(stock => new ExportStockDto(
                stock.Index,
                job.Id,
                plan.StockLengthMm,
                stock.Placements.Select(p => new ExportItemDto(
                    p.InstanceId,
                    byDefinition[p.DefinitionId].SourcePath!,
                    p.StartMm,
                    p.LengthMm)).ToArray())))
            .ToArray();

        return new ExportRequest(
            ExportProtocol.ProtocolVersion,
            Guid.NewGuid().ToString("N"),
            outputDirectory,
            stocks);
    }

    /// <summary>
    /// Deletes a record left by an earlier run before the exchange starts, so a run that dies
    /// mid-flight cannot leave a stale <c>export.json</c> looking like its result.
    /// </summary>
    private static void DeleteStaleRecord(string outputDirectory)
    {
        string path = Path.Combine(outputDirectory, RecordFileName);
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Deleting is best-effort; the write below still overwrites the file in place.
            Console.Error.WriteLine("warning: could not remove stale export.json: " + ex.Message);
        }
    }

    /// <summary>Writes the full, validated worker response beside the stock files (no BOM).</summary>
    private static void WriteRecord(string outputDirectory, ExportResponse response)
    {
        Directory.CreateDirectory(outputDirectory);

        File.WriteAllText(
            Path.Combine(outputDirectory, RecordFileName),
            BuildRecordJson(response),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// The record projection of one stock. Bounds are nullable because a failed stock carries
    /// <c>double.NaN</c> on the wire (the fail-closed sentinel), and a record that refuses to
    /// serialize would erase the exit-1 "a stock failed, reason printed" contract.
    /// </summary>
    private sealed record RecordStock(
        int Index, string JobId, string Status, string? FailureReason, string? Path,
        int PlacedCount, int SolidCount,
        double? BBoxXMin, double? BBoxXMax, double? BBoxYMin,
        double? BBoxYMax, double? BBoxZMin, double? BBoxZMax,
        string[] Warnings);

    /// <summary>
    /// Serializes the record with the same top-level shape as the wire response, but with
    /// <c>null</c> bounds for every stock that was not written.
    /// </summary>
    internal static string BuildRecordJson(ExportResponse response)
    {
        RecordStock[] stocks = response.Results.Select(r => new RecordStock(
            r.Index, r.JobId, r.Status, r.FailureReason, r.Path,
            r.PlacedCount, r.SolidCount,
            r.Status == ExportProtocol.WrittenStatus ? r.BBoxXMin : null,
            r.Status == ExportProtocol.WrittenStatus ? r.BBoxXMax : null,
            r.Status == ExportProtocol.WrittenStatus ? r.BBoxYMin : null,
            r.Status == ExportProtocol.WrittenStatus ? r.BBoxYMax : null,
            r.Status == ExportProtocol.WrittenStatus ? r.BBoxZMin : null,
            r.Status == ExportProtocol.WrittenStatus ? r.BBoxZMax : null,
            r.Warnings)).ToArray();

        return JsonSerializer.Serialize(
            new
            {
                protocolVersion = response.ProtocolVersion,
                correlationId = response.CorrelationId,
                results = stocks,
            },
            RecordOptions);
    }

    private static void Parse(
        string[] args,
        out string planPath,
        out string outputDirectory,
        out string? workerPath,
        out TimeSpan timeout)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            if (!key.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"unexpected argument '{key}'");
            if (!KnownOptions.Contains(key))
                throw new ArgumentException($"unknown option '{key}'");
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"option '{key}' needs a value");

            values[key] = args[++i];
        }

        string Required(string name) =>
            values.TryGetValue(name, out string? value)
                ? value
                : throw new ArgumentException($"missing required option {name}");

        planPath = Path.GetFullPath(Required("--plan"));
        outputDirectory = Path.GetFullPath(Required("--out"));
        workerPath = values.TryGetValue("--worker", out string? w) ? w : null;

        timeout = values.TryGetValue("--timeout", out string? t)
            ? TimeSpan.FromSeconds(double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture))
            : TimeSpan.FromMinutes(10);
    }

    internal static void PrintUsage()
    {
        Console.WriteLine(
            """
            tpna export — write one STEP file per stock from a nesting plan

              --plan <json>            plan.json written by `tpna nest` (required)
              --out <dir>              directory for the stock STEP files (required)
              --worker <exe>           export worker (default: repo Release build)
              --timeout <seconds>      worker budget for the whole exchange (default 600)

            Exit codes: 0 every stock written, 1 a stock failed, 2 usage error or failed exchange.
            """);
    }
}
