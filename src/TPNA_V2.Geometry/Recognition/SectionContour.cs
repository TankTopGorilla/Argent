using System.Collections.Immutable;
using System.Globalization;

namespace TPNA_V2.Geometry.Recognition;

/// <summary>
/// One open polyline as returned by a section cut, in the section plane's 2D frame
/// (millimetres). The order of the edges and each edge's direction are arbitrary — Phase A
/// measured <c>CopyPolylines</c> returning one OPEN polyline per section edge, never a loop
/// (<c>docs/section-contour-spec.md</c> §5.2).
/// </summary>
public sealed record ContourEdge(ImmutableArray<(double U, double V)> Points);

/// <summary>
/// A closed 2D loop in the section plane, millimetres. <see cref="Points"/> is a closed ring
/// <b>without</b> a duplicated final point. Orientation is normalised by
/// <see cref="SectionContourMath.NormalizeOrientation"/>: the outer loop is counter-clockwise,
/// holes are clockwise, and <see cref="IsOuter"/> says which one this is.
/// </summary>
public sealed record ContourLoop(ImmutableArray<(double U, double V)> Points, bool IsOuter);

/// <summary>Every loop of one cross-section plus how it was obtained.</summary>
/// <param name="Loops">The section's loops. "Outer first" is NOT guaranteed — read
/// <see cref="ContourLoop.IsOuter"/>.</param>
/// <param name="Source">Where the contour came from: <c>"section-edges"</c> for the contour cut.</param>
public sealed record SectionContour(ImmutableArray<ContourLoop> Loops, string Source);

/// <summary>
/// Contour geometry for a section cut. <b>Pure arithmetic — no CAD solid, no CAD point and no
/// OcctSharp type may appear in this file</b>: it must compile with the package removed, which is
/// the whole point of the section-by-contour refactor (the native classifier scan cost 5–240 s a
/// part; the arithmetic below is microseconds). Verified by building this one file alone in a
/// class library with no package references at all.
///
/// <para><b>Why stitching is the work.</b> <c>TechnicalDrawing.CreateSection</c> returns a compound
/// of bare EDGES (0 faces, 0 wires) and <c>CopyPolylines</c> returns one OPEN polyline per edge —
/// <c>DrawingPolyline.Closed</c> was false on every polyline Phase A ever saw, including the pipe's
/// 180° arcs. Loops therefore exist only after chaining by endpoint identity, and that chaining is
/// where all of the fixture accuracy is won or lost: at 1E-4 mm it closed 100 % of loops on all six
/// fixtures with zero open chains, the worst joint gap after chaining being 2.9E-09 mm.</para>
///
/// <para><b>Winding is never evidence.</b> Measured: PIPE arrives with both loops CCW, SQ45 and RECT
/// with both CW, SIGMA mixed. Orientation is derived from area and containment
/// (<see cref="NormalizeOrientation"/>), never read from the input.</para>
///
/// <para><b>Support width, not radius.</b> <see cref="SupportWidths"/> reports
/// <c>w(theta) = rho(theta) + rho(theta + 180°)</c>, the <c>SectionObservation.OuterWidths</c>
/// convention — a Ø32 tube stores 32.0, not 16.0. Halving it is the caller's single explicit
/// conversion (<c>EndProfileBuilder</c> documents the same rule from the other side).</para>
/// </summary>
public static class SectionContourMath
{
    /// <summary>Tolerance (mm) for treating two edge endpoints as the same vertex. Absorbs float
    /// noise only — Phase A measured joint gaps &lt;= 2.9E-09 mm after chaining at 1E-4. It is NOT a
    /// modelling tolerance: a 1 mm gap must fail loudly, never be bridged.</summary>
    public const double StitchToleranceMm = 1e-4;

    /// <summary>
    /// Area (relative to the loop's own extent squared) below which a ring counts as degenerate —
    /// collinear or coincident points that bound no material. 1E-12 of a 45 mm loop is 2E-09 mm²,
    /// which no real section produces and no float noise on a real loop reaches.
    /// </summary>
    private const double DegenerateAreaFactor = 1e-12;

    // ------------------------------------------------------------------ stitching

