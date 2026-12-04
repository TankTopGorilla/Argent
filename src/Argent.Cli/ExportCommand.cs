using System.Globalization;
using Argent.Application;
using Argent.Recognition.Isolation.Export;

namespace Argent.Cli;

/// <summary>
/// <c>argent export --plan &lt;plan.json&gt; --out &lt;dir&gt;</c>: one STEP file per stock.
///
/// <para><b>A host shell only.</b> Parsing, the exit codes and the human summary belong to the
/// CLI; loading the plan, the worker exchange and the record belong to
/// <see cref="ExportService"/>, so the desktop host can run the same export.</para>
///
/// <para><b>Exit codes.</b> 0 = every stock written, 1 = a plan exists but at least one
/// stock failed, 2 = usage error, unreadable/invalid plan or a failed exchange.</para>
/// </summary>
public static class ExportCommand
{
    private static readonly HashSet<string> KnownOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--plan", "--out", "--worker", "--timeout", "--preview-mesh", "--frame", "--stock", "--help",
    };

    /// <summary>
    /// Options that take no value. They are recorded as "true" so the parser's one shape covers
    /// both kinds.
    /// </summary>
    private static readonly HashSet<string> SwitchOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--preview-mesh",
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
            Parse(
                args,
                out string planPath,
                out string outputDirectory,
                out string? workerPath,
                out TimeSpan timeout,
                out bool previewMesh,
                out string? frameConvention,
                out IReadOnlySet<(string JobId, int StockIndex)>? selectedStocks);

            ExportRunResult run = await ExportService.RunAsync(
                planPath,
                outputDirectory,
                WorkerPathResolver.Resolve(workerPath),
                timeout,
                cancellationToken,
                emitPreviewMesh: previewMesh,
                frameConvention: frameConvention,
                selectedStocks: selectedStocks).ConfigureAwait(false);

            int written = run.Response.Results.Count(r =>
                string.Equals(r.Status, ExportProtocol.WrittenStatus, StringComparison.Ordinal));
            int failed = run.Response.Results.Length - written;

            foreach (ExportStockResultDto result in run.Response.Results)
            {
                if (!string.Equals(result.Status, ExportProtocol.WrittenStatus, StringComparison.Ordinal))
                    Console.Error.WriteLine(
                        $"stock {result.Index} ('{result.JobId}') not written: {result.FailureReason}");
            }

            Console.WriteLine(
                $"stocks={run.Response.Results.Length} written={written} failed={failed} out={outputDirectory}");
            return failed == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 2;
        }
    }

    internal static void Parse(
        string[] args,
        out string planPath,
        out string outputDirectory,
        out string? workerPath,
        out TimeSpan timeout,
        out bool previewMesh,
        out string? frameConvention,
        out IReadOnlySet<(string JobId, int StockIndex)>? selectedStocks)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        HashSet<(string JobId, int StockIndex)>? stocks = null;

        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            if (!key.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"unexpected argument '{key}'");
            if (!KnownOptions.Contains(key))
                throw new ArgumentException($"unknown option '{key}'");

            if (SwitchOptions.Contains(key))
            {
                values[key] = "true";
                continue;
            }

            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"option '{key}' needs a value");

            string val = args[++i];
            if (string.Equals(key, "--stock", StringComparison.OrdinalIgnoreCase))
            {
                stocks ??= new HashSet<(string JobId, int StockIndex)>();
                stocks.Add(ParseStockSelector(val));
            }
            else
            {
                values[key] = val;
            }
        }

        string Required(string name) =>
            values.TryGetValue(name, out string? value)
                ? value
                : throw new ArgumentException($"missing required option {name}");

        planPath = Path.GetFullPath(Required("--plan"));
        outputDirectory = Path.GetFullPath(Required("--out"));
        workerPath = values.TryGetValue("--worker", out string? w) ? w : null;
        previewMesh = values.ContainsKey("--preview-mesh");

        if (values.TryGetValue("--frame", out string? rawFrame))
        {
            frameConvention = NormalizeFrameConvention(rawFrame);
        }
        else
        {
            frameConvention = null;
        }

        selectedStocks = stocks;

        timeout = values.TryGetValue("--timeout", out string? t)
            ? TimeSpan.FromSeconds(double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture))
            : TimeSpan.FromMinutes(10);
    }

    private static string NormalizeFrameConvention(string rawFrame)
    {
        string lowered = rawFrame.Trim().ToLowerInvariant();
        if (string.Equals(lowered, ExportProtocol.FramePlusXStart, StringComparison.Ordinal))
            return ExportProtocol.FramePlusXStart;
        if (string.Equals(lowered, ExportProtocol.FramePlusXEnd, StringComparison.Ordinal))
            return ExportProtocol.FramePlusXEnd;
        if (string.Equals(lowered, ExportProtocol.FramePlusZStart, StringComparison.Ordinal))
            return ExportProtocol.FramePlusZStart;

        throw new ArgumentException(
            $"unknown --frame value '{rawFrame}' (expected '{ExportProtocol.FramePlusXStart}', '{ExportProtocol.FramePlusXEnd}', or '{ExportProtocol.FramePlusZStart}')");
    }

    private static (string JobId, int StockIndex) ParseStockSelector(string raw)
    {
        int colon = raw.LastIndexOf(':');
        if (colon <= 0 || colon >= raw.Length - 1)
            throw new ArgumentException($"invalid --stock selector '{raw}' (expected <jobId>:<index>)");

        string jobId = raw[..colon];
        string indexPart = raw[(colon + 1)..];
        if (!int.TryParse(indexPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int stockIndex) || stockIndex < 0)
            throw new ArgumentException($"invalid stock index in --stock selector '{raw}' (expected non-negative integer)");

        return (jobId, stockIndex);
    }

    internal static void PrintUsage()
    {
        Console.WriteLine(
            """
            argent export — write one STEP file per stock from a nesting plan

              --plan <json>            plan.json written by `argent nest` (required)
              --out <dir>              directory for the stock STEP files (required)
              --worker <exe>           export worker (default: repo Release build)
              --timeout <seconds>      worker budget for the whole exchange (default 600)
              --preview-mesh           also write preview.json (the desktop's 3D display mesh)
              --frame <convention>     CAM frame: plus-x-start (default), plus-x-end, plus-z-start
              --stock <jobId>:<index>  export only selected stock(s); repeatable

            Exit codes: 0 every stock written, 1 a stock failed, 2 usage error or failed exchange.
            """);
    }
}
