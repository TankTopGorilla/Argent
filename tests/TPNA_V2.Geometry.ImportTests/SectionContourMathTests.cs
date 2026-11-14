using System.Collections.Immutable;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// B — the pure section-contour arithmetic. NO CAD in this file: every case is synthetic
/// tuples, so the stitching / orientation / resampling rules are proven without loading the
/// native kernel or importing a fixture.
///
/// <para><b>Why synthetic.</b> Phase A measured the kernel's actual output
/// (<c>docs/section-contour-spec.md</c>): <c>CreateSection</c> returns bare edges,
/// <c>CopyPolylines</c> returns one OPEN polyline per edge, and winding is untrustworthy
/// (PIPE both CCW, SQ45/RECT both CW, SIGMA mixed). These tests encode that reality: the
/// inputs are open polylines in arbitrary order and direction, and the expected loops are
/// derived from geometry, never from the input's winding.</para>
///
/// <para><b>The θ basis.</b> <c>SupportWidths</c> is pinned to the production basis —
/// <c>theta = i*2pi/samples</c> from +U toward +V, the same <c>SolidMeasurement.ScanSection</c>
/// uses — and addressed through <see cref="EndProfileBuilder.Samples"/> so the test cannot
/// drift from the 360-sample convention the rest of the pipeline stores.</para>
/// </summary>
public sealed class SectionContourMathTests
{
    // ---------------------------------------------------------------- synthetic builders

    private static ContourEdge Edge(params (double U, double V)[] points) =>
        new(ImmutableArray.Create(points));

    private static ContourLoop Loop(
        ImmutableArray<(double U, double V)> points, bool isOuter = false) => new(points, isOuter);

    /// <summary>A regular polygon circumscribing nothing — vertices exactly on the circle.</summary>
    private static ImmutableArray<(double U, double V)> Circle(
        int vertices, double radius, bool clockwise = false)
    {
        var builder = ImmutableArray.CreateBuilder<(double U, double V)>(vertices);
        for (int i = 0; i < vertices; i++)
        {
            double theta = i * 2 * Math.PI / vertices;
            double v = Math.Sin(theta);
            builder.Add((radius * Math.Cos(theta), clockwise ? -radius * v : radius * v));
        }

        return builder.ToImmutable();
    }