    /// <summary>
    /// Chains open edges into closed loops by endpoint identity. Throws
    /// <see cref="ArgumentException"/> naming the problem when an edge set cannot be closed (a real
    /// defect, never silently dropped and never returned as a partial loop).
    /// </summary>
    /// <param name="edges">Open polylines in ANY order and ANY direction, as the cut delivers them.</param>
    /// <param name="toleranceMm">Endpoint identity tolerance (mm); a finite positive length.</param>
    /// <exception cref="ArgumentException">No edges, an edge with fewer than 2 points, a non-finite
    /// coordinate, a chain that cannot close (the message names the gap in mm), or a loop whose
    /// points are collinear.</exception>
    public static ImmutableArray<ContourLoop> Stitch(
        ImmutableArray<ContourEdge> edges, double toleranceMm = StitchToleranceMm)
    {
        if (!double.IsFinite(toleranceMm) || !(toleranceMm > 0))
        {
            throw new ArgumentException(
                "section contour: the stitch tolerance must be a finite positive length in mm " +
                $"(got {Fmt(toleranceMm)}).", nameof(toleranceMm));
        }

        if (edges.IsDefaultOrEmpty)
        {
            throw new ArgumentException(
                "section contour: there are no edges to stitch - a section cut always returns at " +
                "least one contour edge, so an empty set is a failed cut, not an empty section.",
                nameof(edges));
        }

        int count = edges.Length;
        var rings = new (double U, double V)[count][];
        for (int i = 0; i < count; i++)
        {
            ImmutableArray<(double U, double V)> points = edges[i].Points;
            if (points.IsDefaultOrEmpty || points.Length < 2)
            {
                throw new ArgumentException(
                    $"section contour: edge {i} carries {(points.IsDefault ? 0 : points.Length)} " +
                    "point(s) - an edge needs at least 2 to have a direction, and dropping it " +
                    "would lose contour.", nameof(edges));
            }

            var ring = new (double U, double V)[points.Length];
            for (int k = 0; k < points.Length; k++)
            {
                (double U, double V) p = points[k];
                if (!double.IsFinite(p.U) || !double.IsFinite(p.V))
                {
                    throw new ArgumentException(
                        $"section contour: edge {i} point {k} is not finite - it is not a " +
                        "measurement.", nameof(edges));
                }

                ring[k] = p;
            }

            rings[i] = ring;
        }

        double toleranceSq = toleranceMm * toleranceMm;
        var index = new EndpointIndex(rings, toleranceMm);
        var used = new bool[count];
        var loops = ImmutableArray.CreateBuilder<ContourLoop>(count);

        for (int seed = 0; seed < count; seed++)
        {
            if (used[seed]) continue;
            used[seed] = true;

            var chain = new List<(double U, double V)>(rings[seed].Length * 2);
            chain.AddRange(rings[seed]);
            (double U, double V) head = chain[0];

            while (true)
            {
                (double U, double V) tail = chain[^1];

                // Closure is tested FIRST: an outer ring and a hole that touch at one vertex would
                // otherwise chain into a single self-intersecting ring, which is a silent geometry
                // error instead of a loud one.
                if (chain.Count >= 3 && SqDist(tail, head) <= toleranceSq) break;

                EndpointMatch? next = index.Nearest(tail, toleranceMm, used);
                if (next is null)
                {
                    throw new ArgumentException(
                        OpenChain(chain, used, toleranceMm), nameof(edges));
                }

                used[next.Value.Edge] = true;
                Append(chain, rings[next.Value.Edge], next.Value.IsStart);
            }

            // Ring convention: the closing vertex is implicit, so drop the duplicate the walk left.
            if (chain.Count > 3 && SqDist(chain[^1], chain[0]) <= toleranceSq)
            {
                chain.RemoveAt(chain.Count - 1);
            }

            var loop = new ContourLoop(ImmutableArray.CreateRange(chain), IsOuter: false);
            ValidRing(loop, "stitched loop");   // >= 3 points and non-zero area, or it throws
            loops.Add(loop);
        }

        // Every edge is consumed exactly once by construction: a chain only ends on closure (break)
        // or by throwing, and the outer loop seeds every edge not already consumed.
        return loops.ToImmutable();
    }

    /// <summary>The refusal message for an unclosable chain: it names the gap, in mm, invariantly.</summary>
    private static string OpenChain(
        List<(double U, double V)> chain, bool[] used, double toleranceMm)
    {
        (double U, double V) head = chain[0];
        (double U, double V) tail = chain[^1];
        double gap = Math.Sqrt(SqDist(tail, head));
        int consumed = used.Count(u => u);

        return "section contour: the edge set does not close - after " +
               $"{consumed} of {used.Length} edge(s) the chain ends at " +
               $"({Fmt(tail.U)}, {Fmt(tail.V)}) leaving a gap of {Fmt(gap, "F4")} mm to its start " +
               $"({Fmt(head.U)}, {Fmt(head.V)}), against a stitch tolerance of " +
               $"{Fmt(toleranceMm)} mm. A section cut is a closed contour, so this is a defective " +
               "cut or a vertex outside the section plane - it must not be bridged or truncated.";
    }

