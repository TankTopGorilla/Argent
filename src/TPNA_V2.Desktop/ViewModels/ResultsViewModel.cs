using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Controls;
using TPNA_V2.Desktop.Mvvm;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>One summary tile: a label and its already-formatted value.</summary>
public sealed record SummaryCard(string Label, string Value);

/// <summary>One row of a stock's placements table.</summary>
public sealed record PlacementLine(
    string InstanceId,
    string Length,
    string LeftCut,
    string RightCut,
    string Start,
    string End,
    string SharedCut);

/// <summary>One stock with its bar segments, zone coordinates, remnant note, and ordered placements.</summary>
public sealed record StockResultView(
    int Index,
    string JobId,
    string Title,
    string Meta,
    string RemnantSummary,
    ImmutableArray<StockBarItem> Segments,
    ImmutableArray<PlacementLine> Placements,
    double StartGapWidth = 0,
    double RightClampX = 0,
    double RightClampWidth = 0,
    double RemnantX = 0,
    double RemnantWidth = 0);

/// <summary>One item on the attention list, with the reason it needs attention.</summary>
public sealed record AttentionItem(string Kind, string Title, string Reason);

/// <summary>
/// The results screen: summary counts, one native stock bar per stock with its placements, and
/// everything that did not make it into a stock with the reason. All formatting happens here so
/// the view binds plain strings and stays free of arithmetic.
/// </summary>
public sealed class ResultsViewModel : ObservableObject
{
    /// <summary>The bar's drawing width in device units; <see cref="StockBarGeometry"/> scales to it.</summary>
    public const double BarWidth = 800;

    private readonly string _outputDirectory;
    private readonly Action<string> _openFile;

    public ResultsViewModel(
        PrototypeResult? result,
        string? outputDirectory = null,
        Action<string>? openFile = null)
    {
        _outputDirectory = outputDirectory ?? string.Empty;
        _openFile = openFile ?? OpenWithShell;

        Result = result;
        Summary = BuildSummary(result);
        Stocks = BuildStocks(result);
        Attention = BuildAttention(result);
        OpenHtmlReportCommand = new RelayCommand(OpenHtmlReport, CanOpenHtmlReport);
    }

    public PrototypeResult? Result { get; }

    public bool HasResult => Result is not null;

    public bool IsEmpty => Result is null;

    /// <summary>Opens the generated <c>report.html</c> in the default browser when present.</summary>
    public RelayCommand OpenHtmlReportCommand { get; }

    /// <summary>Summary tiles in reading order; empty before the first completed run.</summary>
    public ImmutableArray<SummaryCard> Summary { get; }

    public ImmutableArray<StockResultView> Stocks { get; }

    public ImmutableArray<AttentionItem> Attention { get; }

    public string Headline => Result is null
        ? "No completed run yet."
        : $"{Result.TotalPlaced} parts placed on {Result.TotalStocks} stock bars.";

    public string Detail => Result is null
        ? "Run a job from Setup to see its results here."
        : $"{Result.TotalUnplaced} unplaced · {Result.TotalBlocked} blocked · " +
          $"{Result.TotalCommonCuts} {Plural(Result.TotalCommonCuts, "common cut", "common cuts")}";

    /// <summary>Shown inside the attention section only when a result exists and nothing needs attention.</summary>
    public string AttentionSummary => Result is not null && Attention.Length == 0
        ? "No parts need attention."
        : string.Empty;

    private string HtmlReportPath => string.IsNullOrWhiteSpace(_outputDirectory)
        ? string.Empty
        : Path.Combine(_outputDirectory, "report.html");

    private bool CanOpenHtmlReport() =>
        !string.IsNullOrWhiteSpace(HtmlReportPath) && File.Exists(HtmlReportPath);

    private void OpenHtmlReport()
    {
        if (!CanOpenHtmlReport())
        {
            return;
        }

        _openFile(HtmlReportPath);
    }

