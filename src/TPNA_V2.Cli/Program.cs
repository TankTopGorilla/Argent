using System.Globalization;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("TPNA_V2.Cli.Tests")]

namespace TPNA_V2.Cli;

internal static class Program
{
    /// <summary>The complete option surface; anything else is a usage error (exit 2), never ignored.</summary>
    private static readonly HashSet<string> KnownOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--parts", "--cutting-list", "--stock", "--gap", "--start-gap", "--clamp",
        "--strategy", "--format", "--worker", "--timeout", "--out", "--repair", "--common-cuts",
    };

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            PrintUsage();
            return args.Length == 0 ? 2 : 0;
        }

        if (string.Equals(args[0], "export", StringComparison.OrdinalIgnoreCase))
            return await ExportCommand.RunAsync(args[1..], CancellationToken.None);

        if (!string.Equals(args[0], "nest", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"unknown command '{args[0]}'");
            PrintUsage();
            return 2;
        }

        try
        {
            PrototypeOptions options = ParseNest(args.Skip(1).ToArray());
            PrototypeResult result = await PrototypeRunner.RunAsync(options, CancellationToken.None);
            ReportWriter.Write(result, options.OutputDirectory);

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

    private static PrototypeOptions ParseNest(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var repairs = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            if (!key.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"unexpected argument '{key}'");
            if (!KnownOptions.Contains(key))
                throw new ArgumentException($"unknown option '{key}'");
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"option '{key}' needs a value");

            string value = args[++i];
            if (key.Equals("--repair", StringComparison.OrdinalIgnoreCase))
                repairs.Add(value);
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

        return new PrototypeOptions(
            PartsDirectory: Path.GetFullPath(Required("--parts")),
            CuttingListPath: Path.GetFullPath(Required("--cutting-list")),
            StockLengthMm: Number("--stock", 6000),
            StartGapMm: Number("--start-gap", 0),
            InterPartGapMm: Number("--gap", 3),
            RightClampDeadzoneMm: Number("--clamp", 0),
            Strategy: values.TryGetValue("--strategy", out string? s) ? s : "best-fit",
            Format: format,
            WorkerPath: WorkerPathResolver.Resolve(values.TryGetValue("--worker", out string? w) ? w : null),
            Timeout: timeout,
            OutputDirectory: Path.GetFullPath(values.TryGetValue("--out", out string? o) ? o : "out"),
            AllowCommonCuts: commonCuts);
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            tpna nest — nest a profile cutting list against measured CAD parts

            Required:
              --parts <dir>            directory containing the STEP/IGES parts
              --cutting-list <csv>     PartTable CSV (File Name, Profile, Quantity, Part Length, ...)

            Optional:
              --stock <mm>             stock length (default 6000)
              --gap <mm>               inter-part gap (default 3)
              --start-gap <mm>         start clearance (default 0)
              --clamp <mm>             right clamp deadzone (default 0)
              --common-cuts <bool>     allow touching cuts; unsupported today, reports blocked parts (default false)
              --strategy <name>        ffd | best-fit | random (default best-fit)
              --format <STEP|IGES>     input format (default STEP)
              --worker <exe>           recognition worker (default: repo Release build)
              --timeout <seconds>      per-batch worker budget (default 900)
              --out <dir>              report directory (default ./out)

            Exit codes: 0 clean, 1 plan produced but review/unplaced items exist, 2 run failed.
            """);

        Console.WriteLine();
        ExportCommand.PrintUsage();
    }
}