    /// <summary>Appends one edge to a chain, dropping the joint vertex that duplicates the tail.</summary>
    private static void Append(
        List<(double U, double V)> chain, (double U, double V)[] edge, bool fromStart)
    {
        if (fromStart)
        {
            // edge[0] is the joint (it matched the chain tail) - drop it.
            for (int i = 1; i < edge.Length; i++) chain.Add(edge[i]);
        }
        else
        {
            // The edge END matched the chain tail: append it backwards, dropping that end.
            for (int i = edge.Length - 2; i >= 0; i--) chain.Add(edge[i]);
        }
    }

    // ------------------------------------------------------------------ area / winding

    /// <summary>Signed area; positive = counter-clockwise (shoelace), mm².</summary>
    /// <exception cref="ArgumentException">The ring has fewer than 3 points, a non-finite
    /// coordinate, or zero area (collinear/coincident — it bounds no material).</exception>
    public static double SignedArea(ContourLoop loop)
    {
        (double U, double V)[] ring = ValidRing(loop, "loop");
        return Shoelace(ring);
    }

    /// <summary>Reverses winding to CCW; returns an already-CCW loop unchanged (same points, same
    /// starting vertex).</summary>
    public static ContourLoop NormalizeCcw(ContourLoop loop)
    {
        (double U, double V)[] ring = ValidRing(loop, "loop");
        return Shoelace(ring) >= 0
            ? loop
            : new ContourLoop(Reverse(loop.Points), loop.IsOuter);
    }

    /// <summary>
    /// Normalises a full loop set: the LARGEST-area loop becomes the outer loop and is made CCW;
    /// every other loop is classified by containment (point-in-polygon against the outer loop) and
    /// made CW. Winding from the cut is never trusted.
    /// </summary>
    /// <remarks>
    /// A loop that is neither the largest nor contained in it is refused rather than labelled a
    /// hole: the section then has two disjoint regions of material, and calling one of them a hole
    /// would invert material exactly where it matters. That needs a multi-body section model, not a
    /// silent reinterpretation.
    /// </remarks>
    public static ImmutableArray<ContourLoop> NormalizeOrientation(
        ImmutableArray<ContourLoop> loops)
    {
        if (loops.IsDefaultOrEmpty)
        {
            throw new ArgumentException(
                "section contour: a section needs at least one loop - an empty loop set is a " +
                "failed cut, not a section.", nameof(loops));
        }

        var areas = new double[loops.Length];
        int outerIndex = 0;
        double largest = -1;
        for (int i = 0; i < loops.Length; i++)
        {
            (double U, double V)[] ring = ValidRing(loops[i], $"loop {i}");
            areas[i] = Math.Abs(Shoelace(ring));
            if (areas[i] > largest)
            {
                largest = areas[i];
                outerIndex = i;
            }
        }

        (double U, double V)[] outerRing = RingOf(loops[outerIndex].Points);
        var oriented = ImmutableArray.CreateBuilder<ContourLoop>(loops.Length);
        for (int i = 0; i < loops.Length; i++)
        {
            if (i == outerIndex)
            {
                oriented.Add(new ContourLoop(CounterClockwise(loops[i].Points), IsOuter: true));
                continue;
            }

            if (!PointInPolygon(outerRing, InteriorPoint(RingOf(loops[i].Points))))
            {
                throw new ArgumentException(
                    $"section contour: loop {i} ({Fmt(areas[i], "F3")} mm2) is neither the largest " +
                    $"loop nor inside it ({Fmt(areas[outerIndex], "F3")} mm2) - the section has two " +
                    "disjoint outer regions, which one contour set cannot represent.",
                    nameof(loops));
            }

            oriented.Add(new ContourLoop(Clockwise(loops[i].Points), IsOuter: false));
        }

        return oriented.ToImmutable();
    }

    /// <summary>Axis-aligned extents: (MinU, MaxU, MinV, MaxV), mm.</summary>
    public static (double MinU, double MaxU, double MinV, double MaxV) Extents(ContourLoop loop)
    {
        (double U, double V)[] ring = ValidRing(loop, "loop", requireArea: false);
        return Bounds(ring);
    }

