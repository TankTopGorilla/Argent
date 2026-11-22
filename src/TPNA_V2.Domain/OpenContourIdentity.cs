using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace TPNA_V2.Domain;

/// <summary>
/// A VERIFIED observation of an OPEN cross-section (channel / angle): the measured outline of the
/// section's single contour loop, normalised for comparison and reduced to a canonical
/// <see cref="Value"/>.
///
/// <para><b>Why this type exists (and is not a <see cref="ContourIdentity"/>).</b> The tube identity
/// stores a support-width profile — the width of the section along each ray. That quantity carries no
/// information about the outline's concavity, so for an open section it is blind exactly where it
/// matters: measured on the C 80x8 fixture, the convex-hull width function reports 0.0000 mm between
/// the channel and a solid bar of its own 80x35 bounding rectangle, and 0.0000 mm between the channel
/// and its mirror. The product's other width convention (rays from the area centroid) is not even
/// finite on a channel, because the centroid sits in the open notch and the rays escape through the
/// open face. Neither can identify an open section, so this type identifies it by its outline.
/// (Probe: <c>.hermes/plans/baselines/open-profiles/phase1-probe/width_probe2.py</c>.)</para>
///
/// <para><b>Section-frame identity — rotation is NOT quotiented out.</b> Two observations are
/// equivalent only when their outlines agree in the frame they were measured in, after translation is
/// removed. Rotation is deliberately not searched, because for both profiles this phase exists to
/// protect, a mirrored copy is congruent to the original under a <em>proper</em> rotation: a C 80x8
/// rotated 180° in its own plane <em>is</em> its mirror (it is centrosymmetric), and an equal-leg
/// angle rotated 90° is its mirror. Any rotation-invariant comparison would therefore silently merge
/// a left-opening part with a right-opening one, which decision D2 forbids. The consequence is
/// accepted and deliberate: a copy of the same part modelled in another pose is reported
/// <see cref="ContourRelation.Different"/> — a visible split, never a silent merge. The adapter must
/// present the section in the stock frame (open face down, web up) before issuing one of these.</para>
///
/// <para><b>Equality is not equivalence.</b> As with <see cref="ContourIdentity"/>, two identities
/// are EQUAL only when their canonical <see cref="Value"/> is byte-identical; whether two different
/// measurements denote the same section is the tolerance-based pairwise decision made by
/// <see cref="OpenContourEquivalence.Compare"/>.</para>
///
/// <para><b>Trust boundary.</b> The constructor is internal, like <see cref="ContourIdentity"/>'s:
/// the production minter is the recognition/isolation layer, and the domain tests have the grant.
/// <see cref="TryCreate"/> is public because its refusals are meant to reach an operator, and it can
/// only ever succeed on a single closed loop — a bore (≥ 2 loops) is refused by name.</para>
/// </summary>
public sealed class OpenContourIdentity : IEquatable<OpenContourIdentity>
{
    /// <summary>
    /// Resampling density. 360 matches the one sampling convention the rest of the product uses, and
    /// resolves the thinnest legs we nest: at 360 samples the arc-length step is 0.789 mm on a C 80x8
    /// (284 mm perimeter) and 1.222 mm on an L 110x110x9 (440 mm), i.e. 7-11 samples across an 8-9 mm
    /// wall. A feature thinner than the step is not resolvable by this identity.
    /// </summary>
    public const int SampleCount = 360;

    /// <summary>
    /// Comparison threshold for two outlines, reusing the contour rule in force
    /// (<see cref="ContourEquivalence.CoincidenceToleranceMm"/>, 0.1 mm, calibrated against the
    /// approved fixtures). It is NOT <see cref="ProfileDimensionTolerance.Mm"/> (0.05 mm): that rule
    /// screens specified dimensions only and its own documentation forbids reusing it as a geometric
    /// comparison.
    /// </summary>
    public const double CoincidenceToleranceMm = ContourEquivalence.CoincidenceToleranceMm;

    /// <summary>Serialization prefix, distinct from a tube identity's <c>cray1:</c>.</summary>
    internal const string ValuePrefix = "open1:";

