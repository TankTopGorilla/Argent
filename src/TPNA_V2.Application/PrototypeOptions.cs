using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>One prototype run's resolved configuration.</summary>
/// <remarks>
/// <para><b>There is no cutting-list member, on purpose.</b> A shop exports STEP from SolidWorks and
/// nobody there hand-authors a <c>PartTable.csv</c>, so <see cref="PartsDirectory"/> alone defines
/// what to nest: every discovered file is requested once, and <see cref="Quantities"/> is the only
/// per-part input left. The member is trailing and optional so a caller that needs no quantity
/// override says nothing, exactly like a run with no flags.</para>
/// </remarks>
public sealed record PrototypeOptions(
    string PartsDirectory,
    double StockLengthMm,
    double StartGapMm,
    double InterPartGapMm,
    double RightClampDeadzoneMm,
    string Strategy,
    string Format,
    string WorkerPath,
    TimeSpan Timeout,
    string OutputDirectory,
    bool AllowCommonCuts = false,
    double KerfMm = 0,
    ImmutableArray<StockBatch> StockBatches = default,
    double RemnantThresholdMm = 300,
    ImmutableArray<PartQuantity> Quantities = default,
    ImmutableArray<string> PartFiles = default,
    NestObjective Objective = NestObjective.MinimizeStocks,
    ImmutableArray<ProfileStockRack> ProfileStockRacks = default,
    CutAngleDisplayMode CutAngleDisplay = CutAngleDisplayMode.NormalVsAxis,
    string? DefaultMaterialKey = null,
    bool AllowUnlistedProfileFallback = true,
    IReadOnlyList<PartRepairSpec>? Repairs = null,
    double HeadTrimMm = 0,
    bool AllowClampTailRecovery = false)
{
    /// <summary>
    /// Optional per-part profile corrections validated through <see cref="ProfileRepair.TryApply"/>
    /// before the binding gate. Defaults to an empty list when omitted.
    /// </summary>
    public IReadOnlyList<PartRepairSpec> Repairs { get; init; } = Repairs ?? Array.Empty<PartRepairSpec>();

    /// <summary>
    /// Optional head-trim (end-trim / facing cut) allowance removed from the raw stock start (mm).
    /// Must be finite and non-negative; when positive, consumes <c>HeadTrimMm + KerfMm</c> at bar start.
    /// </summary>
    public double HeadTrimMm { get; init; } = ValidateHeadTrimMm(HeadTrimMm);

    private static double ValidateHeadTrimMm(double value) =>
        double.IsFinite(value) && value >= 0
            ? value
            : throw new ArgumentException("Head trim must be finite and non-negative.", nameof(HeadTrimMm));
}