    // ------------------------------------------------------------------ convexity

    /// <summary>
    /// Depth (mm) below which a vertex's turn is treated as STRAIGHT. A vertex must sit further than
    /// this off the chord joining its neighbours, on the inward side, to count as reflex.
    /// <para><b>Why a distance and why this number.</b> The section loop is SAMPLED
    /// (<c>ContourSectionReader.SamplesPerCurve = 64</c>), and <c>docs/section-contour-spec.md</c> §6
    /// records that a STEP straight edge arrives as 2 points while the identical IGES edge arrives as
    /// 64 COLLINEAR points — so a bare cross-product sign test calls every flat face a turn. Worse, on
    /// the real fixtures the reflex vertices are not the sharp corners at all but the tessellated
    /// fillet chains: measured on <c>U profile - 80x8/STEP/P1-C channel 80 X 8 x 860.step</c> every
    /// reflex vertex is an R8 arc sample turning <b>2.152E-03 mm</b> off its neighbours' chord, and on
    /// <c>L Profile/STEP/P1-L L110X110X9(1)[11].step</c> an R9 sample turning <b>3.716E-03 mm</b>. A
    /// gate as loose as 1E-2 mm therefore reports the real C-channel as CONVEX, i.e. as a solid bar.
    /// </para>
    /// <para>
    /// 1E-4 mm is the scale of the file's <see cref="StitchToleranceMm"/> — float noise only, on the
    /// same measured coordinates — and it fits the window with room on both sides: 21x BELOW the
    /// smallest genuine concavity any fixture produced (2.152E-03 mm), and 99x below the reader's own
    /// measurement error (<c>ContourSectionReader</c> doc: worst contour error 0.0099 mm), while the
    /// reflex count on EVERY convex real loop (pipe STEP/IGES, 45x45, 60x40, 40x40) is exactly 0 at
    /// every station, so no threshold can create a false reflex there.
    /// </para>
    /// <para><b>Known limit.</b> A reflex turn shallower than this over its chord reads as straight.
    /// At 64 samples per curve that is a fillet radius below roughly 0.7 mm — an order of magnitude
    /// under the contour reader's own accuracy, so the predicate never ignores a turn the cut could
    /// have measured.</para>
    /// </summary>
    public const double ConvexityDepthToleranceMm = 1e-4;

    /// <summary>
    /// True when the loop's outline never turns back on itself: every vertex either continues
    /// straight (within <see cref="ConvexityDepthToleranceMm"/>) or turns the same way the ring winds.
    /// A false result means at least one REFLEX vertex — an outline that is concave, which for a
    /// single-loop section means an OPEN profile (a channel notch, an angle's inner corner) rather
    /// than a solid bar.
    /// </summary>
    /// <remarks>
    /// Rotational (signed-turn) test with a perpendicular-depth gate, not a cross-product sign test and
    /// not a convex-hull-area comparison. For each vertex <c>b</c> with neighbours <c>a</c>, <c>c</c>:
    /// <c>depth = ((b-a) x (c-b)) * winding / |c-a|</c>, the signed perpendicular offset of <c>b</c>
    /// from the chord <c>a-c</c> in mm (<c>winding</c> is the sign of <see cref="SignedArea"/>, so the
    /// input's own winding is never trusted — Phase A measured convex loops arriving with both). The
    /// division by <c>|c-a|</c> makes the number independent of how densely the edge before <c>b</c>
    /// happens to be sampled, which matters because STEP and IGES deliver different densities for the
    /// same edge. Cost is one pass, O(n), microseconds on the largest fixture loop (~5.6k points).
    /// <para>An invalid ring (fewer than 3 points, non-finite, or zero area) throws
    /// <see cref="ArgumentException"/> — same contract as <see cref="SignedArea"/>: a loop that bounds
    /// no material has no convexity to report, and guessing one would be a fabricated verdict.</para>
    /// </remarks>
    /// <exception cref="ArgumentException">The loop is not a usable ring.</exception>
    public static bool IsConvex(ContourLoop loop)
    {
        (double U, double V)[] ring = ValidRing(loop, "loop");
        int n = ring.Length;
        int winding = Shoelace(ring) >= 0 ? 1 : -1;

        for (int i = 0; i < n; i++)
        {
            (double U, double V) a = ring[(i - 1 + n) % n];
            (double U, double V) b = ring[i];
            (double U, double V) c = ring[(i + 1) % n];

            double cross = ((b.U - a.U) * (c.V - b.V) - (b.V - a.V) * (c.U - b.U)) * winding;
            double chordU = c.U - a.U, chordV = c.V - a.V;
            double chord = Math.Sqrt(chordU * chordU + chordV * chordV);

            // A zero-length chord means a and c coincide: the ring doubles back on a single point and
            // there is no chord to measure a turn against. Skip it rather than divide by zero — such a
            // ring is caught by the degenerate-area gate in ValidRing.
            if (!(chord > 0)) continue;

            if (cross / chord < -ConvexityDepthToleranceMm) return false;
        }

        return true;
    }