    /// <summary>Serialisation quantum (0.0001 mm) — 1000x finer than the comparison tolerance.</summary>
    private const double QuantumMm = 0.0001;

    /// <summary>
    /// A vertex counts as extremal in +X when it is within this band of the maximum. It is the
    /// comparison tolerance on purpose: a vertex within <see cref="CoincidenceToleranceMm"/> of the
    /// extreme is not a different shape, so measurement noise of that size must not move the
    /// resampling anchor (and therefore must not split one part into two identities).
    /// </summary>
    private const double AnchorTieBandMm = CoincidenceToleranceMm;

    /// <summary>Below this area the outline bounds nothing and is refused.</summary>
    private const double DegenerateAreaMm2 = 1e-9;

    /// <summary>Canonical serialization of the normalised outline (identity value as data).</summary>
    public string Value { get; }

    /// <summary>The outline as issued, in the caller's order — the evidence this object carries.</summary>
    public ImmutableArray<(double X, double Y)> MeasuredLoopMm { get; }

    /// <summary>
    /// The comparison basis: <see cref="SampleCount"/> points at equal arc length, wound
    /// counter-clockwise, anchored at the extremal +X vertex (ties within the comparison tolerance
    /// resolved by +Y), with the outline's area centroid at the origin. Translation and winding of the
    /// input are already removed; a rotation of the input is NOT removed.
    ///
    /// <para><b>This is the identity VALUE's basis, not the comparison measure's.</b> The canonical
    /// <see cref="Value"/> is derived from these samples, so two observations of the same part in the
    /// same pose are byte-identical. The pairwise rule
    /// (<see cref="OpenContourEquivalence"/>) compares <see cref="OverlayMm"/> instead: an
    /// equal-arc resample puts samples where no vertex is, so a correspondence-free distance over
    /// these points carries a sampling-phase floor (measured: 0.239028 mm on the real U channel under
    /// a 180° rotation) that has nothing to do with the geometry.</para>
    /// </summary>
    public ImmutableArray<(double X, double Y)> OutlineMm { get; }

    /// <summary>
    /// The comparison basis for OPEN sections: the measured loop's own VERTICES, wound
    /// counter-clockwise, with the outline's area centroid at the origin. No resampling — every point
    /// is a point an inspector can measure on the part, including the corners an equal-arc resample
    /// jumps over.
    ///
    /// <para><b>Why the vertices and not <see cref="OutlineMm"/>.</b> The pairwise rule is
    /// correspondence-free (it must be, to see a 180° rotation without searching phase), and a
    /// correspondence-free distance between two equal-arc resamples is limited by the sampling phase,
    /// not by the shape. Measured on the real U fixture: 0.239028 mm over <see cref="OutlineMm"/>
    /// versus 0.000000 mm over the raw loop it was built from. The loop is the finer basis and the
    /// one whose residual is honestly zero.</para>
    /// </summary>
    public ImmutableArray<(double X, double Y)> OverlayMm { get; }

    /// <summary>Perimeter of the measured outline, mm.</summary>
    public double PerimeterMm { get; }

    /// <summary>Signed area of the measured outline, mm² (always positive: winding is normalised).</summary>
    public double SignedAreaMm2 { get; }

    /// <param name="loopMm">One measured contour loop of the section, in the section frame, mm.</param>
    /// <remarks>
    /// Internal by design: only the adapter may issue a verified identity, and only from an actual
    /// measurement. Throws for anything <see cref="TryCreate"/> would refuse.
    /// </remarks>
    internal OpenContourIdentity(ImmutableArray<(double X, double Y)> loopMm)
    {
        if (!TryBuild(loopMm, out ImmutableArray<(double X, double Y)> outline,
                out ImmutableArray<(double X, double Y)> overlay,
                out double perimeter, out double area, out string? refusal))
        {
            throw new ArgumentException(refusal, nameof(loopMm));
        }

        MeasuredLoopMm = loopMm;
        OutlineMm = outline;
        OverlayMm = overlay;
        PerimeterMm = perimeter;
        SignedAreaMm2 = area;
        Value = ValuePrefix + CanonicalForm(OutlineMm);
    }

