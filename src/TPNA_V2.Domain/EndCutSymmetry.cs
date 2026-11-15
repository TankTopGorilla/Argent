using System.Globalization;

namespace TPNA_V2.Domain;

/// <summary>
/// Whether a part's two ends can be exchanged without changing what the saw is asked to cut.
///
/// <para><b>Why this exists.</b> <see cref="StockFrameBuilder"/> maps a measured part into the
/// stock frame with an axis sign chosen by recognition (<c>DetectAxis</c>'s canonical-sign branch
/// tests the world-axis components, so it says nothing about the part). A part whose two ends are
/// interchangeable has no usable handedness and nothing needs saying; any other part may be
/// exported as the axial mirror of the cutting list, with both ends still named and both angles
/// still right. Recognition cannot resolve that — the only statement of intent is the cutting
/// list's own Left/Right cells — so callers must DISCLOSE the ambiguity, never guess an
/// orientation.</para>
///
/// <para><b>What "symmetric" means here: the cut description, not the material map.</b> Two ends
/// are swappable when they ask for the same cut within the measured resolution — same kind, same
/// normal-vs-axis angle, or the same multiset of regions for a complex end. That is the statement
/// the report's cut schedule makes and the statement a silent mirror falsifies. Comparing the two
/// <see cref="EndProfile"/>s instead would be wrong in both directions: their equality is exact
/// (<see cref="EndProfile.Equals(EndProfile?)"/> is a <c>SequenceEqual</c>), while two nominally
/// identical miters carry tessellation residue, and the two ends sample the same section in
/// opposite θ directions — so every <c>45/45</c> part would be called asymmetric and warned about.
/// Whether the material maps mirror-match is a different, unreported question, and it is named in
/// the warning text: <i>the ends differ</i> is a claim about the cut, never about the material.</para>
///
/// <para><b>Fail closed.</b> A <see cref="ReviewRequiredEndCut"/> is never swappable — not even
/// against itself: it carries no measured shape, so interchangeability cannot be proven (PRD §4:
/// equal values alone never prove a valid cut). An unrecognised subtype is likewise never
/// swappable, because this type cannot reason about it.</para>
///
/// <para>Pure arithmetic on value types: no CAD, no state, no geometry.</para>
/// </summary>
public static class EndCutSymmetry
{
    /// <summary>
    /// Angle agreement for "the same cut" (degrees). Fifty times tighter than the classifier's own
    /// 0.5° normal-cluster resolution, which is what keeps measurement noise from both inventing an
    /// asymmetry and hiding one. A WARNING threshold only — never a product tolerance.
    /// </summary>
    public const double AngleToleranceDeg = 0.01;

    /// <summary>
    /// Region-area agreement for two complex ends (mm²). The Phase-0.1 region-agreement figure
    /// (P6's two regions measure 537.84 / 317.84), so a real cope difference is seen and noise is
    /// not.
    /// </summary>
    public const double AreaToleranceMm2 = 0.2;

    /// <summary>
    /// True when swapping <paramref name="a"/> and <paramref name="b"/> cannot change the cut
    /// instruction; false when the part is asymmetric and its export orientation must be disclosed.
    /// </summary>
    /// <param name="a">One end (the measured left end, by the naming the caller uses).</param>
    /// <param name="b">The other end.</param>
    /// <param name="why">
    /// <c>null</c> exactly when the result is <c>true</c>; otherwise one sentence naming both ends,
    /// ready to be embedded in an operator warning.
    /// </param>
    /// <exception cref="ArgumentNullException">either end is null.</exception>
    public static bool AreSwappable(EndCut a, EndCut b, out string? why)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        bool swappable = a switch
        {
            SquareEndCut => b is SquareEndCut,
            SimpleEndCut left => b is SimpleEndCut right
                && Math.Abs(left.NormalAngleDeg - right.NormalAngleDeg) <= AngleToleranceDeg,
            ComplexEndCut left => b is ComplexEndCut right && SameRegions(left, right),
            // ReviewRequired AND any subtype this type does not know: never provable.
            _ => false,
        };

        why = swappable ? null : Describe(a, b);
        return swappable;
    }

    /// <summary>
    /// Two complex ends ask for the same cut when their region multisets match one-to-one within
    /// <see cref="AreaToleranceMm2"/>. Order is irrelevant — the regions are emitted sorted by
    /// angle, so a mirrored end lists the same faces in the same order — and each region of one end
    /// is paired with exactly one region of the other, so a duplicated region cannot stand in for a
    /// missing one.
    /// </summary>
    private static bool SameRegions(ComplexEndCut a, ComplexEndCut b)
    {
        if (a.Regions.Length != b.Regions.Length)
            return false;

        bool[] paired = new bool[b.Regions.Length];
        foreach (CutFaceRegion region in a.Regions)
        {
            int match = -1;
            for (int i = 0; i < b.Regions.Length; i++)
            {
                CutFaceRegion candidate = b.Regions[i];
                if (paired[i])
                    continue;
                if (Math.Abs(candidate.NormalAngleDeg - region.NormalAngleDeg) <= AngleToleranceDeg
                    && Math.Abs(candidate.AreaMm2 - region.AreaMm2) <= AreaToleranceMm2)
                {
                    match = i;
                    break;
                }
            }

            if (match < 0)
                return false;

            paired[match] = true;
        }

        return true;
    }

    /// <summary>
    /// The invariant evidence sentence: what each end actually is, in the same words the cut
    /// schedule uses for that shape. It never says which end "should" be left.
    /// </summary>
    private static string Describe(EndCut a, EndCut b) =>
        string.Create(CultureInfo.InvariantCulture, $"the left end is {One(a)} and the right end is {One(b)}");

    /// <summary>One end in operator vocabulary (degrees, invariant formatting, no invented angle).</summary>
    private static string One(EndCut end) => end switch
    {
        SquareEndCut => "a square end",
        SimpleEndCut simple => Degrees(simple.NormalAngleDeg) + " miter",
        ComplexEndCut complex => complex.Regions.Length == 1
            ? Degrees(complex.Regions[0].NormalAngleDeg) + " single-region complex end"
            : complex.Regions.Length + "-region complex end ("
              + string.Join(" / ", complex.Regions.Select(r => Degrees(r.NormalAngleDeg))) + ")",
        ReviewRequiredEndCut review => "a review-required end (" + OneLine(review.Reason) + ")",
        // Fail closed: an unknown subtype is named, never described as a cut.
        _ => "an unrecognised end-cut type (" + end.GetType().Name + ")",
    };

    /// <summary>
    /// An angle in the product's own convention. The unit ("(normal-vs-axis)") is stated once by the
    /// warning that embeds this sentence, never repeated per end.
    /// </summary>
    private static string Degrees(double degrees) =>
        degrees.ToString("F3", CultureInfo.InvariantCulture) + "°";

    /// <summary>A reason is one line: this text is embedded in a report bullet.</summary>
    private static string OneLine(string text) =>
        text.Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');
}
