using System.Collections.Immutable;
using System.Globalization;

namespace TPNA_V2.Domain;

/// <summary>
/// The ordered rules of the measurement/binding step (TubesT rule-chain shape, A5). Each
/// rule reads facts that were already measured or proven elsewhere — it never mints an
/// identity, never guesses geometry and never relaxes a tolerance. All failures are
/// collected (not just the first) so the operator report is actionable.
/// </summary>
public enum BindingRule
{
    /// <summary>Descriptive profile data verified against the solid.</summary>
    ProfileMeasured,

    /// <summary>Wall thickness is physically plausible for the measured section.</summary>
    WallPlausible,

    /// <summary>A verified contour-equivalence identity exists.</summary>
    ContourEstablished,

    /// <summary>The axial length was measured.</summary>
    LengthKnown,

    /// <summary>Measured and listed lengths differ by a known unit factor (inch, metre).</summary>
    LengthUnitSuspect,

    /// <summary>Both ends were classified (not REVIEW_REQUIRED).</summary>
    EndsClassified,
}

/// <summary>One failed rule with the concrete evidence behind it.</summary>
public sealed record BindingFailure(BindingRule Rule, string Detail);

/// <summary>A non-blocking observation (e.g. a cutting list that disagrees with the measurement).</summary>
public sealed record BindingWarning(string Message);

/// <summary>
/// Facts the binding step is allowed to reason about. Primitives only: the rule chain has
/// no access to CAD types, so it cannot bypass geometric validation.
/// </summary>
public sealed record BindingFacts(
    string DefinitionId,
    double? SectionMinMm,
    double? WallMm,
    bool ProfileVerified,
    bool ContourEstablished,
    double? LengthMm,
    bool LeftEndClassified,
    bool RightEndClassified,
    double? CuttingListLengthMm);

/// <summary>Verdict of the binding step. Placement requires zero failures.</summary>
public sealed record BindingDecision(
    bool PlacementReady,
    ImmutableArray<BindingFailure> Failures,
    ImmutableArray<BindingWarning> Warnings)
{
    /// <summary>Cutting-list agreement tolerance, millimetres. A WARNING threshold only — never a product tolerance.</summary>
    public const double CuttingListWarningToleranceMm = 0.5;

    /// <summary>Relative tolerance for recognising a unit factor — a separate, much tighter gate than the warning.</summary>
    public const double UnitSuspectRelativeTolerance = 0.005;

    private static readonly double[] UnitFactors = { 25.4, 1000.0 };

    public static BindingDecision Evaluate(BindingFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var failures = new List<BindingFailure>();
        var warnings = new List<BindingWarning>();

        if (!facts.ProfileVerified)
            failures.Add(new BindingFailure(BindingRule.ProfileMeasured, "profile data is not verified against the solid"));

        if (facts.SectionMinMm is not > 0 || facts.WallMm is not > 0)
        {
            failures.Add(new BindingFailure(BindingRule.WallPlausible, "wall or section dimension is missing or non-positive"));
        }
        else if (facts.WallMm.Value * 2 >= facts.SectionMinMm.Value)
        {
            failures.Add(new BindingFailure(
                BindingRule.WallPlausible,
                $"wall {facts.WallMm.Value.ToString("F3", CultureInfo.InvariantCulture)} mm is not thinner than half the smallest section extent " +
                $"{facts.SectionMinMm.Value.ToString("F3", CultureInfo.InvariantCulture)} mm"));
        }

        if (!facts.ContourEstablished)
            failures.Add(new BindingFailure(BindingRule.ContourEstablished, "no verified contour-equivalence identity"));

        if (facts.LengthMm is not > 0)
        {
            failures.Add(new BindingFailure(BindingRule.LengthKnown, "axial length was not measured"));
        }
        else if (facts.CuttingListLengthMm is > 0)
        {
            double measured = facts.LengthMm.Value;
            double listed = facts.CuttingListLengthMm.Value;
            double ratio = Math.Max(measured, listed) / Math.Min(measured, listed);

            if (TryUnitFactor(ratio, out double factor))
            {
                failures.Add(new BindingFailure(
                    BindingRule.LengthUnitSuspect,
                    string.Create(CultureInfo.InvariantCulture,
                        $"measurement {measured:F3} mm vs cutting list {listed:F3} mm — ratio {ratio:F3} is about {factor:0.###}×, a unit mismatch, not a length drift")));
            }
            else
            {
                double delta = Math.Abs(measured - listed);
                if (delta > CuttingListWarningToleranceMm)
                {
                    warnings.Add(new BindingWarning(
                        string.Create(CultureInfo.InvariantCulture,
                            $"cutting list says {listed:F3} mm, measurement says {measured:F3} mm (Δ {delta:F3} mm) — measurement is authoritative")));
                }
            }
        }

        if (!facts.LeftEndClassified || !facts.RightEndClassified)
        {
            failures.Add(new BindingFailure(
                BindingRule.EndsClassified,
                !facts.LeftEndClassified && !facts.RightEndClassified
                    ? "both ends require review"
                    : !facts.LeftEndClassified ? "left end requires review" : "right end requires review"));
        }

        return new BindingDecision(failures.Count == 0, failures.ToImmutableArray(), warnings.ToImmutableArray());
    }

    private static bool TryUnitFactor(double ratio, out double factor)
    {
        foreach (double candidate in UnitFactors)
        {
            if (Math.Abs(ratio - candidate) <= candidate * UnitSuspectRelativeTolerance)
            {
                factor = candidate;
                return true;
            }
        }

        factor = 0;
        return false;
    }

    /// <summary>One-line operator summary, e.g. "ready" or "contour, length".</summary>
    public string Summary => PlacementReady
        ? "ready"
        : string.Join(", ", Failures.Select(f => f.Rule.ToString()));
}
