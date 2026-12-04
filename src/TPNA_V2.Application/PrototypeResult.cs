using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>
/// One placed part, as reported (mm, stock frame). <see cref="LeftEnd"/>/<see cref="RightEnd"/>
/// are the part's effective ends in physical left-to-right cut order (swapped when
/// <see cref="IsReversed"/> is true); <c>null</c> means the placement did not record its end
/// (a hand-built row), never that the end is square.
/// </summary>
public sealed record PlacedRow(
    string InstanceId,
    string DefinitionId,
    double LengthMm,
    double StartMm,
    string? CommonCutPartnerId = null,
    EndCutDto? LeftEnd = null,
    EndCutDto? RightEnd = null,
    bool IsReversed = false,
    double ProfileAdvanceMm = 0,
    double RollDegrees = 0,
    bool IsTailPiece = false);

/// <summary>
/// One stock bar with its ordered placements, how much of the bar is left at its right-hand end,
/// and how many of its boundaries are shared cuts. <see cref="WasteMm"/> keeps its historic meaning
/// — the leftover span (usable length minus used span) — so every existing rendering and test keeps
/// its number. <see cref="RemnantMm"/> splits that leftover: when the producer classified it, it is
/// the reusable part (leftover at or above the job's remnant threshold) and
/// <c>WasteMm − RemnantMm</c> is the part too short to reuse. <c>null</c> means "not classified" —
/// a hand-built row — and the report then keeps the pre-Gap-3 wording.
/// </summary>
public sealed record StockRow(
    int Index,
    ImmutableArray<PlacedRow> Placements,
    double WasteMm,
    int CommonCutCount,
    double? RemnantMm = null,
    double StockLengthMm = 0,
    double IntermediateGapStartMm = 0,
    double IntermediateGapMm = 0,
    double RecoveredClampMm = 0)
{
    /// <summary>The reusable offcut this bar returns to the rack (0 when below the threshold).</summary>
    public double ReusableMm => RemnantMm ?? 0;

    /// <summary>The part of the leftover that is too short to reuse.</summary>
    public double PureWasteMm => Math.Max(0, WasteMm - ReusableMm);

    /// <summary>True when this bar carries a clamp-tail-recovered part flush at its right end.</summary>
    public bool HasTailPiece => !Placements.IsDefaultOrEmpty && Placements.Any(p => p.IsTailPiece);

    /// <summary>The tail placement on this bar when <see cref="HasTailPiece"/> is true; otherwise null.</summary>
    public PlacedRow? TailPlacement => Placements.IsDefaultOrEmpty ? null : Placements.FirstOrDefault(p => p.IsTailPiece);
}

/// <summary>One strategy's outcome for side-by-side comparison inside a job report.</summary>
public sealed record StrategySummary(
    string StrategyKey,
    string DisplayName,
    int Stocks,
    int Unplaced,
    double Utilization,
    double LongestRemnantMm,
    bool IsSelected);

/// <summary>One nested job.</summary>
public sealed record JobReport(
    string JobId,
    string CrossSection,
    ImmutableArray<StockRow> Stocks,
    ImmutableArray<UnplacedPart> Unplaced,
    double Utilization,
    ImmutableArray<StockConsumption> Consumed = default,
    ImmutableArray<StrategySummary> StrategyComparisons = default,
    double? CrossSectionAreaMm2 = null,
    string? MaterialKey = null);

/// <summary>One definition through the binding gate.</summary>
/// <remarks>
/// <b>One length, and it is measured.</b> A "listed" length column used to report what a
/// <c>PartTable.csv</c> said the part should be. That file is no longer an input, so there is no
/// second number to print and <see cref="MeasuredLengthMm"/> is the only length the product knows.
/// </remarks>
public sealed record DefinitionReport(
    string DefinitionId,
    string Name,
    string? SourcePath,
    int Quantity,
    double? MeasuredLengthMm,
    bool PlacementReady,
    ImmutableArray<string> Failures,
    ImmutableArray<string> Warnings);

/// <summary>A part definition that cannot enter a job, with the reason and its instance count.</summary>
public sealed record BlockedDefinition(string DefinitionId, string Name, int Quantity, string Reason);