    /// <summary>
    /// Issues an open-section identity from a section's contour loops, or refuses by name.
    /// </summary>
    /// <param name="loopsMm">Every contour loop of the section, in the section frame, mm.</param>
    /// <param name="identity">The identity, when the loops describe one open outline.</param>
    /// <param name="refusal">Why not, in words an operator can act on, when they do not.</param>
    /// <remarks>
    /// A closed tube presents as two loops (outer + bore) and is refused: an open identity must never
    /// be issued for one. A solid bar presents as a single convex loop and is accepted here on
    /// purpose — telling an open profile from a solid bar is recognition's classification job, and a
    /// second classifier in this type would put the answer in two places.
    /// </remarks>
    public static bool TryCreate(
        ImmutableArray<ImmutableArray<(double X, double Y)>> loopsMm,
        [NotNullWhen(true)] out OpenContourIdentity? identity,
        out string? refusal)
    {
        identity = null;

        if (loopsMm.IsDefaultOrEmpty)
        {
            refusal = "open section: the section has no contour loop, so there is nothing to identify.";
            return false;
        }

        if (loopsMm.Length != 1)
        {
            refusal = $"open section: {loopsMm.Length} contour loops - a bore means a closed tube, " +
                      "not an open profile, and an open identity must never be issued for one.";
            return false;
        }

        if (!TryBuild(loopsMm[0], out ImmutableArray<(double X, double Y)> outline,
                out ImmutableArray<(double X, double Y)> overlay,
                out double perimeter, out double area, out refusal))
        {
            return false;
        }

        identity = new OpenContourIdentity(loopsMm[0], outline, overlay, perimeter, area);
        refusal = null;
        return true;
    }

    private OpenContourIdentity(
        ImmutableArray<(double X, double Y)> measured,
        ImmutableArray<(double X, double Y)> outline,
        ImmutableArray<(double X, double Y)> overlay,
        double perimeter,
        double area)
    {
        MeasuredLoopMm = measured;
        OutlineMm = outline;
        OverlayMm = overlay;
        PerimeterMm = perimeter;
        SignedAreaMm2 = area;
        Value = ValuePrefix + CanonicalForm(OutlineMm);
    }

    // ------------------------------------------------------------------ normalisation

    /// <summary>
    /// Validates a loop and turns it into both bases: the canonical VALUE basis (<see
    /// cref="SampleCount"/> equal-arc samples anchored at the extremal +X vertex) and the comparison
    /// basis (<see cref="OverlayMm"/>, the loop's own centred vertices). CCW winding and the area
    /// centroid at the origin are common to both.
    /// </summary>
    private static bool TryBuild(
        ImmutableArray<(double X, double Y)> loopMm,
        out ImmutableArray<(double X, double Y)> outline,
        out ImmutableArray<(double X, double Y)> overlay,
        out double perimeter,
        out double area,
        [NotNullWhen(false)] out string? refusal)
    {
        outline = ImmutableArray<(double X, double Y)>.Empty;
        overlay = ImmutableArray<(double X, double Y)>.Empty;
        perimeter = 0;
        area = 0;

        if (loopMm.IsDefaultOrEmpty)
        {
            refusal = "open section: the section has no contour loop, so there is nothing to identify.";
            return false;
        }

        for (int i = 0; i < loopMm.Length; i++)
        {
            if (!double.IsFinite(loopMm[i].X) || !double.IsFinite(loopMm[i].Y))
            {
                refusal = $"open section: the outline has a non-finite coordinate at point {i}.";
                return false;
            }
        }

        if (loopMm.Length < 3)
        {
            refusal = $"open section: the outline has {loopMm.Length} points; an open profile needs at least 3.";
            return false;
        }

        double signed = SignedArea(loopMm);
        if (Math.Abs(signed) <= DegenerateAreaMm2)
        {
            refusal = "open section: the outline encloses " +
                      Math.Abs(signed).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                      " mm2; a degenerate outline is not a section.";
            return false;
        }

        ImmutableArray<(double X, double Y)> ccw = signed < 0 ? Reverse(loopMm) : loopMm;
        (double X, double Y) centroid = Centroid(ccw);
        ImmutableArray<(double X, double Y)> centred = Subtract(ccw, centroid.X, centroid.Y);
        int anchor = AnchorIndex(centred);

        perimeter = Perimeter(centred);
        if (!(perimeter > 0))
        {
            refusal = "open section: the outline has zero perimeter; every point is the same point.";
            return false;
        }

        outline = Resample(centred, anchor, perimeter);
        overlay = centred;
        area = Math.Abs(signed);
        refusal = null;
        return true;
    }

