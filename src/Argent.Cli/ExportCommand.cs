using System.Globalization;
using Argent.Application;
using Argent.Domain.Toolpath;
using Argent.Recognition.Isolation.Export;

namespace Argent.Cli;

/// <summary>
/// <c>argent export --plan &lt;plan.json&gt; --out &lt;dir&gt;</c>: STEP and/or 3D laser G-code files per stock.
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
        "--format", "--post", "--kinematics", "--rotary-axis",
        "--feed", "--lead-in", "--lead-out", "--pierce-ms", "--z-safe", "--max-bevel", "--no-toolpath-json",
    };

    /// <summary>
    /// Options that take no value. They are recorded as "true" so the parser's one shape covers
    /// both kinds.
    /// </summary>
    private static readonly HashSet<string> SwitchOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--preview-mesh",
        "--no-toolpath-json",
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
                out IReadOnlySet<(string JobId, int StockIndex)>? selectedStocks,
                out string exportFormat,
                out LaserExportOptions laserOptions);

            ExportRunResult run = await ExportService.RunAsync(
                planPath,
                outputDirectory,
                WorkerPathResolver.Resolve(workerPath),
                timeout,
                cancellationToken,
                emitPreviewMesh: previewMesh,
                frameConvention: frameConvention,
                selectedStocks: selectedStocks,
                exportFormat: exportFormat,
                laserOptions: ExportProtocol.IncludesGCode(exportFormat) ? laserOptions : null).ConfigureAwait(false);

            int written = run.Response.Results.Count(r =>
                string.Equals(r.Status, ExportProtocol.WrittenStatus, StringComparison.Ordinal));
            int failed = run.Response.Results.Length - written;

            int totalContours = 0;
            int totalPierces = 0;
            bool hasToolpaths = false;
            foreach (ExportStockResultDto result in run.Response.Results)
            {
                if (!string.Equals(result.Status, ExportProtocol.WrittenStatus, StringComparison.Ordinal))
                {
                    Console.Error.WriteLine(
                        $"stock {result.Index} ('{result.JobId}') not written: {result.FailureReason}");
                }
                else if (result.ToolpathSummary is { } summary)
                {
                    hasToolpaths = true;
                    totalContours += summary.ContourCount;
                    totalPierces += summary.PierceCount;
                    string gcodeName = string.IsNullOrWhiteSpace(result.GCodePath)
                        ? "-"
                        : Path.GetFileName(result.GCodePath);
                    Console.WriteLine(FormattableString.Invariant(
                        $"stock {result.Index} ('{result.JobId}'): gcode={gcodeName} contours={summary.ContourCount} pierces={summary.PierceCount} cut={summary.CutLengthMm:F1}mm est={summary.EstimatedTimeSec:F1}s"));
                }
            }

            string toolpathSummary = hasToolpaths
                ? FormattableString.Invariant($" contours={totalContours} pierces={totalPierces}")
                : string.Empty;
            Console.WriteLine(
                $"stocks={run.Response.Results.Length} written={written} failed={failed} format={exportFormat}{toolpathSummary} out={outputDirectory}");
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
        out IReadOnlySet<(string JobId, int StockIndex)>? selectedStocks) =>
        Parse(
            args,
            out planPath,
            out outputDirectory,
            out workerPath,
            out timeout,
            out previewMesh,
            out frameConvention,
            out selectedStocks,
            out _,
            out _);

    internal static void Parse(
        string[] args,
        out string planPath,
        out string outputDirectory,
        out string? workerPath,
        out TimeSpan timeout,
        out bool previewMesh,
        out string? frameConvention,
        out IReadOnlySet<(string JobId, int StockIndex)>? selectedStocks,
        out string exportFormat,
        out LaserExportOptions laserOptions)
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

        if (values.TryGetValue("--timeout", out string? rawTimeout))
        {
            double timeoutSeconds = ParseDouble("--timeout", rawTimeout);
            if (!double.IsFinite(timeoutSeconds) || timeoutSeconds <= 0)
                throw new ArgumentException($"--timeout must be finite and positive (got '{rawTimeout}')");
            timeout = TimeSpan.FromSeconds(timeoutSeconds);
        }
        else
        {
            timeout = TimeSpan.FromMinutes(10);
        }

        if (values.TryGetValue("--format", out string? rawFormat))
        {
            if (!LaserExportOptions.TryParseFormat(rawFormat, out LaserExportFormat parsedFormat))
            {
                throw new ArgumentException(
                    $"unknown --format value '{rawFormat}' (expected '{ExportProtocol.FormatStep}', '{ExportProtocol.FormatGCode}', or '{ExportProtocol.FormatBoth}')");
            }

            exportFormat = LaserExportOptions.ToKey(parsedFormat);
        }
        else
        {
            exportFormat = ExportProtocol.FormatStep;
        }

        PostProcessorKind post = PostProcessorKind.GenericIso;
        if (values.TryGetValue("--post", out string? rawPost))
        {
            if (!LaserExportOptions.TryParsePostProcessor(rawPost, out post))
            {
                throw new ArgumentException(
                    $"unknown --post value '{rawPost}' (expected '{LaserExportOptions.PostGenericIsoKey}', '{LaserExportOptions.PostBochuFscutKey}', or '{LaserExportOptions.PostSiemens840DKey}')");
            }
        }

        LaserKinematicsMode kinematics = LaserKinematicsMode.FourAxis;
        if (values.TryGetValue("--kinematics", out string? rawKinematics))
        {
            if (!LaserExportOptions.TryParseKinematics(rawKinematics, out kinematics))
            {
                throw new ArgumentException(
                    $"unknown --kinematics value '{rawKinematics}' (expected '{LaserExportOptions.Kinematics4AxisKey}' or '{LaserExportOptions.Kinematics5AxisKey}')");
            }
        }

        LaserRotaryAxis rotaryAxis = LaserRotaryAxis.C;
        if (values.TryGetValue("--rotary-axis", out string? rawRotary))
        {
            if (!LaserExportOptions.TryParseRotaryAxis(rawRotary, out rotaryAxis))
            {
                throw new ArgumentException(
                    $"unknown --rotary-axis value '{rawRotary}' (expected '{LaserExportOptions.RotaryAxisCKey}' or '{LaserExportOptions.RotaryAxisAKey}')");
            }
        }

        double feed = values.TryGetValue("--feed", out string? rawFeed)
            ? ParseDouble("--feed", rawFeed)
            : 3000.0;
        double leadIn = values.TryGetValue("--lead-in", out string? rawLeadIn)
            ? ParseDouble("--lead-in", rawLeadIn)
            : 2.0;
        double leadOut = values.TryGetValue("--lead-out", out string? rawLeadOut)
            ? ParseDouble("--lead-out", rawLeadOut)
            : 1.0;
        int pierceMs = values.TryGetValue("--pierce-ms", out string? rawPierce)
            ? ParseInt("--pierce-ms", rawPierce)
            : 200;
        double zSafe = values.TryGetValue("--z-safe", out string? rawZSafe)
            ? ParseDouble("--z-safe", rawZSafe)
            : 30.0;
        double maxBevel = values.TryGetValue("--max-bevel", out string? rawMaxBevel)
            ? ParseDouble("--max-bevel", rawMaxBevel)
            : 45.0;
        bool emitToolpathJson = !values.ContainsKey("--no-toolpath-json");

        laserOptions = new LaserExportOptions(
            PostProcessor: post,
            Kinematics: kinematics,
            RotaryAxis: rotaryAxis,
            FeedRateMmPerMin: feed,
            LeadInLengthMm: leadIn,
            LeadOutLengthMm: leadOut,
            PierceDelayMs: pierceMs,
            ZSafeMm: zSafe,
            MaxBevelAngleDeg: maxBevel,
            EmitToolpathJson: emitToolpathJson);

        var validationErrors = laserOptions.Validate();
        if (!validationErrors.IsEmpty)
            throw new ArgumentException("invalid laser export options: " + string.Join("; ", validationErrors));
    }

    private static double ParseDouble(string optionName, string raw)
    {
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            throw new ArgumentException($"invalid {optionName} value '{raw}' (expected a number)");
        return value;
    }

    private static int ParseInt(string optionName, string raw)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            throw new ArgumentException($"invalid {optionName} value '{raw}' (expected an integer)");
        return value;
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
            argent export — write STEP and/or 3D laser G-code files per stock from a nesting plan

              --plan <json>            plan.json written by `argent nest` (required)
              --out <dir>              directory for the exported stock files (required)
              --format <mode>          output format: step (default), gcode, both
              --post <controller>      CNC post-processor: generic-iso (default), bochu-fscut, siemens-840d
              --kinematics <mode>      machine kinematics: 4axis (default), 5axis
              --rotary-axis <axis>     rotary axis letter: C (default), A
              --feed <mm/min>          laser cutting feed rate (default 3000)
              --lead-in <mm>           lead-in length (default 2)
              --lead-out <mm>          lead-out length (default 1)
              --pierce-ms <ms>         pierce dwell time in milliseconds (default 200)
              --z-safe <mm>            safe Z retract clearance (default 30)
              --max-bevel <deg>        maximum head bevel tilt in degrees, 0..89 (default 45)
              --no-toolpath-json       skip writing per-stock .toolpath.json alongside .nc
              --worker <exe>           export worker (default: repo Release build)
              --timeout <seconds>      worker budget for the whole exchange (default 600)
              --preview-mesh           also write preview.json (the desktop's 3D display mesh)
              --frame <convention>     CAM frame: plus-x-start (default), plus-x-end, plus-z-start
              --stock <jobId>:<index>  export only selected stock(s); repeatable

            Exit codes: 0 every stock written, 1 a stock failed, 2 usage error or failed exchange.
            """);
    }
}
