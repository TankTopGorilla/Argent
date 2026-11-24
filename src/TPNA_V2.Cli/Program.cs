using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using TPNA_V2.Application;
using TPNA_V2.Domain;

[assembly: InternalsVisibleTo("TPNA_V2.Cli.Tests")]

namespace TPNA_V2.Cli;

internal static class Program
{
    /// <summary>The complete option surface; anything else is a usage error (exit 2), never ignored.</summary>
    private static readonly HashSet<string> KnownOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--parts", "--qty", "--stock", "--stock-batch", "--remnant-min",
        "--gap", "--start-gap", "--clamp",
        "--strategy", "--objective", "--angles", "--format", "--worker", "--timeout", "--out", "--repair", "--common-cuts",
        "--kerf",
    };

    /// <summary>
    /// Options this build REMOVED, with the replacement to use instead. They are not accepted: the
    /// point is that a stale script fails loudly instead of nesting every part once and printing a
    /// plan that looks plausible while every quantity in it is wrong. The message names both the
    /// option and what replaced it, because "unknown option" alone leaves an operator guessing.
    /// </summary>
    private static readonly Dictionary<string, string> RemovedOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["--cutting-list"] =
            "the cutting list was removed; the parts directory is the part list now " +
            "(--parts <dir>) and --qty <stem>=<n> overrides a quantity",
    };

    internal static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            PrintUsage();
            return args.Length == 0 ? 2 : 0;
        }

        string command = args[0];
        string[] rest = args[1..];

        if (string.Equals(command, "export", StringComparison.OrdinalIgnoreCase))
        {
            if (HasHelp(rest))
            {
                ExportCommand.PrintUsage();
                return 0;
            }

            return await ExportCommand.RunAsync(rest, CancellationToken.None);
        }

        if (!string.Equals(command, "nest", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"unknown command '{command}'");
            PrintUsage();
            return 2;
        }

        // `tpna nest --help` is help, not a usage error: the flag may follow the subcommand.
        if (HasHelp(rest))
        {
            PrintNestUsage();
            return 0;
        }

        try
        {
            PrototypeOptions options = ParseNest(rest);
            PrototypeResult result = await PrototypeRunner.RunAsync(options, CancellationToken.None);
            ReportWriter.Write(result, options.OutputDirectory);
            // Same directory as report.md: HTML, labels, and CSV are renderings of the same result,
            // never a second source of truth.
            HtmlReportWriter.Write(result, options.OutputDirectory, options.CutAngleDisplay);
            LabelsReportWriter.Write(result, options.OutputDirectory, options.CutAngleDisplay);
            CsvReportWriter.WriteAll(result, options.OutputDirectory, options.CutAngleDisplay);

            Console.WriteLine(
                $"stocks={result.TotalStocks} unplaced={result.TotalUnplaced} blocked={result.TotalBlocked} " +
                $"review={result.TotalReview} report={Path.Combine(options.OutputDirectory, "report.md")}");

            // 0 = clean plan, 1 = a plan exists but something needs a human, 2 = run failed.
            return result.TotalUnplaced == 0 && result.TotalReview == 0 && result.TotalBlocked == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 2;
        }
    }

    /// <summary>
    /// <b>Internal, not private:</b> the seam a test can reach without running a job. Parsing is
    /// where an option can be accepted and then dropped — <c>--qty</c> was parsed into a local list
    /// before anything proved that list reached <see cref="PrototypeOptions.Quantities"/>, and a
    /// mutation that discarded it left every other test green.
    /// </summary>
    internal static PrototypeOptions ParseNest(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var repairs = new List<string>();
        var stockBatches = new List<string>();
        var quantities = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            if (!key.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"unexpected argument '{key}'");
            if (RemovedOptions.TryGetValue(key, out string? replacement))
                throw new ArgumentException($"unknown option '{key}': {replacement}");
            if (!KnownOptions.Contains(key))
                throw new ArgumentException($"unknown option '{key}'");
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"option '{key}' needs a value");

            string value = args[++i];
            if (key.Equals("--repair", StringComparison.OrdinalIgnoreCase))
                repairs.Add(value);
            else if (key.Equals("--stock-batch", StringComparison.OrdinalIgnoreCase))
                stockBatches.Add(value);
            else if (key.Equals("--qty", StringComparison.OrdinalIgnoreCase))
                quantities.Add(value);
            else
                values[key] = value;
        }

        if (repairs.Count > 0)
            throw new NotSupportedException("--repair is parsed by the domain (ProfileRepair) but not wired into this milestone");

        string Required(string name) =>
            values.TryGetValue(name, out string? value)
                ? value
                : throw new ArgumentException($"missing required option {name}");

        double Number(string name, double fallback) =>
            values.TryGetValue(name, out string? raw)
                ? double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture)
                : fallback;

        string format = values.TryGetValue("--format", out string? f) ? f.ToUpperInvariant() : "STEP";
        if (format is not ("STEP" or "IGES"))
            throw new ArgumentException("--format must be STEP or IGES");

        TimeSpan timeout = values.TryGetValue("--timeout", out string? t)
            ? TimeSpan.FromSeconds(double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture))
            : TimeSpan.FromMinutes(15);

        bool commonCuts = values.TryGetValue("--common-cuts", out string? cc)
            ? bool.TryParse(cc, out bool parsed)
                ? parsed
                : throw new ArgumentException($"--common-cuts must be true or false (got '{cc}')")
            : false;

        double kerf = Number("--kerf", 0);
        if (!double.IsFinite(kerf) || kerf < 0)
            throw new ArgumentException("--kerf must be finite and non-negative");

        ImmutableArray<StockBatch> batches = ParseStockBatches(stockBatches, values);

        double remnantMin = Number("--remnant-min", 300);
        if (!double.IsFinite(remnantMin) || remnantMin < 0)
            throw new ArgumentException("--remnant-min must be finite and non-negative");

        ImmutableArray<PartQuantity> quantityOverrides = ParseQuantities(quantities);

        NestObjective objective = values.TryGetValue("--objective", out string? objRaw)
            ? ParseObjective(objRaw)
            : NestObjective.MinimizeStocks;

        CutAngleDisplayMode cutAngleDisplay = values.TryGetValue("--angles", out string? anglesRaw)
            ? ParseAngles(anglesRaw)
            : CutAngleDisplayMode.NormalVsAxis;

        return new PrototypeOptions(
            PartsDirectory: Path.GetFullPath(Required("--parts")),
            StockLengthMm: batches.IsDefaultOrEmpty ? Number("--stock", 6000) : batches.Max(b => b.LengthMm),
            StartGapMm: Number("--start-gap", 0),
            InterPartGapMm: Number("--gap", 3),
            RightClampDeadzoneMm: Number("--clamp", 0),
            Strategy: values.TryGetValue("--strategy", out string? s) ? s : "best-fit",
            Format: format,
            WorkerPath: WorkerPathResolver.Resolve(values.TryGetValue("--worker", out string? w) ? w : null),
            Timeout: timeout,
            OutputDirectory: Path.GetFullPath(values.TryGetValue("--out", out string? o) ? o : "out"),
            AllowCommonCuts: commonCuts,
            KerfMm: kerf,
            StockBatches: batches,
            RemnantThresholdMm: remnantMin,
            Quantities: quantityOverrides,
            Objective: objective,
            CutAngleDisplay: cutAngleDisplay);
    }

    private static NestObjective ParseObjective(string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "minimize-stocks" or "min-stocks" or "minimizestocks" => NestObjective.MinimizeStocks,
            "max-remnant" or "maximize-longest-remnant" or "maximizelongestremnant" => NestObjective.MaximizeLongestRemnant,
            _ => throw new ArgumentException(
                $"--objective must be minimize-stocks or max-remnant (got '{raw}')"),
        };

    private static CutAngleDisplayMode ParseAngles(string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "normal" or "normal-vs-axis" or "normalvsaxis" => CutAngleDisplayMode.NormalVsAxis,
            "saw" or "saw-setting" or "sawsetting" => CutAngleDisplayMode.SawSetting,
            "both" => CutAngleDisplayMode.Both,
            _ => throw new ArgumentException(
                $"--angles must be normal, saw, or both (got '{raw}')"),
        };

    /// <summary>
    /// <c>--qty &lt;stem&gt;=&lt;n&gt;</c>, once per part. The stem is a file name without its
    /// extension — the only stable key a parts folder gives us — and <c>0</c> means SKIP: the part is
    /// discovered but not requested.
    ///
    /// <para>Every malformed spec names <c>--qty</c> itself. A value error that read as
    /// "unknown option '--qty'" would send an operator looking for a different flag.</para>
    /// </summary>
    private static ImmutableArray<PartQuantity> ParseQuantities(List<string> raw)
    {
        if (raw.Count == 0)
            return default;

        var parsed = ImmutableArray.CreateBuilder<PartQuantity>(raw.Count);
        foreach (string spec in raw)
        {
            int separator = spec.LastIndexOf('=');
            if (separator <= 0 || separator == spec.Length - 1)
            {
                throw new ArgumentException(
                    $"--qty must be <stem>=<n> (e.g. \"P1-C channel 80 X 8 x 860=6\"); got '{spec}'");
            }

            string stem = spec[..separator].Trim();
            string number = spec[(separator + 1)..].Trim();

            if (stem.Length == 0)
            {
                throw new ArgumentException($"--qty needs a part stem before '=' (got '{spec}')");
            }

            if (!int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out int quantity)
                || quantity < 0)
            {
                throw new ArgumentException(
                    $"--qty quantity for '{stem}' must be a whole number of pieces, 0 or more " +
                    $"(0 skips the part); got '{number}'");
            }

            // Declared here, not only in PartDirectory.Select: a duplicate is a command-line
            // mistake the operator can fix, and saying so before any discovery is cheaper.
            if (parsed.Any(q => string.Equals(q.Stem, stem, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException(
                    $"--qty '{stem}' is declared more than once; give one number per part");
            }

            parsed.Add(new PartQuantity(stem, quantity));
        }

        return parsed.ToImmutable();
    }

    /// <summary>
    /// <c>--stock-batch 6000x4</c> declares four 6 m bars; <c>--stock-batch 6000</c> declares the
    /// length with no count, which is the unlimited default. The flag repeats, once per length.
    /// </summary>
    private static ImmutableArray<StockBatch> ParseStockBatches(
        List<string> raw, Dictionary<string, string> values)
    {
        if (raw.Count == 0)
            return default;

        if (values.ContainsKey("--stock"))
        {
            throw new ArgumentException(
                "--stock and --stock-batch cannot be combined: --stock is the unlimited single-length " +
                "shorthand, --stock-batch declares what is on the rack");
        }

        var batches = ImmutableArray.CreateBuilder<StockBatch>(raw.Count);
        foreach (string spec in raw)
        {
            string[] parts = spec.Split('x', 'X', '*');
            if (parts.Length > 2
                || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double length))
            {
                throw new ArgumentException(
                    $"--stock-batch must be <length>x<count> (e.g. 6000x4) or <length> for unlimited (got '{spec}')");
            }

            if (!double.IsFinite(length) || length <= 0)
                throw new ArgumentException($"--stock-batch length must be finite and positive (got '{spec}')");

            int count = int.MaxValue;
            if (parts.Length == 2)
            {
                if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out count)
                    || count < 1)
                {
                    throw new ArgumentException(
                        $"--stock-batch count must be a positive integer (got '{spec}')");
                }
            }

            batches.Add(new StockBatch(length, count));
        }

        // The rack itself rejects two rows of the same length; name the option that caused it.
        try
        {
            _ = new StockInventory(batches);
        }
        catch (ArgumentException ex)
        {
            throw new ArgumentException("--stock-batch " + ex.Message);
        }

        return batches.ToImmutable();
    }

    private static void PrintUsage()
    {
        PrintNestUsage();
        Console.WriteLine();
        ExportCommand.PrintUsage();
    }

    /// <summary>True when a help flag appears anywhere after the command word.</summary>
    private static bool HasHelp(string[] arguments) =>
        arguments.Any(a =>
            string.Equals(a, "-h", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--help", StringComparison.OrdinalIgnoreCase));

    private static void PrintNestUsage()
    {
        Console.WriteLine(
            """
            tpna nest — nest the parts in a directory against measured CAD files

            Required:
              --parts <dir>            directory searched (recursively) for the STEP/IGES parts.
                                       Every part found is nested once.

            Optional:
              --qty <stem>=<n>         pieces of one part, repeatable. <stem> is a file name without
                                       its extension, e.g. --qty "P1-C channel 80 X 8 x 860=6".
                                       --qty <stem>=0 SKIPS that part.
              --stock <mm>             stock length, unlimited supply (default 6000)
              --stock-batch <l>x<n>    what is on the rack, once per length (e.g. 6000x4 12000x2);
                                       <l> alone means unlimited. Cannot be combined with --stock.
              --remnant-min <mm>       shortest leftover that goes back on the rack as an offcut
                                       (default 300); shorter leftovers are waste
              --gap <mm>               inter-part gap (default 3)
              --kerf <mm>              cut width removed at every cut (default 0)
              --start-gap <mm>         start clearance (default 0)
              --clamp <mm>             right clamp deadzone (default 0)
              --common-cuts <bool>     share one cut between square-ended neighbours (default false)
              --strategy <name>        ffd | best-fit | random | auto (default best-fit)
              --objective <name>       minimize-stocks | max-remnant (default minimize-stocks)
              --angles <mode>          normal | saw | both cut angle display (default normal)
              --format <STEP|IGES>     input format (default STEP)
              --worker <exe>           recognition worker (default: repo Release build)
              --timeout <seconds>      per-batch worker budget (default 900)
              --out <dir>              report directory (default ./out)

            Exit codes: 0 clean, 1 plan produced but review/unplaced items exist, 2 run failed.
            """);
    }
}