    /// <summary>Signed area (shoelace), positive for counter-clockwise, mm².</summary>
    private static double SignedArea(ImmutableArray<(double X, double Y)> loop)
    {
        double sum = 0;
        for (int i = 0; i < loop.Length; i++)
        {
            (double X, double Y) a = loop[i];
            (double X, double Y) b = loop[(i + 1) % loop.Length];
            sum += a.X * b.Y - b.X * a.Y;
        }

        return sum / 2.0;
    }

    /// <summary>Area centroid of a simple closed loop, mm.</summary>
    private static (double X, double Y) Centroid(ImmutableArray<(double X, double Y)> loop)
    {
        double cross = 0, x = 0, y = 0;
        for (int i = 0; i < loop.Length; i++)
        {
            (double X, double Y) a = loop[i];
            (double X, double Y) b = loop[(i + 1) % loop.Length];
            double cr = a.X * b.Y - b.X * a.Y;
            cross += cr;
            x += (a.X + b.X) * cr;
            y += (a.Y + b.Y) * cr;
        }

        double area = cross / 2.0;
        return (x / (6.0 * area), y / (6.0 * area));
    }

    /// <summary>
    /// Index of the anchor vertex: maximum +X projection, and among vertices within
    /// <see cref="AnchorTieBandMm"/> of that maximum, the highest (+Y). Independent of where the
    /// caller's loop starts, so a rotated vertex list cannot change the identity.
    /// </summary>
    private static int AnchorIndex(ImmutableArray<(double X, double Y)> loop)
    {
        double maxX = double.NegativeInfinity;
        for (int i = 0; i < loop.Length; i++) maxX = Math.Max(maxX, loop[i].X);

        int best = 0;
        double bestY = double.NegativeInfinity;
        for (int i = 0; i < loop.Length; i++)
        {
            (double X, double Y) p = loop[i];
            if (p.X < maxX - AnchorTieBandMm) continue;
            if (p.Y > bestY)
            {
                bestY = p.Y;
                best = i;
            }
        }

        return best;
    }

    private static double Perimeter(ImmutableArray<(double X, double Y)> loop)
    {
        double sum = 0;
        for (int i = 0; i < loop.Length; i++)
        {
            (double X, double Y) a = loop[i];
            (double X, double Y) b = loop[(i + 1) % loop.Length];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            sum += Math.Sqrt(dx * dx + dy * dy);
        }

        return sum;
    }

    /// <summary><see cref="SampleCount"/> points at equal arc length, starting at <paramref name="anchor"/>.</summary>
    private static ImmutableArray<(double X, double Y)> Resample(
        ImmutableArray<(double X, double Y)> loop, int anchor, double perimeter)
    {
        int n = loop.Length;
        var cumulative = new double[n + 1];
        for (int i = 0; i < n; i++)
        {
            (double X, double Y) a = loop[i];
            (double X, double Y) b = loop[(i + 1) % n];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            cumulative[i + 1] = cumulative[i] + Math.Sqrt(dx * dx + dy * dy);
        }

        double start = cumulative[anchor];
        double step = perimeter / SampleCount;

        var outline = ImmutableArray.CreateBuilder<(double X, double Y)>(SampleCount);
        for (int k = 0; k < SampleCount; k++)
        {
            double s = start + k * step;
            s -= perimeter * Math.Floor(s / perimeter);
            outline.Add(PointAt(loop, cumulative, s));
        }

        return outline.MoveToImmutable();
    }