    /// <summary>An arc as the cut actually delivers one: an open polyline from a to b inclusive.</summary>
    private static ImmutableArray<(double U, double V)> Arc(
        double centreU, double radius, double fromRadians, double toRadians, int segments)
    {
        var builder = ImmutableArray.CreateBuilder<(double U, double V)>(segments + 1);
        for (int i = 0; i <= segments; i++)
        {
            double theta = fromRadians + (toRadians - fromRadians) * i / segments;
            builder.Add((centreU + radius * Math.Cos(theta), radius * Math.Sin(theta)));
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<(double U, double V)> Rectangle(
        double width, double height, bool clockwise = false, double centreU = 0, double centreV = 0)
    {
        double halfU = width / 2, halfV = height / 2;
        var corners = new (double U, double V)[]
        {
            (centreU - halfU, centreV - halfV),
            (centreU + halfU, centreV - halfV),
            (centreU + halfU, centreV + halfV),
            (centreU - halfU, centreV + halfV),
        };

        if (clockwise)
            Array.Reverse(corners);

        return ImmutableArray.Create(corners);
    }

    private static double Distance((double U, double V) a, (double U, double V) b)
    {
        double du = a.U - b.U, dv = a.V - b.V;
        return Math.Sqrt(du * du + dv * dv);
    }

    // ---------------------------------------------------------------- 1. stitching

    [Fact]
    public void B_stitch_closes_four_open_edges_into_one_loop()
    {
        // The four edges of a 10x10 square, each one a separate open polyline — the shape
        // Phase A measured (4 edges -> 2 loops on a pipe, 16 on SQ45).
        var square = ImmutableArray.Create(
            Edge((0, 0), (10, 0)),
            Edge((10, 0), (10, 10)),
            Edge((10, 10), (0, 10)),
            Edge((0, 10), (0, 0)));

        ImmutableArray<ContourLoop> loops = SectionContourMath.Stitch(square);

        Assert.Single(loops);
        Assert.Equal(4, loops[0].Points.Length); // the closing duplicate is dropped, not kept
        Assert.Equal(100.0, Math.Abs(SectionContourMath.SignedArea(loops[0])), 9);
    }

    [Fact]
    public void B_stitch_survives_out_of_order_edges_and_mixed_directions()
    {
        // Same square, shuffled, with every other edge travelling backwards. A greedy walk
        // that assumes "next edge follows the previous" returns four open chains here.
        var shuffled = ImmutableArray.Create(
            Edge((0, 10), (0, 0)),      // last edge of the square, travelling down
            Edge((10, 0), (10, 10)),
            Edge((10, 10), (0, 10)),
            Edge((0, 0), (10, 0)));

        ImmutableArray<ContourLoop> loops = SectionContourMath.Stitch(shuffled);

        Assert.Single(loops);
        Assert.Equal(4, loops[0].Points.Length);
        Assert.Equal(100.0, Math.Abs(SectionContourMath.SignedArea(loops[0])), 9);
    }

    [Fact]
    public void B_stitch_closes_two_arcs_and_two_lines_into_one_loop()
    {
        // A stadium: right arc -> top line -> left arc -> bottom line. Four open edges, one
        // loop; this is the pipe's shape family (arcs are pre-tessellated, never arcs).
        double pi = Math.PI;
        var stadium = ImmutableArray.Create(
            Edge(Arc(0, 10, -pi / 2, pi / 2, 90).ToArray()),
            Edge((0, 10), (-20, 10)),
            Edge(Arc(-20, 10, pi / 2, 3 * pi / 2, 90).ToArray()),
            Edge((-20, -10), (0, -10)));

        ImmutableArray<ContourLoop> loops = SectionContourMath.Stitch(stadium);

        Assert.Single(loops);
        // 91 + 2 + 91 + 2 points minus the four duplicated joints.
        Assert.Equal(182, loops[0].Points.Length);
        Assert.True(SectionContourMath.SignedArea(loops[0]) > 0);
    }

    [Fact]
    public void B_stitch_absorbs_joint_noise_inside_the_stitch_tolerance()
    {
        // Phase A: exported vertices match to <= 2.9E-09 mm; 1E-4 mm exists to absorb exactly
        // this. Every joint here is off by 1E-5..3E-5 mm, well inside it.
        var jittered = ImmutableArray.Create(
            Edge((0, 0), (10, 0)),
            Edge((10 + 3e-5, 1e-5), (10, 10)),
            Edge((9.99998, 10 - 2e-5), (0, 10)),
            Edge((0, 9.99997), (0, 0)));

        ImmutableArray<ContourLoop> loops = SectionContourMath.Stitch(jittered);

        Assert.Single(loops);
        Assert.Equal(4, loops[0].Points.Length);
        Assert.Equal(100.0, Math.Abs(SectionContourMath.SignedArea(loops[0])), 2);
    }

    [Fact]
    public void B_stitch_refuses_a_one_millimetre_gap_instead_of_returning_a_partial_loop()
    {
        // A 10x10 square whose last edge stops 1 mm short of the start: an unclosable chain.
        // It must name the gap — never return three edges as a "loop", never drop the remains.
        var broken = ImmutableArray.Create(
            Edge((0, 0), (10, 0)),
            Edge((10, 0), (10, 10)),
            Edge((10, 10), (0, 10)),
            Edge((0, 10), (0, 1)));

        var error = Assert.Throws<ArgumentException>(() => SectionContourMath.Stitch(broken));

        Assert.Contains("gap", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1.0000", error.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- 2. signed area

    [Fact]
    public void B_signed_area_is_positive_ccw_and_negative_cw()
    {
        ContourLoop ccw = Loop(ImmutableArray.Create((0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.0, 1.0)));
        ContourLoop cw = Loop(ImmutableArray.Create((0.0, 0.0), (0.0, 1.0), (1.0, 1.0), (1.0, 0.0)));

        Assert.Equal(+1.0, SectionContourMath.SignedArea(ccw), 12);
        Assert.Equal(-1.0, SectionContourMath.SignedArea(cw), 12);
    }

    // ---------------------------------------------------------------- 3. normalise winding

    [Fact]
    public void B_normalize_ccw_reverses_a_cw_loop_and_leaves_a_ccw_loop_point_identical()
    {
        ContourLoop cw = Loop(ImmutableArray.Create((0.0, 0.0), (0.0, 1.0), (1.0, 1.0), (1.0, 0.0)));
        ContourLoop ccw = Loop(ImmutableArray.Create((0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.0, 1.0)));

        ContourLoop flipped = SectionContourMath.NormalizeCcw(cw);
        ContourLoop untouched = SectionContourMath.NormalizeCcw(ccw);

        Assert.Equal(+1.0, SectionContourMath.SignedArea(flipped), 12);
        Assert.Equal(4, flipped.Points.Length);
        Assert.Equal(ccw.Points.ToArray(), untouched.Points.ToArray());
    }

    // ---------------------------------------------------------------- 4. outer vs holes

    [Fact]
    public void B_normalize_orientation_uses_area_and_containment_not_input_winding()
    {
        // SQ45 as the cut really delivers it: outer 45x45 CW, inner 41x41 CCW — the winding is
        // opposite to the truth, which is why it is never read.
        var sq45 = ImmutableArray.Create(
            Loop(Rectangle(45, 45, clockwise: true)),
            Loop(Rectangle(41, 41, clockwise: false)));

        ImmutableArray<ContourLoop> oriented = SectionContourMath.NormalizeOrientation(sq45);

        ContourLoop outer = Assert.Single(oriented, l => l.IsOuter);
        ContourLoop hole = Assert.Single(oriented, l => !l.IsOuter);
        Assert.Equal(45.0 * 45.0, SectionContourMath.SignedArea(outer), 6);
        Assert.Equal(-41.0 * 41.0, SectionContourMath.SignedArea(hole), 6);
    }

    [Fact]
    public void B_normalize_orientation_separates_two_ccw_loops_by_containment()
    {
        // PIPE as measured: BOTH loops arrive CCW. Only size + containment can decide, and the
        // "inner" one must end up CW or a later contour walk sees two solids.
        var pipe = ImmutableArray.Create(
            Loop(Circle(720, 16)),
            Loop(Circle(720, 14)));

        ImmutableArray<ContourLoop> oriented = SectionContourMath.NormalizeOrientation(pipe);

        ContourLoop outer = Assert.Single(oriented, l => l.IsOuter);
        ContourLoop hole = Assert.Single(oriented, l => !l.IsOuter);
        Assert.Equal(16.0, Math.Sqrt(SectionContourMath.SignedArea(outer) / Math.PI), 0.01);
        Assert.True(SectionContourMath.SignedArea(outer) > 0);
        Assert.True(SectionContourMath.SignedArea(hole) < 0);
        Assert.Equal(Math.PI * 196, Math.Abs(SectionContourMath.SignedArea(hole)), 0.5);
    }

    [Fact]
    public void B_normalize_orientation_keeps_every_hole_of_a_multi_interval_section()
    {
        // SIGMA: outer 45x45 plus four corner cavities and one bore — six loops, five holes.
        var sigma = ImmutableArray.Create(
            Loop(Rectangle(45, 45)),
            Loop(Rectangle(6, 6, centreU: 15.885, centreV: 15.885)),
            Loop(Rectangle(6, 6, centreU: -15.885, centreV: 15.885)),
            Loop(Rectangle(6, 6, centreU: 15.885, centreV: -15.885)),
            Loop(Rectangle(6, 6, centreU: -15.885, centreV: -15.885)),
            Loop(Rectangle(5, 5)));

        ImmutableArray<ContourLoop> oriented = SectionContourMath.NormalizeOrientation(sigma);

        Assert.Equal(6, oriented.Length);
        Assert.Single(oriented, l => l.IsOuter);
        Assert.Equal(5, oriented.Count(l => !l.IsOuter));
        Assert.All(oriented.Where(l => !l.IsOuter), l => Assert.True(SectionContourMath.SignedArea(l) < 0));
    }

    // ---------------------------------------------------------------- 5. extents

    [Fact]
    public void B_extents_report_the_rectangle_and_the_circle_bounds()
    {
        var r = SectionContourMath.Extents(Loop(Rectangle(45, 41, centreU: 3, centreV: -2)));
        Assert.Equal(45.0, r.MaxU - r.MinU, 12);
        Assert.Equal(41.0, r.MaxV - r.MinV, 12);
        Assert.Equal(3.0, (r.MinU + r.MaxU) / 2, 12);
        Assert.Equal(-2.0, (r.MinV + r.MaxV) / 2, 12);

        var c = SectionContourMath.Extents(Loop(Circle(3600, 16)));
        Assert.Equal(-16.0, c.MinU, 9);
        Assert.Equal(+16.0, c.MaxU, 9);
        Assert.Equal(-16.0, c.MinV, 9);
        Assert.Equal(+16.0, c.MaxV, 9);
    }

    // ---------------------------------------------------------------- 6. resampling

    [Fact]
    public void B_resample_is_uniform_by_arc_length_and_starts_toward_plus_u()
    {
        // 7200 vertices, 100 samples = 72 segments per sample: the only error left is the
        // chord-vs-arc sag of the input polygon (<= 2.7E-07 mm at this density).
        ContourLoop circle = Loop(Circle(7200, 16));

        ImmutableArray<(double U, double V)> samples = SectionContourMath.Resample(circle, 100);

        Assert.Equal(100, samples.Length);

        double first = Distance(samples[0], samples[1]);
        for (int i = 0; i < samples.Length; i++)
        {
            double step = Distance(samples[i], samples[(i + 1) % samples.Length]);
            Assert.Equal(first, step, 1e-6);
        }

        // Start = the boundary point nearest +U from the centroid: (16, 0) on a centred circle.
        Assert.Equal(16.0, samples[0].U, 6);
        Assert.Equal(0.0, samples[0].V, 6);
        Assert.All(samples, p => Assert.Equal(16.0, Math.Sqrt(p.U * p.U + p.V * p.V), 4));
    }

    // ---------------------------------------------------------------- 7. the width bridge

    [Fact]
    public void B_support_widths_match_the_stored_outer_widths_convention()
    {
        const int bins = EndProfileBuilder.Samples;

        // A Ø32 tube stores 32.0 everywhere — NOT the 16 mm radius.
        double[] tube = SectionContourMath.SupportWidths(Loop(Circle(bins, 16)), bins);
        Assert.Equal(bins, tube.Length);
        Assert.All(tube, w => Assert.Equal(32.0, w, 1e-6));

        // A 45x45 square tube: across the flats 45, across the diagonal 45*sqrt(2).
        double[] square = SectionContourMath.SupportWidths(Loop(Rectangle(45, 45)), bins);
        Assert.Equal(45.0, square[0], 1e-6);                                    // theta = 0
        Assert.Equal(45.0, square[90], 1e-6);                                   // theta = 90 deg
        Assert.Equal(45.0, square[180], 1e-6);                                  // opposite flat
        Assert.Equal(45.0 * Math.Sqrt(2), square[45], 0.05);                    // theta = 45 deg
        Assert.Equal(45.0 * Math.Sqrt(2), square[135], 0.05);

        // A 45x41 rectangle keeps the two axes distinct — the support width must not "square" it.
        double[] rect = SectionContourMath.SupportWidths(Loop(Rectangle(45, 41)), bins);
        Assert.Equal(45.0, rect[0], 1e-6);
        Assert.Equal(41.0, rect[90], 1e-6);
    }

    // ---------------------------------------------------------------- 8. degenerate input

    [Fact]
    public void B_degenerate_inputs_are_refused_by_name()
    {
        ContourLoop twoPoints = Loop(ImmutableArray.Create((0.0, 0.0), (1.0, 0.0)));
        ContourLoop collinear = Loop(ImmutableArray.Create((0.0, 0.0), (1.0, 0.0), (2.0, 0.0)));

        var tooFew = Assert.Throws<ArgumentException>(() => SectionContourMath.Resample(twoPoints, 8));
        Assert.Contains("3 points", tooFew.Message, StringComparison.OrdinalIgnoreCase);

        var flat = Assert.Throws<ArgumentException>(() => SectionContourMath.Resample(collinear, 8));
        Assert.Contains("area", flat.Message, StringComparison.OrdinalIgnoreCase);

        var noArea = Assert.Throws<ArgumentException>(() => SectionContourMath.SignedArea(collinear));
        Assert.Contains("area", noArea.Message, StringComparison.OrdinalIgnoreCase);

        var noBins = Assert.Throws<ArgumentException>(() => SectionContourMath.SupportWidths(twoPoints, 360));
        Assert.Contains("3 points", noBins.Message, StringComparison.OrdinalIgnoreCase);

        Assert.Throws<ArgumentException>(() => SectionContourMath.Resample(Loop(Circle(64, 5)), 2));
        Assert.Throws<ArgumentException>(() => SectionContourMath.SupportWidths(Loop(Circle(64, 5)), 0));
        Assert.Throws<ArgumentException>(() => SectionContourMath.Stitch(ImmutableArray<ContourEdge>.Empty));
        Assert.Throws<ArgumentException>(() => SectionContourMath.Stitch(ImmutableArray.Create(Edge((0, 0)))));
        Assert.Throws<ArgumentException>(() => SectionContourMath.NormalizeOrientation(ImmutableArray<ContourLoop>.Empty));
    }

    // ---------------------------------------------------------------- 9. end to end

    [Fact]
    public void B_a_pipe_section_stitches_into_two_nested_loops_with_32_and_28_walls()
    {
        // Phase A's PIPE: 4 edges (two arcs per circle), 2 loops, Ø32 outer + Ø28 bore.
        double pi = Math.PI;
        var pipe = ImmutableArray.Create(
            Edge(Arc(0, 16, 0, pi, 180).ToArray()),
            Edge(Arc(0, 16, pi, 2 * pi, 180).ToArray()),
            Edge(Arc(0, 14, 0, pi, 180).ToArray()),
            Edge(Arc(0, 14, pi, 2 * pi, 180).ToArray()));

        ImmutableArray<ContourLoop> loops = SectionContourMath.Stitch(pipe);
        Assert.Equal(2, loops.Length);

        ImmutableArray<ContourLoop> oriented = SectionContourMath.NormalizeOrientation(loops);
        ContourLoop outer = Assert.Single(oriented, l => l.IsOuter);
        ContourLoop bore = Assert.Single(oriented, l => !l.IsOuter);

        Assert.Equal(16.0, Math.Sqrt(SectionContourMath.SignedArea(outer) / Math.PI), 0.01);
        Assert.Equal(14.0, Math.Sqrt(Math.Abs(SectionContourMath.SignedArea(bore)) / Math.PI), 0.01);

        const int bins = EndProfileBuilder.Samples;
        Assert.All(SectionContourMath.SupportWidths(outer, bins), w => Assert.Equal(32.0, w, 1e-3));
        Assert.All(SectionContourMath.SupportWidths(bore, bins), w => Assert.Equal(28.0, w, 1e-3));

        // The re-packed ring must not change the loop's extents.
        var extents = SectionContourMath.Extents(outer);
        Assert.Equal(32.0, extents.MaxU - extents.MinU, 0.01);
        Assert.Equal(32.0, extents.MaxV - extents.MinV, 0.01);
    }
}