    // ------------------------------------------------------------------ resampling

    /// <summary>
    /// Resamples a closed loop to exactly <paramref name="samples"/> points evenly spaced by ARC
    /// LENGTH, starting at the point closest to the +U direction from the loop centroid.
    /// </summary>
    /// <remarks>
    /// Points are interpolated along the loop's own chords — never re-projected onto a circle or a
    /// fitted curve. The cut's arcs arrive pre-tessellated, so their chord sagitta is the input's
    /// error budget (Phase A: 0.0099 mm at 64 samples per curve); a resampler that re-fitted would
    /// silently invent accuracy the cut never delivered.
    /// </remarks>
    public static ImmutableArray<(double U, double V)> Resample(ContourLoop loop, int samples)
    {
        if (samples < 3)
        {
            throw new ArgumentException(
                "section contour: resampling needs at least 3 samples to describe a closed loop " +
                $"(got {samples}).", nameof(samples));
        }

        (double U, double V)[] ring = ValidRing(loop, "resampled loop");

        int n = ring.Length;
        var cumulative = new double[n + 1];
        for (int i = 0; i < n; i++)
        {
            cumulative[i + 1] = cumulative[i] + Math.Sqrt(SqDist(ring[i], ring[(i + 1) % n]));
        }

        double perimeter = cumulative[n];
        if (!(perimeter > 0))
        {
            throw new ArgumentException(
                "section contour: the loop has zero perimeter - every point is the same point.",
                nameof(loop));
        }

        (double U, double V) centre = Centroid(ring);
        double start = cumulative[StartIndexNearestPlusU(ring, centre)];
        double step = perimeter / samples;

        var result = ImmutableArray.CreateBuilder<(double U, double V)>(samples);
        for (int k = 0; k < samples; k++)
        {
            double s = start + k * step;
            s -= perimeter * Math.Floor(s / perimeter);   // wrap into [0, perimeter)
            result.Add(PointAt(ring, cumulative, s));
        }

        return result.ToImmutable();
    }

    /// <summary>
    /// Radial support width per theta bin measured from the centroid:
    /// <c>w(theta) = rho(theta) + rho(theta + 180°)</c>.
    /// SAME convention as <c>SectionObservation.OuterWidths</c> (a Ø32 tube yields 32.0 everywhere).
    /// </summary>
    /// <remarks>
    /// The θ basis is the section scan's: <c>theta = i*2pi/samples</c> measured from +U toward +V
    /// (<c>direction = cos(theta)*u + sin(theta)*v</c>, <c>SolidMeasurement.ScanSection</c>). The
    /// opposite ray is evaluated at the exact opposite direction rather than at bin
    /// <c>i + samples/2</c>, so an odd sample count cannot compare two different directions.
    /// </remarks>
    public static double[] SupportWidths(ContourLoop loop, int samples)
    {
        if (samples < 1)
        {
            throw new ArgumentException(
                $"section contour: a support-width profile needs at least 1 sample (got {samples}).",
                nameof(samples));
        }

        (double U, double V)[] ring = ValidRing(loop, "support-width loop");
        (double U, double V) centre = Centroid(ring);

        var widths = new double[samples];
        for (int i = 0; i < samples; i++)
        {
            double theta = i * 2 * Math.PI / samples;
            double dirU = Math.Cos(theta);
            double dirV = Math.Sin(theta);
            widths[i] = RayRadius(ring, centre, dirU, dirV) +
                        RayRadius(ring, centre, -dirU, -dirV);
        }

        return widths;
    }