    /// <summary>Point on the loop at arc length <paramref name="s"/> (already wrapped into [0, perimeter)).</summary>
    private static (double X, double Y) PointAt(
        ImmutableArray<(double X, double Y)> loop, double[] cumulative, double s)
    {
        int n = loop.Length;
        int low = 0, high = n;
        while (low + 1 < high)
        {
            int mid = (low + high) / 2;
            if (cumulative[mid] <= s) low = mid;
            else high = mid;
        }

        if (low >= n) low = n - 1;

        double segment = cumulative[low + 1] - cumulative[low];
        double fraction = segment > 0 ? (s - cumulative[low]) / segment : 0;
        (double X, double Y) a = loop[low];
        (double X, double Y) b = loop[(low + 1) % n];
        return (a.X + (b.X - a.X) * fraction, a.Y + (b.Y - a.Y) * fraction);
    }

    private static ImmutableArray<(double X, double Y)> Reverse(ImmutableArray<(double X, double Y)> loop)
    {
        var builder = ImmutableArray.CreateBuilder<(double X, double Y)>(loop.Length);
        for (int i = loop.Length - 1; i >= 0; i--) builder.Add(loop[i]);
        return builder.MoveToImmutable();
    }

    private static ImmutableArray<(double X, double Y)> Subtract(
        ImmutableArray<(double X, double Y)> loop, double x, double y)
    {
        var builder = ImmutableArray.CreateBuilder<(double X, double Y)>(loop.Length);
        for (int i = 0; i < loop.Length; i++) builder.Add((loop[i].X - x, loop[i].Y - y));
        return builder.MoveToImmutable();
    }

    // ------------------------------------------------------------------ canonical value

    /// <summary>
    /// Quantised, fully ordered serialization of the normalised outline. Deterministic: the same
    /// measured loop always yields byte-identical text, and the text is usable as a grouping key
    /// (<see cref="Equals(OpenContourIdentity)"/> and <see cref="GetHashCode"/> are ordinal over it).
    /// </summary>
    private static string CanonicalForm(ImmutableArray<(double X, double Y)> outline)
    {
        var builder = new StringBuilder(outline.Length * 22);
        foreach ((double x, double y) in outline)
        {
            builder.Append(Quantum(x)).Append(',').Append(Quantum(y)).Append(';');
        }

        return builder.ToString();
    }

    private static long Quantum(double value) =>
        (long)Math.Round(value / QuantumMm, MidpointRounding.AwayFromZero);

    // ------------------------------------------------------------------ equality

    public bool Equals(OpenContourIdentity? other) =>
        other is not null && string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is OpenContourIdentity other && Equals(other);

    public override int GetHashCode() => Value.GetHashCode(StringComparison.Ordinal);

    public static bool operator ==(OpenContourIdentity? left, OpenContourIdentity? right) =>
        ReferenceEquals(left, right) || (left is not null && left.Equals(right));

    public static bool operator !=(OpenContourIdentity? left, OpenContourIdentity? right) => !(left == right);

    public override string ToString() => Value;
}

