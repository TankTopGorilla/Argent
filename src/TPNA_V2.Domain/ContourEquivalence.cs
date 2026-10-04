namespace TPNA_V2.Domain;

/// <summary>Pairwise result of comparing two verified contour observations.</summary>
public enum ContourRelation
{
    /// <summary>Profiles coincide within the working tolerance under an in-plane rotation.</summary>
    Equivalent,

    /// <summary>Profiles do not coincide — these are different cross-sections.</summary>
    Different,

    /// <summary>
    /// Profiles coincide ONLY under a mirrored section orientation. Mirrored/special-section
    /// equivalence is an OPEN product decision (architecture §8) — callers must fail closed
    /// to review, never to a silent group or a silent split.
    /// </summary>
    MirrorOnly,
}

/// <summary>
/// The product's contour-equivalence RULE, applied pairwise to two verified
/// <see cref="ContourIdentity"/> observations. This is where a grouping decision is made;
/// carrying a <see cref="ContourIdentity"/> only proves a part has a measured contour.
///
/// <para><b>Working threshold (correction pass, item 4).</b>
/// <see cref="CoincidenceToleranceMm"/> is the current MEASURED/WORKING contour-comparison
/// threshold, calibrated against the approved fixtures (same-nominal-profile parts differ in
/// their modelled contour by ~7e-3..4.3e-2 mm; genuinely different shapes differ by
/// millimetres). It is NOT the owner's approved 0.05 mm width/height/wall tolerance
/// (<see cref="ProfileDimensionTolerance"/>), which screens nominal dimensions only — the two
/// are separate rules with separate evidence, neither one is derived from or substituted by
/// the other. Passing this comparison is NOT a general proof that arbitrary cross-sections are
/// equivalent: it says the two measured profiles coincide within this working tolerance under
/// an in-plane rotation. Both numeric rules are unchanged by the correction pass.</para>
///
/// <para><b>Rule (fail-closed).</b> Two contours are <see cref="ContourRelation.Equivalent"/>
/// only when their outer and inner support-width profiles, sampled clear of the cut ends,
/// coincide pointwise within the tolerance under a continuous in-plane rotation
/// (fractional-phase aligned). A match that exists only under reflection is
/// <see cref="ContourRelation.MirrorOnly"/>; anything else is <see cref="ContourRelation.Different"/>.</para>
/// </summary>
public static class ContourEquivalence
{
    /// <summary>
    /// Current measured/working contour-comparison threshold in mm. NOT the approved 0.05 mm
    /// dimension-screening tolerance, NOT a clearance/planarity/kernel tolerance, and not a
    /// general equivalence proof. Flagged for product ratification (architecture §8).
    /// </summary>
    public const double CoincidenceToleranceMm = 0.1;

    /// <summary>
    /// Coarse candidate-pruning gate for integer phase shifts ONLY (never the verdict): within
    /// one sample a steep width profile can drift far in phase error, so the coarse gate must
    /// stay loose; the refined fractional comparison decides.
    /// </summary>
    private const double CoarseGateMm = 1.0;

    /// <summary>Compares two verified contour observations pairwise.</summary>
    public static ContourRelation Compare(ContourIdentity a, ContourIdentity b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        if (a.OuterWidthsMm.Length != b.OuterWidthsMm.Length) return ContourRelation.Different;

        if (Matches(a, b, mirror: false)) return ContourRelation.Equivalent;
        if (Matches(a, b, mirror: true)) return ContourRelation.MirrorOnly;
        return ContourRelation.Different;
    }

    /// <summary>
    /// Pointwise profile coincidence under continuous in-plane rotation (fractional-phase
    /// aligned: measurement gauge and sub-degree placement differences mean integer shifts
    /// alone overstate disagreement). With <paramref name="mirror"/> the second profile is
    /// compared reversed — used to DETECT mirror-only matches, not to accept them.
    /// </summary>
    private static bool Matches(ContourIdentity a, ContourIdentity b, bool mirror)
    {
        int n = a.OuterWidthsMm.Length;

        // Coarse pass: rank integer shifts, then refine the best few fractionally.
        var coarse = new double[n];
        for (int s = 0; s < n; s++)
        {
            coarse[s] = Deviation(a, b, mirror, s, n);
        }

        double best = double.MaxValue;
        foreach (int s in coarse.Select((dev, idx) => (dev, idx)).OrderBy(c => c.dev).Take(4).Select(c => c.idx))
        {
            if (coarse[s] > CoarseGateMm) break;
            for (double d = -1.0; d <= 1.0001; d += 0.05)
            {
                double dev = Deviation(a, b, mirror, s + d, n);
                if (dev < best) best = dev;
            }
        }

        return best <= CoincidenceToleranceMm;
    }

    private static double Deviation(ContourIdentity a, ContourIdentity b, bool mirror, double shift, int n)
    {
        double max = 0;
        for (int i = 0; i < n; i++)
        {
            double j = mirror ? -i + shift : i + shift;
            double d1 = Math.Abs(a.OuterWidthsMm[i] - Sample(b.OuterWidthsMm, j, n));
            if (d1 > max) max = d1;
            double d2 = Math.Abs(a.InnerWidthsMm[i] - Sample(b.InnerWidthsMm, j, n));
            if (d2 > max) max = d2;
            if (max > CoarseGateMm * 2) return max; // early out only above any gate
        }

        return max;
    }

    /// <summary>Linear-interpolated sample with wraparound (fractional phase support).</summary>
    private static double Sample(System.Collections.Immutable.ImmutableArray<double> arr, double idx, int n)
    {
        double x = ((idx % n) + n) % n;
        int i0 = (int)x;
        double f = x - i0;
        double a0 = arr[i0];
        double a1 = arr[(i0 + 1) % n];
        return a0 + (a1 - a0) * f;
    }
}
