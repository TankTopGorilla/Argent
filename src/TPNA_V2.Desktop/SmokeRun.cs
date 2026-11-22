using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using TPNA_V2.Application;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Desktop;

/// <summary>
/// Headless end-to-end run through the desktop host's own code path: the real
/// <see cref="PrototypeRunner"/> (isolated recognition worker included), the plan writer and
/// <see cref="ExportService"/>, with no window. Because the app is a WinExe, stdout is not a
/// dependable channel: the phase lines, the summary and the export line go to
/// <c>smoke/smoke.txt</c>, and the exit code (0/1) is the machine-readable verdict.
///
/// <para><b>Quantities are positional here, not a CSV.</b> The parts directory supplies the list;
/// any argument after the fixed six is a <c>&lt;stem&gt;=&lt;n&gt;</c> quantity, which is how the
/// three approved fixture runs stay reproducible through the desktop's own code path.</para>
/// </summary>
internal static class SmokeRun
{
    /// <summary>The fixed arguments after <c>--smoke</c>: parts, out, stock, gap, kerf, commonCuts.</summary>
    private const int RequiredArguments = 6;

    public static async Task<int> RunAsync(string[] args)
    {
        string reportDirectory = Path.Combine(RepoRoot.Locate(), "smoke");
        Directory.CreateDirectory(reportDirectory);
        string reportPath = Path.Combine(reportDirectory, "smoke.txt");

        var lines = new List<string>();
        int exitCode = 1;

        try
        {
            if (args.Length < RequiredArguments)
            {
                throw new ArgumentException(
                    "usage: --smoke <parts> <out> <stock> <gap> <kerf> <commonCuts> [<stem>=<n> ...]");
            }

            PrototypeOptions options = Parse(args);
            lines.Add(
                $"smoke: parts={options.PartsDirectory} qty={DescribeQuantities(options.Quantities)} " +
                $"out={options.OutputDirectory}");
            lines.Add(
                $"settings: stock={Compact(options.StockLengthMm)} gap={Compact(options.InterPartGapMm)} " +
                $"kerf={Compact(options.KerfMm)} commonCuts={options.AllowCommonCuts.ToString().ToLowerInvariant()}");

            PrototypeResult result = await PrototypeRunner
                .RunAsync(options, CancellationToken.None, new PhaseLog(lines))
                .ConfigureAwait(false);

            // plan.json is the export's only input; the CLI's own writer produces it so the
            // desktop smoke exercises the same contract the `tpna export` command consumes.
            ReportWriter.Write(result, options.OutputDirectory);

            lines.Add(
                $"summary: stocks={result.TotalStocks} unplaced={result.TotalUnplaced} " +
                $"blocked={result.TotalBlocked} review={result.TotalReview}");

            ExportRunResult export = await ExportService.RunAsync(
                    Path.Combine(options.OutputDirectory, "plan.json"),
                    options.OutputDirectory,
                    options.WorkerPath,
                    TimeSpan.FromMinutes(10),
                    CancellationToken.None)
                .ConfigureAwait(false);

            ExportStockResultDto[] stocks = export.Response.Results;
            int written = stocks.Count(IsWritten);
            int failed = stocks.Length - written;
            lines.Add(
                $"export: stocks={stocks.Length} written={written} failed={failed} out={options.OutputDirectory}");

            foreach (ExportStockResultDto stock in stocks.Where(s => !IsWritten(s)))
            {
                lines.Add($"export-failed: stock {stock.Index} ({stock.JobId}): {stock.FailureReason}");
            }

            exitCode = result.TotalUnplaced == 0
                && result.TotalBlocked == 0
                && result.TotalReview == 0
                && failed == 0
                ? 0
                : 1;
        }
        catch (Exception ex)
        {
            lines.Add("smoke: FAIL");
            lines.Add($"exception: {ex.GetType().FullName}: {ex.Message}");
        }
        finally
        {
            lines.Add($"exit: {exitCode}");
            File.WriteAllLines(reportPath, lines);
            foreach (string line in lines)
            {
                Console.WriteLine(line);
            }

            Console.WriteLine($"report: {reportPath}");
        }

        return exitCode;
    }

