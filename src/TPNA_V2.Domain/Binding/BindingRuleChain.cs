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

    /// <summary>Both ends were classified (not REVIEW_REQUIRED).</summary>
    EndsClassified,
}

/// <summary>One failed rule with the concrete evidence behind it.</summary>
public sealed record BindingFailure(BindingRule Rule, string Detail);

/// <summary>A non-blocking observation about this part's measurement.</summary>
public sealed record BindingWarning(string Message);

/// <summary>
/// Facts the binding step is allowed to reason about. Primitives only: the rule chain has
/// no access to CAD types, so it cannot bypass geometric validation.
///
/// <para><b>There is no listed-length fact.</b> A "listed length" member used to exist only to
/// compare a measurement against a <c>PartTable.csv</c> cell; that file is no longer an input, the
/// measurement is the only length the product knows, and a rule comparing the two had nothing left
/// to compare. Its two consumers went with it: the <c>LengthUnitSuspect</c> failure and the
/// "measurement is authoritative" warning. Placement outcomes are unchanged — the warning was
/// non-blocking, and the one failure it could raise fired only when a list disagreed by a unit
/// factor, which the recogniser's own measurement gate already catches.</para>
/// </summary>
public sealed record BindingFacts(
    string DefinitionId,
    double? SectionMinMm,
    double? WallMm,
    bool ProfileVerified,
    bool ContourEstablished,
    double? LengthMm,
    bool LeftEndClassified,
    bool RightEndClassified);

/// <summary>Verdict of the binding step. Placement requires zero failures.</summary>
public sealed record BindingDecision(
    bool PlacementReady,
    ImmutableArray<BindingFailure> Failures,
    ImmutableArray<BindingWarning> Warnings)
{
    public static BindingDecision Evaluate(BindingFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var failures = new List<BindingFailure>();
        // The warnings channel is kept: BindingDecision is the public verdict shape and a caller
        // distinguishes "no warning" from "no channel". Today no rule in this chain emits one — the
        // only producer was the measurement-vs-list comparison, which went when the list did — but
        // the list is returned empty rather than removed so the contract is stable.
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

    /// <summary>One-line operator summary, e.g. "ready" or "contour, length".</summary>
    public string Summary => PlacementReady
        ? "ready"
        : string.Join(", ", Failures.Select(f => f.Rule.ToString()));
}