    /// <summary>
    /// Distance from the origin to the ring along the unit direction, taking the NEAREST forward
    /// hit. A ray cast from an interior point crosses a simple ring an odd number of times, so the
    /// first crossing is the material boundary; zero crossings mean the ring is not a simple closed
    /// polygon, and that is reported rather than turned into a 0-width bin.
    /// </summary>
    private static double RayRadius(
        (double U, double V)[] ring, (double U, double V) origin, double dirU, double dirV)
    {
        double nearest = double.PositiveInfinity;
        for (int i = 0; i < ring.Length; i++)
        {
            (double U, double V) a = ring[i];
            (double U, double V) b = ring[(i + 1) % ring.Length];
            double edgeU = b.U - a.U;
            double edgeV = b.V - a.V;

            // origin + t*dir = a + s*edge
            //   =>  t = (w x edge)/(dir x edge),  s = (w x dir)/(dir x edge),  w = a - origin
            double denominator = dirU * edgeV - dirV * edgeU;
            double edgeLength = Math.Sqrt(edgeU * edgeU + edgeV * edgeV);
            if (Math.Abs(denominator) <= 1e-12 * edgeLength) continue;   // parallel: no crossing

            double wu = a.U - origin.U;
            double wv = a.V - origin.V;

            double t = (wu * edgeV - wv * edgeU) / denominator;
            if (!(t > 0) || !(t < nearest)) continue;

            double s = (wu * dirV - wv * dirU) / denominator;
            if (s < -1e-12 || s > 1 + 1e-12) continue;

            nearest = t;
        }

        if (!double.IsFinite(nearest))
        {
            throw new ArgumentException(
                $"section contour: a support ray from the centroid ({Fmt(origin.U)}, " +
                $"{Fmt(origin.V)}) in direction ({Fmt(dirU)}, {Fmt(dirV)}) found no boundary - the " +
                "ring is not a simple closed polygon.", "loop");
        }

        return nearest;
    }

    // ------------------------------------------------------------------ ring helpers

    /// <summary>
    /// Validates a loop and returns its ring as an array. A duplicated closing point is tolerated and
    /// dropped (the cut's own polyline convention repeats it; ours does not) — it changes neither the
    /// shoelace area nor the ray casts.
    /// </summary>
    private static (double U, double V)[] ValidRing(
        ContourLoop? loop, string role, bool requireArea = true)
    {
        if (loop is null)
        {
            throw new ArgumentException($"section contour: the {role} is null.", nameof(loop));
        }

        ImmutableArray<(double U, double V)> points = loop.Points;
        int count = points.IsDefault ? 0 : points.Length;
        if (count < 3)
        {
            throw new ArgumentException(
                $"section contour: a {role} needs at least 3 points to bound an area " +
                $"(got {count}).", nameof(loop));
        }

        (double U, double V)[] ring = RingOf(points);
        foreach ((double U, double V) p in ring)
        {
            if (!double.IsFinite(p.U) || !double.IsFinite(p.V))
            {
                throw new ArgumentException(
                    $"section contour: the {role} carries a non-finite point - it is not a " +
                    "measurement.", nameof(loop));
            }
        }

        if (requireArea)
        {
            double area = Shoelace(ring);
            (double MinU, double MaxU, double MinV, double MaxV) bounds = Bounds(ring);
            double scale = Math.Max(Math.Max(bounds.MaxU - bounds.MinU, bounds.MaxV - bounds.MinV), 1.0);
            if (!(Math.Abs(area) > DegenerateAreaFactor * scale * scale))
            {
                throw new ArgumentException(
                    $"section contour: the {role} has zero area ({Fmt(area)} mm2 across " +
                    $"{Fmt(scale)} mm) - its points are collinear or coincident, so it bounds no " +
                    "material.", nameof(loop));
            }
        }

        return ring;
    }

    /// <summary>The ring as an array, with a duplicated closing point dropped (exact match only).</summary>
    private static (double U, double V)[] RingOf(ImmutableArray<(double U, double V)> points)
    {
        int count = points.IsDefault ? 0 : points.Length;
        if (count >= 2 && points[0] == points[count - 1]) count--;

        var ring = new (double U, double V)[count];
        for (int i = 0; i < count; i++) ring[i] = points[i];
        return ring;
    }

    /// <summary>Shoelace over a ring; the duplicate closing point is optional (it adds zero).</summary>
    private static double Shoelace((double U, double V)[] ring)
    {
        double sum = 0;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            sum += ring[j].U * ring[i].V - ring[i].U * ring[j].V;
        }