/// <summary>
/// The pairwise RULE for open sections, applied to two <see cref="OpenContourIdentity"/>
/// observations. Deliberately separate from <see cref="ContourEquivalence"/>: that rule compares
/// support-width profiles and cannot see an open section's concavity, so an open identity must never
/// reach it — and cannot, because it is not a <see cref="ContourIdentity"/>.
///
/// <para><b>Rule (the user's locked decision).</b> Two observations are
/// <see cref="ContourRelation.Equivalent"/> when their measured outlines are the same shape to within
/// <see cref="OpenContourIdentity.CoincidenceToleranceMm"/>, either as drawn or after a 180° rotation
/// in the section plane. The user's words, which settle it: <i>"180 degree rotation of a channel is
/// the same part as it is. Its not different."</i></para>
///
/// <para><b>Measure.</b> A symmetric set-to-set Chebyshev Hausdorff distance, point-to-<b>segment</b>,
/// over each outline's own vertices — <c>max( maxᵢ minⱼ d(aᵢ, b), maxⱼ minᵢ d(bⱼ, a) )</c> — taking
/// the smaller of the two poses (<see cref="Pose.AsDrawn"/> and <see cref="Pose.Rotated180"/> about
/// the section centroid). Both directions are measured, so it is a genuine distance and not a
/// one-sided cover. Point-to-segment rather than point-to-point on purpose: a point set built by
/// resampling two curves samples them at different phases, which gives a point-to-point measure a
/// floor of half a sample step regardless of the shapes (measured: 0.239028 mm over the 360-point
/// outlines of the same channel under rot180, versus 0.000000 mm over the loops they came from).</para>
///
/// <para><b>Honest limit — what this measure CANNOT do.</b> Being correspondence-free is what makes
/// the 180° rotation findable without a phase search, and it is also the trade: the measure is
/// invariant to point ORDER as well as to phase, so it cannot tell "same shape, vertices in a
/// different order or winding" from "same shape, same order". It also cannot tell a dense sample of a
/// curve from a sparse one. Both are accepted; the identity <see cref="OpenContourIdentity.Value"/>
/// is what still distinguishes byte-level identity.</para>
///
/// <para><b>Not a hull, not an extent, never a bounding box.</b> The measure consumes the outline's
/// sampled POINTS and the edges between consecutive points. A hull or an extent comparison would make
/// a C channel indistinguishable from a solid bar of its own bounding rectangle — their support-width
/// profiles already agree to 0.0000 mm — which is the failure this type exists to prevent. Measured
/// with this measure: the real channel and its own bounding rectangle are 14.110123 mm apart, and the
/// synthetic C80x8 fixture pair is 8.000000 mm apart (the wall thickness, i.e. exactly the material
/// the solid bar adds), against a 0.1 mm rule.</para>
///
/// <para><b>Mirror.</b> Reported <see cref="ContourRelation.Equivalent"/> when — and only when — the
/// geometry says the mirror IS the rotation. A C 80x8 is centrosymmetric, so its 180° rotation is
/// exactly its mirror: under the user's ruling that rotation is the same part, its mirror therefore
/// groups too, and no measurement can say otherwise because the two point sets are identical. For a
/// shape where the two differ, the mirror does not match: the equal-leg angle's mirror is 52.654028 mm
/// from it in both poses while its rotation is 0.000000 mm, so the angle's mirror is
/// <see cref="ContourRelation.Different"/>. The rule never reports
/// <see cref="ContourRelation.MirrorOnly"/>: it performs no reflection search at all, because a
/// reflection search cannot be told apart from a rotation search on these profiles.</para>
/// </summary>
public static class OpenContourEquivalence
{
    /// <summary>The two poses the rule compares: as measured, and rotated 180° about the section centroid.</summary>
    private enum Pose
    {
        AsDrawn,
        Rotated180,
    }

    /// <summary>Compares two open-section observations pairwise.</summary>
    public static ContourRelation Compare(OpenContourIdentity a, OpenContourIdentity b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        if (a.OverlayMm.IsDefaultOrEmpty || b.OverlayMm.IsDefaultOrEmpty)
            return ContourRelation.Different;

        // Threshold-shaped, not "compute the exact distance and compare": the first point with no edge
        // within the rule rejects the pose, which is what a real job spends its comparisons on. A pair
        // of different sections then costs a handful of segment tests instead of a full scan.
        double tolerance = OpenContourIdentity.CoincidenceToleranceMm;
        if (Covers(a.OverlayMm, b.OverlayMm, Pose.AsDrawn, tolerance)) return ContourRelation.Equivalent;
        if (Covers(a.OverlayMm, b.OverlayMm, Pose.Rotated180, tolerance)) return ContourRelation.Equivalent;
        return ContourRelation.Different;
    }

