using System;
using System.Collections.Generic;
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
/// </summary>
internal static class SmokeRun
{
    /// <summary>Arguments after <c>--smoke</c>: parts, csv, out, stock, gap, kerf, commonCuts.</summary>
    private const int ArgumentCount = 7;

    public static async Task<int> RunAsync(string[] args)
    {
        string reportDirectory = Path.Combine(RepoRoot.Locate(), "smoke");
        Directory.CreateDirectory(reportDirectory);
        string reportPath = Path.Combine(reportDirectory, "smoke.txt");

        var lines = new List<string>();
        int exitCode = 1;

        try
        {
            if (args.Length != ArgumentCount)
            {
                throw new ArgumentException(
                    "usage: --smoke <parts> <csv> <out> <stock> <gap> <kerf> <commonCuts>");
            }

            PrototypeOptions options = Parse(args);
            lines.Add(
                $"smoke: parts={options.PartsDirectory} csv={options.CuttingListPath} out={options.OutputDirectory}");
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
    /// Reads the seven positional arguments. Relative paths are repo-relative, not process-CWD
    /// relative: this is a repo-level verification command and `dotnet run` may start the app in
    /// the project directory.
    /// </summary>
    private static PrototypeOptions Parse(string[] args)
    {
        string root = RepoRoot.Locate();
        string parts = Resolve(root, args[0]);
        string cuttingList = Resolve(root, args[1]);
        string outputDirectory = Resolve(root, args[2]);

        double stock = Number(args[3], "stock");
        double gap = Number(args[4], "gap");
        double kerf = Number(args[5], "kerf");
        if (stock <= 0)
        {
            throw new ArgumentException("--smoke stock must be greater than 0");
        }

        if (!bool.TryParse(args[6], out bool commonCuts))
        {
            throw new ArgumentException($"--smoke commonCuts must be true or false (got '{args[6]}')");
        }

        if (!Directory.Exists(parts))
        {
            throw new DirectoryNotFoundException($"parts folder not found: {parts}");
        }

        if (!File.Exists(cuttingList))
        {
            throw new FileNotFoundException($"cutting list not found: {cuttingList}", cuttingList);
        }

        return new PrototypeOptions(
            PartsDirectory: parts,
            CuttingListPath: cuttingList,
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
            KerfMm: kerf);
    }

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
