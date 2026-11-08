using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Cli;

/// <summary>One placed part, as reported (mm, stock frame).</summary>
public sealed record PlacedRow(string InstanceId, double LengthMm, double StartMm);

/// <summary>One stock bar with its ordered placements and its unusable span.</summary>
public sealed record StockRow(int Index, ImmutableArray<PlacedRow> Placements, double WasteMm);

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
    int Quantity,
    double? MeasuredLengthMm,
    double? CuttingListLengthMm,
    bool PlacementReady,
    ImmutableArray<string> Failures,
    ImmutableArray<string> Warnings);

/// <summary>Everything one prototype run produced.</summary>
public sealed record PrototypeResult(
    ImmutableArray<DefinitionReport> Definitions,
    ImmutableArray<JobReport> Jobs,
    ImmutableArray<string> Warnings)
{
    public int TotalStocks => Jobs.Sum(j => j.Stocks.Length);

    public int TotalUnplaced => Jobs.Sum(j => j.Unplaced.Length);

    public int TotalReview => Definitions.Count(d => !d.PlacementReady);
}