    /// <summary>True when the two outlines lie within <paramref name="tolerance"/> in the given pose.</summary>
    private static bool Covers(
        ImmutableArray<(double X, double Y)> a, ImmutableArray<(double X, double Y)> b,
        Pose pose, double tolerance) =>
        CoversOneWay(a, b, pose, tolerance) && CoversOneWay(b, a, pose, tolerance);

    /// <summary>
    /// Every point of <paramref name="from"/> has an edge of <paramref name="to"/> within
    /// <paramref name="tolerance"/>. Stops at the first point that does not — the early exit.
    /// </summary>
    private static bool CoversOneWay(
        ImmutableArray<(double X, double Y)> from, ImmutableArray<(double X, double Y)> to,
        Pose pose, double tolerance)
    {
        Polyline target = Polyline.Of(to, pose);

        for (int i = 0; i < from.Length; i++)
        {
            if (target.NearestDistance(from[i]) > tolerance) return false;
        }

        return true;
    }

    /// <summary>
    /// The measured distance between two outlines: the smaller of the as-drawn and the 180°-rotated
    /// symmetric Hausdorff distances, in mm. <c>0</c> means the two outlines coincide exactly;
    /// <see cref="double.PositiveInfinity"/> means one of them carries no comparison basis at all.
    /// Public so a test can pin the measure itself — and its negative control — instead of only the
    /// verdict it happens to produce.
    /// </summary>
    public static double Distance(OpenContourIdentity a, OpenContourIdentity b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        if (a.OverlayMm.IsDefaultOrEmpty || b.OverlayMm.IsDefaultOrEmpty)
            return double.PositiveInfinity;

        double asDrawn = SymmetricDistance(a.OverlayMm, b.OverlayMm, Pose.AsDrawn);
        if (asDrawn <= OpenContourIdentity.CoincidenceToleranceMm)
            return asDrawn;

        double rotated = SymmetricDistance(a.OverlayMm, b.OverlayMm, Pose.Rotated180);
        return Math.Min(asDrawn, rotated);
    }

    /// <summary>
    /// <c>max( maxᵢ minⱼ d(aᵢ, edgeⱼ of b), maxⱼ minᵢ d(bⱼ, edgeᵢ of a) )</c> in the given pose.
    /// </summary>
    private static double SymmetricDistance(
        ImmutableArray<(double X, double Y)> a, ImmutableArray<(double X, double Y)> b, Pose pose) =>
        Math.Max(OneWayCover(a, b, pose), OneWayCover(b, a, pose));

    /// <summary>
    /// The largest distance from any point of <paramref name="from"/> to the nearest edge of
    /// <paramref name="to"/>. Edges are ordered by their minimum X so a point skips every edge whose X
    /// span cannot possibly hold it — the property that keeps a real job's pairwise cost sub-ms.
    /// </summary>
    private static double OneWayCover(
        ImmutableArray<(double X, double Y)> from, ImmutableArray<(double X, double Y)> to, Pose pose)
    {
        Polyline target = Polyline.Of(to, pose);
        double worst = 0;

        for (int i = 0; i < from.Length; i++)
        {
            (double X, double Y) p = from[i];
            double nearest = target.NearestDistance(p);
            if (nearest > worst) worst = nearest;
        }

        return worst;
    }

