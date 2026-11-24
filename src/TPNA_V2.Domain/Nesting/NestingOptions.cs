using System.Collections.Immutable;

namespace TPNA_V2.Domain;

/// <summary>
/// Constructive variants, typed instead of TubesT's magic strategy ids 12..21. Adding a
/// variant means: one enum value, one sort/selection arm, one test — never a config switch.
/// </summary>
public enum NestStrategy
{
    /// <summary>Sort descending by length; first tube that accepts the part, earliest gap.</summary>
    FirstFitDecreasing,

    /// <summary>Sort descending by length; the gap with the least residual space across all tubes.</summary>
    BestFitDecreasing,

    /// <summary>Seeded GRASP over part order, best plan kept. Attempt 0 is the best-fit order.</summary>
    RandomizedBestFit,

    /// <summary>Evaluates FFD, Best Fit, and Randomised Best Fit and keeps the best plan for the objective.</summary>
    AutoBest,
}

/// <summary>Optimization objective used when scoring candidate plans.</summary>
public enum NestObjective
{
    /// <summary>Fewest unplaced parts, then fewest stock bars, then lowest total leftover waste.</summary>
    MinimizeStocks = 0,

    /// <summary>Fewest unplaced parts, then fewest stock bars, then highest single longest leftover, then lowest total waste.</summary>
    MaximizeLongestRemnant = 1,
}

/// <summary>Knobs of one nesting run. Values are validated by <see cref="Nester"/>.</summary>
public sealed record NestingOptions
{
    public NestStrategy Strategy { get; init; } = NestStrategy.BestFitDecreasing;

    /// <summary>Objective used to rank candidate plans in randomized and auto-best modes.</summary>
    public NestObjective Objective { get; init; } = NestObjective.MinimizeStocks;

    /// <summary>Order permutations tried by <see cref="NestStrategy.RandomizedBestFit"/> (including attempt 0).</summary>
    public int RandomAttempts { get; init; } = 32;

    /// <summary>Seed base. The same seed and input always produce the same plan.</summary>
    public int Seed { get; init; } = 12345;
}

/// <summary>One constructive strategy's summary metrics for side-by-side comparison.</summary>
public sealed record StrategyBenchmark(
    NestStrategy Strategy,
    int Stocks,
    int Unplaced,
    double Utilization,
    double LongestRemnantMm,
    double TotalWasteMm);

/// <summary>Why one instance could not be placed. Carries the length so the report is actionable.</summary>
public sealed record UnplacedPart(PartInstanceId InstanceId, double LengthMm, string Reason);

/// <summary>
/// Result of one nesting run. <see cref="UnsupportedReason"/> is set only when a
/// precondition failed (no plan exists at all); parts that simply do not fit are a valid
/// plan with explicit unplaced entries.
/// </summary>
public sealed class NestOutcome
{
    private NestOutcome(
        NestResult? result,
        string? unsupportedReason,
        ImmutableArray<UnplacedPart> unplaced,
        ImmutableArray<string> warnings)
    {
        Result = result;
        UnsupportedReason = unsupportedReason;
        Unplaced = unplaced;
        Warnings = warnings;
    }

    public NestResult? Result { get; }

    public string? UnsupportedReason { get; }

    public ImmutableArray<UnplacedPart> Unplaced { get; }

    public ImmutableArray<string> Warnings { get; }

    public bool IsSuccess => Result is not null;

    public static NestOutcome Success(
        NestResult result,
        ImmutableArray<UnplacedPart> unplaced,
        ImmutableArray<string> warnings) =>
        new(result ?? throw new ArgumentNullException(nameof(result)), null, unplaced, warnings);

    public static NestOutcome Unsupported(string reason) =>
        new(null, reason ?? throw new ArgumentNullException(nameof(reason)),
            ImmutableArray<UnplacedPart>.Empty, ImmutableArray<string>.Empty);
}