        return 0.5 * sum;
    }

    private static (double MinU, double MaxU, double MinV, double MaxV) Bounds(
        (double U, double V)[] ring)
    {
        double minU = double.PositiveInfinity, maxU = double.NegativeInfinity;
        double minV = double.PositiveInfinity, maxV = double.NegativeInfinity;
        foreach ((double U, double V) p in ring)
        {
            if (p.U < minU) minU = p.U;
            if (p.U > maxU) maxU = p.U;
            if (p.V < minV) minV = p.V;
            if (p.V > maxV) maxV = p.V;
        }

        return (minU, maxU, minV, maxV);
    }

    /// <summary>
    /// Area centroid of a ring — the origin every radial measurement uses. A section loop bounds
    /// material, so its area centroid is inside it; the vertex mean is only a fallback for a
    /// degenerate ring that no other entry point would accept.
    /// </summary>
    private static (double U, double V) Centroid((double U, double V)[] ring)
    {
        double cross = 0, sumU = 0, sumV = 0;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            double c = ring[j].U * ring[i].V - ring[i].U * ring[j].V;
            cross += c;
            sumU += (ring[j].U + ring[i].U) * c;
            sumV += (ring[j].V + ring[i].V) * c;
        }

        if (Math.Abs(cross) > 1e-12)
        {
            return (sumU / (3 * cross), sumV / (3 * cross));
        }

        double meanU = 0, meanV = 0;
        foreach ((double U, double V) p in ring)
        {
            meanU += p.U;
            meanV += p.V;
        }

        return ring.Length == 0 ? (0, 0) : (meanU / ring.Length, meanV / ring.Length);
    }

    /// <summary>Index of the ring vertex whose direction from the centroid is nearest +U.</summary>
    private static int StartIndexNearestPlusU(
        (double U, double V)[] ring, (double U, double V) centre)
    {
        int best = 0;
        double bestCos = double.NegativeInfinity;
        for (int i = 0; i < ring.Length; i++)
        {
            double du = ring[i].U - centre.U;
            double dv = ring[i].V - centre.V;
            double length = Math.Sqrt(du * du + dv * dv);
            if (!(length > 0)) continue;

            double cos = du / length;
            if (cos > bestCos)
            {
                bestCos = cos;
                best = i;
            }
        }

        return best;
    }

    /// <summary>Point at arc length <paramref name="s"/> along the ring: binary search over the
    /// cumulative table, linear interpolation inside the chord.</summary>
    private static (double U, double V) PointAt(
        (double U, double V)[] ring, double[] cumulative, double s)
    {
        int n = ring.Length;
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
        (double U, double V) a = ring[low];
        (double U, double V) b = ring[(low + 1) % n];
        return (a.U + (b.U - a.U) * fraction, a.V + (b.V - a.V) * fraction);
    }

    /// <summary>A point strictly inside the ring: the longest edge's midpoint, nudged toward the
    /// ring's own interior. A raw vertex can sit ON another loop's boundary on a knife-edge wall and
    /// a centroid can fall outside a concave ring, so neither is safe as a containment probe.</summary>
    private static (double U, double V) InteriorPoint((double U, double V)[] ring)
    {
        int longest = 0;
        double longestSq = -1;
        for (int i = 0; i < ring.Length; i++)
        {
            double lengthSq = SqDist(ring[i], ring[(i + 1) % ring.Length]);
            if (lengthSq > longestSq)
            {
                longestSq = lengthSq;
                longest = i;
            }
        }

        (double U, double V) a = ring[longest];
        (double U, double V) b = ring[(longest + 1) % ring.Length];
        double du = b.U - a.U;
        double dv = b.V - a.V;
        double length = Math.Sqrt(du * du + dv * dv);
        if (!(length > 0)) return a;

        // Interior is LEFT of travel on a CCW ring (right on a CW one).
        double normalU = -dv / length;
        double normalV = du / length;
        if (Shoelace(ring) < 0)
        {
            normalU = -normalU;
            normalV = -normalV;
        }

        (double MinU, double MaxU, double MinV, double MaxV) bounds = Bounds(ring);
        double scale = Math.Max(Math.Max(bounds.MaxU - bounds.MinU, bounds.MaxV - bounds.MinV), 1.0);
        double nudge = Math.Min(1e-6 * scale, 1e-3 * length);

        return (0.5 * (a.U + b.U) + normalU * nudge, 0.5 * (a.V + b.V) + normalV * nudge);
    }

    /// <summary>Even-odd crossing test. A ring with a duplicated closing point is handled: the
    /// degenerate edge is skipped by the half-open comparison.</summary>
    private static bool PointInPolygon((double U, double V)[] ring, (double U, double V) point)
    {
        bool inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            double vi = ring[i].V, vj = ring[j].V;
            if ((vi > point.V) == (vj > point.V)) continue;

            double crossingU = (ring[j].U - ring[i].U) * (point.V - vi) / (vj - vi) + ring[i].U;
            if (point.U < crossingU) inside = !inside;
        }

        return inside;
    }

    private static ImmutableArray<(double U, double V)> CounterClockwise(
        ImmutableArray<(double U, double V)> points) =>
        Shoelace(RingOf(points)) >= 0 ? points : Reverse(points);

    private static ImmutableArray<(double U, double V)> Clockwise(
        ImmutableArray<(double U, double V)> points) =>
        Shoelace(RingOf(points)) <= 0 ? points : Reverse(points);

    /// <summary>Reverses the traversal order while keeping the same starting vertex.</summary>
    private static ImmutableArray<(double U, double V)> Reverse(
        ImmutableArray<(double U, double V)> points)
    {
        var reversed = ImmutableArray.CreateBuilder<(double U, double V)>(points.Length);
        reversed.Add(points[0]);
        for (int i = points.Length - 1; i >= 1; i--) reversed.Add(points[i]);
        return reversed.ToImmutable();
    }

    private static double SqDist((double U, double V) a, (double U, double V) b)
    {
        double du = a.U - b.U;
        double dv = a.V - b.V;
        return du * du + dv * dv;
    }

    private static string Fmt(double value, string format = "G6") =>
        value.ToString(format, CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ endpoint index

    /// <summary>One candidate endpoint within tolerance of a chain tail.</summary>
    private readonly record struct EndpointMatch(int Edge, bool IsStart, double Distance);

    /// <summary>
    /// Spatial hash over every edge's two endpoints. The cell size IS the tolerance and the query
    /// scans the 3x3 neighbourhood, so a pair straddling a cell boundary is still found. A linear
    /// endpoint scan would be 65k comparisons on SIGMA's 255 edges and grows quadratically on real
    /// parts — Phase A §6.1 asks for the index explicitly.
    /// </summary>
    private sealed class EndpointIndex
    {
        private readonly (double U, double V)[][] _edges;
        private readonly double _cell;
        private readonly Dictionary<(long CellU, long CellV), List<(int Edge, bool IsStart)>> _cells = new();

        public EndpointIndex((double U, double V)[][] edges, double toleranceMm)
        {
            _edges = edges;
            _cell = Math.Max(toleranceMm, 1e-12);

            for (int e = 0; e < edges.Length; e++)
            {
                Add(edges[e][0], e, isStart: true);
                Add(edges[e][^1], e, isStart: false);
            }
        }

        private void Add((double U, double V) point, int edge, bool isStart)
        {
            var key = (Cell(point.U), Cell(point.V));
            if (!_cells.TryGetValue(key, out List<(int Edge, bool IsStart)>? bucket))
            {
                bucket = new List<(int Edge, bool IsStart)>(4);
                _cells[key] = bucket;
            }

            bucket.Add((edge, isStart));
        }

        private long Cell(double value) => (long)Math.Floor(value / _cell);

        /// <summary>Nearest unused endpoint within <paramref name="toleranceMm"/> of the point, or
        /// null. Ties break on the lowest edge index, so the walk is a pure function of the
        /// input.</summary>
        public EndpointMatch? Nearest((double U, double V) point, double toleranceMm, bool[] used)
        {
            double limitSq = toleranceMm * toleranceMm;
            double bestSq = double.PositiveInfinity;
            int bestEdge = int.MaxValue;
            bool bestIsStart = false;

            long cellU = Cell(point.U);
            long cellV = Cell(point.V);

            for (long du = -1; du <= 1; du++)
            {
                for (long dv = -1; dv <= 1; dv++)
                {
                    if (!_cells.TryGetValue(
                            (cellU + du, cellV + dv), out List<(int Edge, bool IsStart)>? bucket))
                    {
                        continue;
                    }

                    foreach ((int edge, bool isStart) in bucket)
                    {
                        if (used[edge]) continue;

                        double sq = SqDist(isStart ? _edges[edge][0] : _edges[edge][^1], point);
                        if (sq > limitSq || sq > bestSq) continue;
                        if (sq == bestSq && edge >= bestEdge) continue;

                        bestSq = sq;
                        bestEdge = edge;
                        bestIsStart = isStart;
                    }
                }
            }

            return bestSq <= limitSq
                ? new EndpointMatch(bestEdge, bestIsStart, Math.Sqrt(bestSq))
                : null;
        }
    }
}