    /// <summary>
    /// One closed outline read as a polyline of its own consecutive vertices, in one pose, with the
    /// edges ordered by their minimum X. Built once per comparison direction, never per point.
    /// </summary>
    private readonly struct Polyline
    {
        private readonly ImmutableArray<(double X, double Y)> _points;
        private readonly bool _rotated;
        private readonly int[] _edgeByMinX;
        private readonly double[] _edgeMinX;
        private readonly double[] _edgeMaxX;

        private Polyline(
            ImmutableArray<(double X, double Y)> points, bool rotated, int[] edgeByMinX,
            double[] edgeMinX, double[] edgeMaxX)
        {
            _points = points;
            _rotated = rotated;
            _edgeByMinX = edgeByMinX;
            _edgeMinX = edgeMinX;
            _edgeMaxX = edgeMaxX;
        }

        internal static Polyline Of(ImmutableArray<(double X, double Y)> points, Pose pose)
        {
            bool rotated = pose == Pose.Rotated180;
            int n = points.Length;
            var edgeMinX = new double[n];
            var edgeMaxX = new double[n];
            var edgeByMinX = new int[n];

            for (int j = 0; j < n; j++)
            {
                (double X, double Y) a = points[j];
                (double X, double Y) b = points[(j + 1) % n];
                double ax = rotated ? -a.X : a.X;
                double bx = rotated ? -b.X : b.X;
                edgeMinX[j] = Math.Min(ax, bx);
                edgeMaxX[j] = Math.Max(ax, bx);
                edgeByMinX[j] = j;
            }

            Array.Sort(edgeByMinX, (i, k) => edgeMinX[i].CompareTo(edgeMinX[k]));
            return new Polyline(points, rotated, edgeByMinX, edgeMinX, edgeMaxX);
        }

        /// <summary>Distance from <paramref name="p"/> to the nearest edge of this polyline, mm.</summary>
        internal double NearestDistance((double X, double Y) p)
        {
            int n = _points.Length;
            double nearest = double.MaxValue;

            for (int idx = 0; idx < n; idx++)
            {
                int j = _edgeByMinX[idx];
                if (_edgeMinX[j] > p.X + nearest) break;      // ordered: nothing later can beat it
                if (_edgeMaxX[j] < p.X - nearest) continue;   // entirely left of the best-so-far

                (double X, double Y) a = _points[j];
                (double X, double Y) b = _points[(j + 1) % n];
                double d = _rotated
                    ? SegmentDistance(p.X, p.Y, -a.X, -a.Y, -b.X, -b.Y)
                    : SegmentDistance(p.X, p.Y, a.X, a.Y, b.X, b.Y);
                if (d < nearest) nearest = d;
            }

            return nearest;
        }

        /// <summary>
        /// Chebyshev distance from a point to a closed segment, exactly.
        ///
        /// <para><c>f(t) = max(|rx − t·dx|, |ry − t·dy|)</c> is convex and piecewise linear on
        /// <c>[0,1]</c>, so its minimum is at an endpoint, where one axis deviation is zero, or where
        /// the two are equal — the four candidate families evaluated here. Chebyshev is not Euclidean,
        /// so a dot-product projection would NOT give the minimum.</para>
        /// </summary>
        internal static double SegmentDistance(
            double px, double py, double ax, double ay, double bx, double by)
        {
            double dx = bx - ax, dy = by - ay;
            if (dx * dx + dy * dy <= 1e-18)
                return Math.Max(Math.Abs(px - ax), Math.Abs(py - ay));

            double rx = px - ax, ry = py - ay;

            // t = 0 and t = 1.
            double best = Math.Min(
                Math.Max(Math.Abs(rx), Math.Abs(ry)),
                Math.Max(Math.Abs(rx - dx), Math.Abs(ry - dy)));

            // t where the X deviation is zero, and where the Y deviation is zero.
            if (Math.Abs(dx) > 1e-18)
            {
                double t = rx / dx;
                if (t >= 0 && t <= 1) best = Math.Min(best, Math.Abs(ry - t * dy));
            }

            if (Math.Abs(dy) > 1e-18)
            {
                double t = ry / dy;
                if (t >= 0 && t <= 1) best = Math.Min(best, Math.Abs(rx - t * dx));
            }

            // The two points where the deviations are equal: rx − t·dx = ±(ry − t·dy).
            if (Math.Abs(dx - dy) > 1e-18)
            {
                double t = (rx - ry) / (dx - dy);
                if (t >= 0 && t <= 1)
                    best = Math.Min(best, Math.Max(Math.Abs(rx - t * dx), Math.Abs(ry - t * dy)));
            }

            if (Math.Abs(dx + dy) > 1e-18)
            {
                double t = (rx + ry) / (dx + dy);
                if (t >= 0 && t <= 1)
                    best = Math.Min(best, Math.Max(Math.Abs(rx - t * dx), Math.Abs(ry - t * dy)));
            }

            return best;
        }
    }
}