/// <summary>Numeric/settings context of one run, carried into plan.json.</summary>
public sealed record PrototypeRunSettings(
    string Strategy,
    double StockLengthMm,
    double StartGapMm,
    double InterPartGapMm,
    double RightClampDeadzoneMm,
    string Format,
    double KerfMm,
    StockInventory? Inventory = null,
    double RemnantThresholdMm = 300,
    NestObjective Objective = NestObjective.MinimizeStocks,
    double HeadTrimMm = 0,
    bool AllowClampTailRecovery = false)
{
    /// <summary>The rack this run planned against; a null inventory is the unlimited single length.</summary>
    public StockInventory EffectiveInventory => Inventory ?? StockInventory.Unlimited(StockLengthMm);

    /// <summary>Material consumed at the stock start by the optional head trim (<c>HeadTrimMm + KerfMm</c> when positive, else 0).</summary>
    public double HeadTrimConsumedMm => HeadTrimMm > 0 ? HeadTrimMm + KerfMm : 0.0;

    /// <summary>Effective start X coordinate of the usable bar span (<see cref="StartGapMm"/> + <see cref="HeadTrimConsumedMm"/>).</summary>
    public double EffectiveStartMm => StartGapMm + HeadTrimConsumedMm;
}

/// <summary>Everything one prototype run produced.</summary>
public sealed record PrototypeResult(
    PrototypeRunSettings Settings,
    ImmutableArray<DefinitionReport> Definitions,
    ImmutableArray<JobReport> Jobs,
    ImmutableArray<BlockedDefinition> Blocked,
    ImmutableArray<string> Warnings)
{
    public int TotalStocks => Jobs.Sum(j => j.Stocks.Length);

    /// <summary>Placed instances: every stock placement across every job.</summary>
    public int TotalPlaced => Jobs.Sum(j => j.Stocks.Sum(s => s.Placements.Length));

    public int TotalUnplaced => Jobs.Sum(j => j.Unplaced.Length);

    /// <summary>Boundaries on every stock that one cut serves for both neighbours.</summary>
    public int TotalCommonCuts => Jobs.Sum(j => j.Stocks.Sum(s => s.CommonCutCount));

    /// <summary>Number of stocks carrying a clamp-tail-recovered part flush at the raw stock end.</summary>
    public int TotalTailPieces => Jobs.Sum(j => j.Stocks.Count(s => s.HasTailPiece));

    /// <summary>Total right-clamp length (mm) reclaimed across all stocks via tail recovery.</summary>
    public double TotalRecoveredClampMm => Jobs.Sum(j => j.Stocks.Sum(s => s.RecoveredClampMm));

    /// <summary>Leftovers the plan returns to the rack as reusable offcuts (Gap 3).</summary>
    public int TotalRemnants => Jobs.Sum(j => j.Stocks.Count(s => s.RemnantMm > 0));

    /// <summary>Their total length (mm).</summary>
    public double TotalRemnantMm => Jobs.Sum(j => j.Stocks.Sum(s => s.RemnantMm ?? 0));

    /// <summary>Bars used per stock length across every job, ascending by length.</summary>
    public ImmutableArray<StockConsumption> TotalConsumedByLength => Jobs
        .SelectMany(j => j.Consumed.IsDefault
            ? Enumerable.Empty<StockConsumption>()
            : (IEnumerable<StockConsumption>)j.Consumed)
        .GroupBy(c => c.LengthMm)
        .OrderBy(g => g.Key)
        .Select(g => new StockConsumption(g.Key, g.Sum(c => c.Count)))
        .ToImmutableArray();

    /// <summary>Definitions, not instances, that the binding gate did not accept.</summary>
    public int TotalReview => Definitions.Count(d => !d.PlacementReady);

    /// <summary>
    /// Instances of the review definitions. Every bucket in the report is in instances, so this is
    /// the quantity that reconciles against the requested pieces.
    /// </summary>
    public int TotalReviewQuantity => Definitions.Where(d => !d.PlacementReady).Sum(d => d.Quantity);

    public int TotalBlocked => Blocked.Sum(b => b.Quantity);
}
