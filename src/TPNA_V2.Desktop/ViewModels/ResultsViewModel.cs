using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Controls;
using TPNA_V2.Desktop.Mvvm;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>One summary tile: a label and its already-formatted value.</summary>
public sealed record SummaryCard(string Label, string Value);

/// <summary>One row of a stock's placements table.</summary>
public sealed record PlacementLine(string InstanceId, string Length, string Start, string End, string SharedCut);

/// <summary>One stock with its bar segments and ordered placements, ready to render.</summary>
public sealed record StockResultView(
    int Index,
    string JobId,
    string Title,
    string Meta,
    ImmutableArray<StockBarItem> Segments,
    ImmutableArray<PlacementLine> Placements);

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

    public ResultsViewModel(PrototypeResult? result)
    {
        Result = result;
        Summary = BuildSummary(result);
        Stocks = BuildStocks(result);
        Attention = BuildAttention(result);
    }

    public PrototypeResult? Result { get; }

    public bool HasResult => Result is not null;

    public bool IsEmpty => Result is null;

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
        double stockLengthMm = result.Settings.StockLengthMm;

        foreach (JobReport job in result.Jobs)
        {
            foreach (StockRow stock in job.Stocks)
            {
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
                        Mm(row.StartMm),
                        Mm(row.StartMm + row.LengthMm),
                        row.CommonCutPartnerId is null ? string.Empty : "shared"));
                }

                double used = rows.Sum(p => p.LengthMm);
                string meta = string.Create(CultureInfo.InvariantCulture,
                    $"{used:0.#} / {stockLengthMm:0.#} mm used · {stock.CommonCutCount} {Plural(stock.CommonCutCount, "shared cut", "shared cuts")}");

                stocks.Add(new StockResultView(
                    stock.Index,
                    job.JobId,
                    $"Stock {stock.Index} · {job.JobId}",
                    meta,
                    StockBarItem.FromSegments(segments),
                    placements.ToImmutable()));
            }
        }

        return stocks.ToImmutable();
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

    /// <summary>Placed length over total stock capacity — the same figure the reports print.</summary>
    private static double OverallUtilization(PrototypeResult result)
    {
        double capacity = result.TotalStocks * result.Settings.StockLengthMm;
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