    private static void OpenWithShell(string path)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
        });
    }

    private static string Plural(int count, string singular, string plural) =>
        count == 1 ? singular : plural;

    private static ImmutableArray<SummaryCard> BuildSummary(PrototypeResult? result)
    {
        if (result is null)
        {
            return ImmutableArray<SummaryCard>.Empty;
        }

        return ImmutableArray.Create(
            new SummaryCard("Stocks", Int(result.TotalStocks)),
            new SummaryCard("Placed", Int(result.TotalPlaced)),
            new SummaryCard("Unplaced", Int(result.TotalUnplaced)),
            new SummaryCard("Blocked", Int(result.TotalBlocked)),
            new SummaryCard("Review", Int(result.TotalReviewQuantity)),
            new SummaryCard("Utilization", Pct(OverallUtilization(result))),
            new SummaryCard("Shared cuts", Int(result.TotalCommonCuts)));
    }

    private static ImmutableArray<StockResultView> BuildStocks(PrototypeResult? result)
    {
        if (result is null)
        {
            return ImmutableArray<StockResultView>.Empty;
        }

        var stocks = ImmutableArray.CreateBuilder<StockResultView>();
        double startGapMm = Math.Max(0, result.Settings.StartGapMm);
        double rightClampMm = Math.Max(0, result.Settings.RightClampDeadzoneMm);

        foreach (JobReport job in result.Jobs)
        {
            foreach (StockRow stock in job.Stocks)
            {
                double stockLengthMm = stock.StockLengthMm > 0
                    ? stock.StockLengthMm
                    : result.Settings.StockLengthMm;

                PlacedRow[] rows = stock.Placements.OrderBy(p => p.StartMm).ToArray();

                var segments = StockBarGeometry.Build(
                    rows.Select(p => (
                        p.InstanceId,
                        p.StartMm,
                        p.LengthMm,
                        SharedCutBefore: p.CommonCutPartnerId is not null)),
                    stockLengthMm,
                    BarWidth);

                var placements = ImmutableArray.CreateBuilder<PlacementLine>(rows.Length);
                foreach (PlacedRow row in rows)
                {
                    placements.Add(new PlacementLine(
                        row.InstanceId,
                        Mm(row.LengthMm),
                        FormatCut(row.LeftEnd),
                        FormatCut(row.RightEnd),
                        Mm(row.StartMm),
                        Mm(row.StartMm + row.LengthMm),
                        row.CommonCutPartnerId is null ? string.Empty : "shared"));
                }

                double used = rows.Sum(p => p.LengthMm);
                string meta = string.Create(CultureInfo.InvariantCulture,
                    $"{used:0.#} / {stockLengthMm:0.#} mm used · {stock.CommonCutCount} {Plural(stock.CommonCutCount, "shared cut", "shared cuts")}");

                double startGapWidth = startGapMm > 0 && stockLengthMm > 0
                    ? Math.Min(BarWidth, startGapMm / stockLengthMm * BarWidth)
                    : 0;
                double rightClampWidth = rightClampMm > 0 && stockLengthMm > 0
                    ? Math.Min(BarWidth, rightClampMm / stockLengthMm * BarWidth)
                    : 0;
                double rightClampX = rightClampWidth > 0
                    ? Math.Max(0, BarWidth - rightClampWidth)
                    : 0;

                double remnantMm = stock.RemnantMm is double rem && rem > 0 ? rem : 0;
                double rightEdgeX = BarWidth - rightClampWidth;
                double remnantWidth = remnantMm > 0 && stockLengthMm > 0
                    ? Math.Min(rightEdgeX, remnantMm / stockLengthMm * BarWidth)
                    : 0;
                double remnantX = remnantWidth > 0
                    ? Math.Max(0, rightEdgeX - remnantWidth)
                    : 0;

                stocks.Add(new StockResultView(
                    stock.Index,
                    job.JobId,
                    $"Stock {stock.Index} · {job.JobId}",
                    meta,
                    FormatRemnantSummary(stock, result.Settings),
                    StockBarItem.FromSegments(segments),
                    placements.ToImmutable(),
                    startGapWidth,
                    rightClampX,
                    rightClampWidth,
                    remnantX,
                    remnantWidth));
            }
        }

        return stocks.ToImmutable();
    }

    private static string FormatCut(EndCutDto? end) =>
        end is null ? "—" : end.Describe();

    private static string FormatRemnantSummary(StockRow stock, PrototypeRunSettings settings)
    {
        if (stock.RemnantMm is double rem && rem > 0)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"Reusable remnant: {Mm(rem)} mm (back on rack)");
        }

        if (stock.RemnantMm is not null)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"Scrap waste: {Mm(stock.WasteMm)} mm (below {Mm(settings.RemnantThresholdMm)} mm min)");
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"Leftover: {Mm(stock.WasteMm)} mm");
    }

    private static ImmutableArray<AttentionItem> BuildAttention(PrototypeResult? result)
    {
        if (result is null)
        {
            return ImmutableArray<AttentionItem>.Empty;
        }

        var items = ImmutableArray.CreateBuilder<AttentionItem>();

        foreach (JobReport job in result.Jobs)
        {
            foreach (var part in job.Unplaced)
            {
                items.Add(new AttentionItem(
                    "Unplaced",
                    $"{part.InstanceId} · {Mm(part.LengthMm)} mm",
                    part.Reason));
            }
        }

        foreach (DefinitionReport definition in result.Definitions.Where(d => !d.PlacementReady))
        {
            string reason = definition.Failures.Length > 0
                ? string.Join("; ", definition.Failures)
                : definition.Warnings.Length > 0
                    ? string.Join("; ", definition.Warnings)
                    : "not placement-ready";

            items.Add(new AttentionItem(
                "Review",
                $"{definition.Name} ({definition.DefinitionId}) · qty {definition.Quantity}",
                reason));
        }

        foreach (BlockedDefinition blocked in result.Blocked)
        {
            items.Add(new AttentionItem(
                "Blocked",
                $"{blocked.Name} ({blocked.DefinitionId}) · qty {blocked.Quantity}",
                blocked.Reason));
        }

        foreach (string warning in result.Warnings)
        {
            items.Add(new AttentionItem("Warning", warning, string.Empty));
        }

        return items.ToImmutable();
    }

    /// <summary>Placed length over actual per-stock bar capacity across all jobs.</summary>
    private static double OverallUtilization(PrototypeResult result)
    {
        double capacity = result.Jobs.Sum(j => j.Stocks.Sum(
            s => s.StockLengthMm > 0 ? s.StockLengthMm : result.Settings.StockLengthMm));
        if (capacity <= 0)
        {
            return 0;
        }

        double used = result.Jobs.Sum(j => j.Stocks.Sum(s => s.Placements.Sum(p => p.LengthMm)));
        return used / capacity;
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Pct(double value) => value.ToString("0.0%", CultureInfo.InvariantCulture);
}
