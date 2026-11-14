using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>
/// One placed part, as reported (mm, stock frame). <see cref="LeftEnd"/>/<see cref="RightEnd"/>
/// are the part's own measured ends carried into the report; <c>null</c> means the placement
/// did not record its end (a hand-built row), never that the end is square.
/// </summary>
public sealed record PlacedRow(
    string InstanceId,
    string DefinitionId,
    double LengthMm,
    double StartMm,
    string? CommonCutPartnerId = null,
    EndCutDto? LeftEnd = null,
    EndCutDto? RightEnd = null);

/// <summary>
/// One stock bar with its ordered placements, its unusable span and how many of its boundaries
/// are shared cuts. <see cref="CommonCutCount"/> is a count only: the per-placement link is on
/// <see cref="PlacedRow.CommonCutPartnerId"/>.
/// </summary>
public sealed record StockRow(int Index, ImmutableArray<PlacedRow> Placements, double WasteMm, int CommonCutCount);

/// <summary>One nested job.</summary>
public sealed record JobReport(
    string JobId,
    string CrossSection,
    ImmutableArray<StockRow> Stocks,
    ImmutableArray<UnplacedPart> Unplaced,
    double Utilization);

/// <summary>One definition through the binding gate.</summary>
public sealed record DefinitionReport(
    string DefinitionId,
    string Name,
    string? SourcePath,
    int Quantity,
    double? MeasuredLengthMm,
    double? CuttingListLengthMm,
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
    double KerfMm);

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

    /// <summary>Definitions, not instances, that the binding gate did not accept.</summary>
    public int TotalReview => Definitions.Count(d => !d.PlacementReady);

    /// <summary>
    /// Instances of the review definitions. Every bucket in the report is in instances, so
    /// this is the quantity that reconciles against the cutting list.
    /// </summary>
    public int TotalReviewQuantity => Definitions.Where(d => !d.PlacementReady).Sum(d => d.Quantity);

    public int TotalBlocked => Blocked.Sum(b => b.Quantity);
}