    /// <summary>
    /// Reads the six fixed positional arguments plus any trailing quantity overrides. Relative paths
    /// are repo-relative, not process-CWD relative: this is a repo-level verification command and
    /// `dotnet run` may start the app in the project directory.
    /// </summary>
    private static PrototypeOptions Parse(string[] args)
    {
        string root = RepoRoot.Locate();
        string parts = Resolve(root, args[0]);
        string outputDirectory = Resolve(root, args[1]);

        double stock = Number(args[2], "stock");
        double gap = Number(args[3], "gap");
        double kerf = Number(args[4], "kerf");
        if (stock <= 0)
        {
            throw new ArgumentException("--smoke stock must be greater than 0");
        }

        if (!bool.TryParse(args[5], out bool commonCuts))
        {
            throw new ArgumentException($"--smoke commonCuts must be true or false (got '{args[5]}')");
        }

        if (!Directory.Exists(parts))
        {
            throw new DirectoryNotFoundException($"parts folder not found: {parts}");
        }

        return new PrototypeOptions(
            PartsDirectory: parts,
            StockLengthMm: stock,
            StartGapMm: 0,
            InterPartGapMm: gap,
            RightClampDeadzoneMm: 0,
            Strategy: "best-fit",
            Format: "STEP",
            WorkerPath: WorkerPathResolver.Resolve(null),
            Timeout: TimeSpan.FromMinutes(15),
            OutputDirectory: outputDirectory,
            AllowCommonCuts: commonCuts,
            KerfMm: kerf,
            Quantities: Quantities(args[RequiredArguments..]));
    }

    /// <summary>
    /// The trailing <c>&lt;stem&gt;=&lt;n&gt;</c> arguments, parsed exactly as the CLI's
    /// <c>--qty</c> parses them: a stem, a whole non-negative piece count, <c>0</c> meaning skip.
    /// </summary>
    private static ImmutableArray<PartQuantity> Quantities(string[] specs)
    {
        if (specs.Length == 0)
        {
            return default;
        }

        var quantities = ImmutableArray.CreateBuilder<PartQuantity>(specs.Length);
        foreach (string spec in specs)
        {
            int separator = spec.LastIndexOf('=');
            if (separator <= 0 || separator == spec.Length - 1)
            {
                throw new ArgumentException($"--smoke quantity must be <stem>=<n> (got '{spec}')");
            }

            string stem = spec[..separator].Trim();
            string number = spec[(separator + 1)..].Trim();
            if (!int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out int quantity)
                || quantity < 0)
            {
                throw new ArgumentException(
                    $"--smoke quantity for '{stem}' must be a whole number of pieces, 0 or more (got '{number}')");
            }

            quantities.Add(new PartQuantity(stem, quantity));
        }

        return quantities.ToImmutable();
    }

    /// <summary>The overrides as one log token, so the smoke report states what it actually ran.</summary>
    private static string DescribeQuantities(ImmutableArray<PartQuantity> quantities) =>
        quantities.IsDefaultOrEmpty
            ? "all-default(1)"
            : string.Join(",", quantities.Select(q => $"{q.Stem}={q.Quantity}"));

    private static string Resolve(string root, string path) =>
        Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : Path.GetFullPath(path, root);

    private static double Number(string text, string name)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || !double.IsFinite(value)
            || value < 0)
        {
            throw new ArgumentException(
                $"--smoke {name} must be a finite non-negative number (got '{text}')");
        }

        return value;
    }

    private static bool IsWritten(ExportStockResultDto stock) =>
        string.Equals(stock.Status, ExportProtocol.WrittenStatus, StringComparison.Ordinal);

    private static string Compact(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Writes one line per phase the runner reports, as the run screen would show it.</summary>
    private sealed class PhaseLog : IProgress<RunProgress>
    {
        private readonly List<string> _lines;

        public PhaseLog(List<string> lines) => _lines = lines;

        public void Report(RunProgress value)
        {
            string line = string.IsNullOrWhiteSpace(value.Detail)
                ? $"phase: {value.Phase}"
                : $"phase: {value.Phase} · {value.Detail}";

            lock (_lines)
            {
                _lines.Add(line);
            }
        }
    }
}
