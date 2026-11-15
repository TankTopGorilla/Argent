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
    /// input are already removed; a rotation of the input is NOT removed, by design.
    /// </summary>
    public ImmutableArray<(double X, double Y)> OutlineMm { get; }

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
                out double perimeter, out double area, out string? refusal))
        {
            throw new ArgumentException(refusal, nameof(loopMm));
        }

        MeasuredLoopMm = loopMm;
        OutlineMm = outline;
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
                out double perimeter, out double area, out refusal))
        {
            return false;
        }

        identity = new OpenContourIdentity(loopsMm[0], outline, perimeter, area);
        refusal = null;
        return true;
    }

    private OpenContourIdentity(
        ImmutableArray<(double X, double Y)> measured,
        ImmutableArray<(double X, double Y)> outline,
        double perimeter,
        double area)
    {
        MeasuredLoopMm = measured;
        OutlineMm = outline;
        PerimeterMm = perimeter;
        SignedAreaMm2 = area;
        Value = ValuePrefix + CanonicalForm(OutlineMm);
    }

    // ------------------------------------------------------------------ normalisation

    /// <summary>
    /// Validates a loop and turns it into the comparison basis: CCW winding, area centroid at the
    /// origin, <see cref="SampleCount"/> equal-arc-length samples anchored at the extremal +X vertex.
    /// </summary>
    private static bool TryBuild(
        ImmutableArray<(double X, double Y)> loopMm,
        out ImmutableArray<(double X, double Y)> outline,
        out double perimeter,
        out double area,
        [NotNullWhen(false)] out string? refusal)
    {
        outline = ImmutableArray<(double X, double Y)>.Empty;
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
/// <para><b>Rule.</b> Two observations are <see cref="ContourRelation.Equivalent"/> only when their
/// normalised outlines agree pointwise within <see cref="OpenContourIdentity.CoincidenceToleranceMm"/>
/// under a phase alignment of at most ±2 samples. The phase window absorbs the resampling anchor
/// moving by a sample or two on a noisy measurement; it is 0.56% of the perimeter and is not a
/// rotation search, so it cannot turn a rotated or mirrored part into an equivalent one.</para>
///
/// <para><b>Mirror.</b> Never reported equivalent, and never reported
/// <see cref="ContourRelation.MirrorOnly"/> either: for the achiral profiles in scope (C channel,
/// equal-leg angle) a mirror image is congruent to the original under a proper rotation, so a
/// reflection-only match cannot be distinguished from a rotation match — "mirror" and "rotated" are
/// the same measurement here. The rule therefore does no reflection matching at all, which satisfies
/// D2's "no silent merges" by construction: a mirror is
/// <see cref="ContourRelation.Different"/>.</para>
/// </summary>
public static class OpenContourEquivalence
{
    /// <summary>Phase alignment window, in samples of the <see cref="OpenContourIdentity.SampleCount"/>-point outline.</summary>
    private const int PhaseWindowSamples = 2;

    /// <summary>Compares two open-section observations pairwise.</summary>
    public static ContourRelation Compare(OpenContourIdentity a, OpenContourIdentity b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        if (a.OutlineMm.Length != b.OutlineMm.Length) return ContourRelation.Different;

        return OutlineDeviation(a.OutlineMm, b.OutlineMm) <= OpenContourIdentity.CoincidenceToleranceMm
            ? ContourRelation.Equivalent
            : ContourRelation.Different;
    }

    /// <summary>
    /// Largest pointwise Chebyshev deviation between the two outlines, minimised over a
    /// ±<see cref="PhaseWindowSamples"/> phase alignment.
    /// </summary>
    /// <remarks>
    /// The outline is the ONLY thing this comparison looks at. Any fallback to a width profile —
    /// bounding box, hull extent, centroid rays — makes a channel indistinguishable from a solid bar
    /// of its own bounding rectangle (measured: 0.0000 mm), which is the failure this whole phase
    /// exists to prevent. A vertex-count or interior-angle gate is deliberately absent for the same
    /// reason: it would keep the channel-vs-rectangle case apart by structure and hide a broken
    /// distance.
    /// </remarks>
    private static double OutlineDeviation(
        ImmutableArray<(double X, double Y)> a, ImmutableArray<(double X, double Y)> b)
    {
        int n = a.Length;
        double best = double.MaxValue;

        for (int k = -PhaseWindowSamples; k <= PhaseWindowSamples; k++)
        {
            double worst = 0;
            for (int i = 0; i < n; i++)
            {
                (double X, double Y) pa = a[i];
                (double X, double Y) pb = b[((i + k) % n + n) % n];
                double deviation = Math.Max(Math.Abs(pa.X - pb.X), Math.Abs(pa.Y - pb.Y));
                if (deviation > worst)
                {
                    worst = deviation;
                    if (worst > best) break;   // cannot beat the best alignment seen so far
                }
            }

            if (worst < best) best = worst;
        }

        return best;
    }
}
