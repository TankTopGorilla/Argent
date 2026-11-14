using System.Collections.Immutable;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// C — the pure section CLASSIFIER. NO CAD in this file: every case is a hand-built
/// <see cref="SectionContour"/> of synthetic loops, so the ROUND/SQUARE/RECT verdict and the
/// wall arithmetic are proven without loading the native kernel or importing a fixture.
///
/// <para><b>Why synthetic contour loops, not a cut.</b> Phase A measured what a cut really
/// returns (<c>docs/section-contour-spec.md</c> §5): bare edges, open polylines per edge,
/// unreliable winding, and a section that is exactly planar. Phase B turns that into normalised
/// loops. This phase's CAD half (<see cref="ContourSectionReader.TryRead"/>) is proved against
/// real fixtures in the integration suite (phase D); the half that decides a part's family is
/// arithmetic and is proved here.</para>
///
/// <para><b>Dimensions come from support widths, not from extents.</b> A Ø32 tube must read
/// 32.0 and a 45 mm square must read 45.0 even when it is rolled about its own axis — the
/// <c>(u, v)</c> frame is fixed by the stock axis, so an extents-based reader would report a
/// rolled square as 61.5. <c>C_square_reads_the_same_after_a_30_degree_roll</c> pins that.</para>
/// </summary>
public sealed class ContourSectionReaderTests
{
    // The section basis' 360 samples (the arrays the domain compares sample-by-sample).
    private const int Bins = EndProfileBuilder.Samples;

    private static readonly (double X, double Y, double Z) AxisZ = (0, 0, 1);

    /// <summary>The caller-measured topology fields (phase D owns these; C only passes them through).</summary>
    private const int BodyFaceCount = 12;
    private const double AxisExtentMm = 682.0;

    // ---------------------------------------------------------------- synthetic builders

    private static ImmutableArray<(double U, double V)> Circle(int vertices, double radius)
    {
        var builder = ImmutableArray.CreateBuilder<(double U, double V)>(vertices);
        for (int i = 0; i < vertices; i++)
        {
            double theta = i * 2 * Math.PI / vertices;
            builder.Add((radius * Math.Cos(theta), radius * Math.Sin(theta)));
        }

        return builder.ToImmutable();
    }

    /// <summary>Axis-aligned rectangle as a closed ring: corners only, counter-clockwise.</summary>
    private static ImmutableArray<(double U, double V)> Rectangle(double width, double height)
    {
        double halfU = width / 2, halfV = height / 2;
        return ImmutableArray.Create(
            (-halfU, -halfV),
            (+halfU, -halfV),
            (+halfU, +halfV),
            (-halfU, +halfV));
    }

    /// <summary>
    /// The Phase A fixture geometry, not a sharp square: <paramref name="w"/> x
    /// <paramref name="h"/> with corner radius <paramref name="r"/>, four flats joined by four
    /// quarter arcs. SQ45 measures R4 outer / R2 inner and RECT R6.4 / R3.2, so a classifier
    /// that assumes four vertices would fail the real part even though it passes synthetic ones.
    /// </summary>
    private static ImmutableArray<(double U, double V)> RoundedRectangle(
        double w, double h, double r, int arcSegments = 48)
    {
        double halfW = w / 2, halfH = h / 2;
        if (!(r > 0) || r > Math.Min(halfW, halfH)) throw new ArgumentOutOfRangeException(nameof(r));

        double cu = halfW - r, cv = halfH - r;
        var corners = new ((double U, double V) Centre, double From)[]
        {
            ((+cu, -cv), -Math.PI / 2),   // bottom-right, -90deg -> 0deg
            ((+cu, +cv), 0),              // top-right,       0deg -> +90deg
            ((-cu, +cv), Math.PI / 2),    // top-left,      +90deg -> 180deg
            ((-cu, -cv), Math.PI),        // bottom-left,  180deg -> 270deg
        };

        var ring = ImmutableArray.CreateBuilder<(double U, double V)>();
        foreach (((double U, double V) centre, double from) in corners)
        {
            for (int i = 0; i < arcSegments; i++)
            {
                double theta = from + (Math.PI / 2) * i / arcSegments;
                ring.Add((centre.U + r * Math.Cos(theta), centre.V + r * Math.Sin(theta)));
            }
        }

        return ring.ToImmutable();
    }

    private static ImmutableArray<(double U, double V)> Rotate(
        ImmutableArray<(double U, double V)> points, double degrees)
    {
        double radians = degrees * Math.PI / 180;
        double cos = Math.Cos(radians), sin = Math.Sin(radians);
        var rotated = ImmutableArray.CreateBuilder<(double U, double V)>(points.Length);
        foreach ((double u, double v) in points)
        {
            rotated.Add((u * cos - v * sin, u * sin + v * cos));
        }

        return rotated.ToImmutable();
    }

    /// <summary>
    /// A contour as <see cref="ContourSectionReader.TryRead"/> delivers one: normalised by the
    /// production normaliser, so the outer loop is CCW and every hole is CW. Using the real
    /// normaliser here keeps the input identical in shape to the CAD path's output.
    /// </summary>
    private static SectionContour Normalised(params ContourLoop[] loops) =>
        new(SectionContourMath.NormalizeOrientation(ImmutableArray.Create(loops)), "synthetic");

    private static ContourLoop Outer(ImmutableArray<(double U, double V)> points) => new(points, IsOuter: true);

    private static ContourLoop Hole(ImmutableArray<(double U, double V)> points) => new(points, IsOuter: false);

    private static bool Classify(
        SectionContour contour, out ParametricSection? section, out string? reason) =>
        ContourSectionReader.TryClassify(
            contour, AxisZ, BodyFaceCount, AxisExtentMm, out section, out reason);

    /// <summary>Every refusal is <c>false</c>, null section, and a reason that says why.</summary>
    private static string AssertRefused(
        SectionContour contour, out ParametricSection? section)
    {
        bool ok = Classify(contour, out section, out string? reason);

        Assert.False(ok);
        Assert.Null(section);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.StartsWith("contour:", reason!, StringComparison.Ordinal);
        return reason!;
    }

    private static ParametricSection AssertClassified(
        SectionContour contour, string family, out string? reason)
    {
        bool ok = Classify(contour, out ParametricSection? section, out reason);

        Assert.True(ok, $"expected {family}, refused with: {reason}");
        Assert.NotNull(section);
        Assert.Null(reason);
        Assert.Equal(family, section!.Family);

        // The family string is a CONTRACT with PartRecognizer.SectionFamily, which maps
        // "RoundPipe" -> ROUND, "Square" -> SQUARE and EVERYTHING ELSE -> RECT. Asserting against
        // the constant alone is self-referential and let a "ROUND" value through once (it would
        // have been silently re-labelled RECT downstream). Pin the literal vocabulary here.
        Assert.Contains(section.Family, new[] { "RoundPipe", "Square", "RectangularTube" });
        return section;
    }

    // ---------------------------------------------------------------- 1. ROUND

    [Fact]
    public void C_round_pipe_is_read_from_a_constant_support_width()
    {
        // Ø32 x 2 bore: the pipe fixture, as loops. A Ø32 outer must read 32.0, not the 16 mm
        // radius — the support WIDTH convention the domain stores.
        ParametricSection section = AssertClassified(
            Normalised(Outer(Circle(720, 16.0)), Hole(Circle(720, 14.0))),
            ContourSectionReader.FamilyRound, out _);

        Assert.Equal(32.0, section.D1Mm, 0.01);
        Assert.Equal(32.0, section.D2Mm, 0.01);
        Assert.Equal(2.0, section.Wall1Mm, 0.01);
        Assert.Equal(2.0, section.Wall2Mm, 0.01);

        // The stored profile is the support-width array the consumers compare sample-by-sample
        // against a ray scan: 360 samples, 32.0 everywhere, never 16.0.
        Assert.Equal(Bins, section.OuterWidthsMm.Length);
        Assert.All(section.OuterWidthsMm, w => Assert.Equal(32.0, w, 0.01));
        Assert.Equal(Bins, section.InnerWidthsMm.Length);
        Assert.All(section.InnerWidthsMm, w => Assert.Equal(28.0, w, 0.01));
    }

    // ---------------------------------------------------------------- 2. SQUARE

    [Fact]
    public void C_square_tube_reads_45_0_with_a_2_0_wall()
    {
        // 45 x 45 outer, 41 x 41 bore: sharp corners, so the brief's exact w_max = D*sqrt(2).
        ContourLoop outer = Outer(Rectangle(45, 45));

        ParametricSection section = AssertClassified(
            Normalised(outer, Hole(Rectangle(41, 41))),
            ContourSectionReader.FamilySquare, out _);

        Assert.Equal(45.0, section.D1Mm, 0.01);
        Assert.Equal(45.0, section.D2Mm, 0.01);
        Assert.Equal(2.0, section.Wall1Mm, 0.01);
        Assert.Equal(2.0, section.Wall2Mm, 0.01);

        // A square's support width is 45 on the flats and 45*sqrt(2) on the diagonal: that is
        // the corner evidence, and 45 is what the stored profile must carry at theta = 0.
        double[] widths = SectionContourMath.SupportWidths(outer, Bins);
        Assert.Equal(45.0, widths[0], 1e-6);
        Assert.Equal(45.0 * Math.Sqrt(2), widths.Max(), 0.01);
    }

    [Fact]
    public void C_rounded_square_matches_the_phase_A_fixture()
    {
        // SQ45 as exported: R4 outer corners and R2 inner (spec §5.9) — 16 section edges, not 4.
        // Its diagonal width is 60.326 mm against 45*sqrt(2) = 63.640, i.e. 5.2 % SHORT: the
        // brief's flat 2 % corner band would refuse the real part. The implied-fillet rule must
        // still call it SQUARE 45.0 with a 2.0 wall.
        ParametricSection section = AssertClassified(
            Normalised(Outer(RoundedRectangle(45, 45, 4.0)), Hole(RoundedRectangle(41, 41, 2.0))),
            ContourSectionReader.FamilySquare, out _);

        Assert.Equal(45.0, section.D1Mm, 0.01);
        Assert.Equal(45.0, section.D2Mm, 0.01);
        Assert.Equal(2.0, section.Wall1Mm, 0.01);
        Assert.Equal(2.0, section.Wall2Mm, 0.01);
    }

    [Fact]
    public void C_equal_extents_with_hexagonal_corners_is_not_a_square()
    {
        // Equal extents alone are NOT a square: a regular hexagon of the same width has the same
        // two perpendicular minima. Its diagonal width is 1.1547*D against a square's
        // 1.4142*D, which implies a 0.313*D corner radius — above the quarter-side limit — so
        // the corner test is what separates the two. Without it every regular polygon would be
        // cut as square tube.
        var hexagon = ImmutableArray.CreateBuilder<(double U, double V)>(60);
        for (int i = 0; i < 60; i++)
        {
            double theta = i * 2 * Math.PI / 60;
            double circumradius = 22.5 / Math.Cos(Math.PI / 6);   // apothem 22.5 => width 45
            hexagon.Add((circumradius * Math.Cos(theta), circumradius * Math.Sin(theta)));
        }

        var hole = ImmutableArray.CreateBuilder<(double U, double V)>(60);
        double innerCircumradius = 20.5 / Math.Cos(Math.PI / 6);
        for (int i = 0; i < 60; i++)
        {
            double theta = i * 2 * Math.PI / 60;
            hole.Add((innerCircumradius * Math.Cos(theta), innerCircumradius * Math.Sin(theta)));
        }

        string reason = AssertRefused(
            Normalised(Outer(hexagon.ToImmutable()), Hole(hole.ToImmutable())), out _);

        Assert.Contains("not a square", reason, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- 3. RECT

    [Fact]
    public void C_rect_tube_reads_60_by_40_with_a_3_2_wall()
    {
        // 60 x 40 outer, 53.6 x 33.6 bore: 3.2 mm walls, the RECT fixture's nominals.
        ParametricSection section = AssertClassified(
            Normalised(Outer(Rectangle(60, 40)), Hole(Rectangle(53.6, 33.6))),
            ContourSectionReader.FamilyRect, out _);

        // Either order is acceptable (the (u, v) frame is the axis', not the part's) — but the
        // pair must be exactly {40, 60} and the walls must pair with it.
        Assert.Equal(60.0, Math.Max(section.D1Mm, section.D2Mm), 0.01);
        Assert.Equal(40.0, Math.Min(section.D1Mm, section.D2Mm), 0.01);
        Assert.Equal(3.2, section.Wall1Mm, 0.01);
        Assert.Equal(3.2, section.Wall2Mm, 0.01);

        // The smaller extent is D1 (the existing profile-axis convention), and each wall is
        // measured against ITS OWN axis, not the other one: a crossed pairing reads 6.4/0.0.
        Assert.Equal(40.0, section.D1Mm, 0.01);
        Assert.Equal(60.0, section.D2Mm, 0.01);
    }

    [Fact]
    public void C_rounded_rect_matches_the_phase_A_fixture()
    {
        // RECT as exported: R6.4 outer / R3.2 inner, flats 47.200 x 27.200 on both loops
        // (spec §5.9). The corner radii must not move the 60/40/3.2 nominals.
        ParametricSection section = AssertClassified(
            Normalised(
                Outer(RoundedRectangle(60, 40, 6.4)),
                Hole(RoundedRectangle(53.6, 33.6, 3.2))),
            ContourSectionReader.FamilyRect, out _);

        Assert.Equal(60.0, Math.Max(section.D1Mm, section.D2Mm), 0.01);
        Assert.Equal(40.0, Math.Min(section.D1Mm, section.D2Mm), 0.01);
        Assert.Equal(3.2, section.Wall1Mm, 0.01);
        Assert.Equal(3.2, section.Wall2Mm, 0.01);
    }

    // ---------------------------------------------------------------- 4. multi-interval

    [Fact]
    public void C_six_loop_section_is_refused_as_multi_interval()
    {
        // SIGMA: outer 45 x 45, four corner cavities, one bore — six loops. The loop count IS
        // the multi-interval verdict (spec §5.10), so the refusal must name it; a classified
        // 45 x 45 "tube" here would be a fabricated wall.
        var sigma = Normalised(
            Outer(Rectangle(45, 45)),
            Hole(Rectangle(6, 6)),
            Hole(Rectangle(6, 6)),
            Hole(Rectangle(6, 6)),
            Hole(Rectangle(6, 6)),
            Hole(Rectangle(5, 5)));

        string reason = AssertRefused(sigma, out _);

        Assert.Contains("6", reason, StringComparison.Ordinal);
        Assert.Contains("multi-interval", reason, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- 5. no bore

    [Fact]
    public void C_single_loop_without_a_bore_is_refused()
    {
        // A solid 45 x 45 bar: one loop, no wall. ParametricSection needs two positive walls,
        // and a bar is not a tube — inventing 0 (or any) wall would feed the nester a fiction.
        string reason = AssertRefused(Normalised(Outer(Rectangle(45, 45))), out _);

        Assert.Contains("bore", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1 loop", reason, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- 6. degenerate input

    [Fact]
    public void C_two_point_loop_is_refused_not_thrown()
    {
        // A "loop" of two points bounds nothing. The classifier refuses with a named reason
        // rather than letting the arithmetic layer throw an unattributed ArgumentException.
        var broken = new SectionContour(
            ImmutableArray.Create(
                Outer(ImmutableArray.Create((0.0, 0.0), (45.0, 0.0))),
                Hole(Rectangle(41, 41))),
            "synthetic");

        string reason = AssertRefused(broken, out _);

        Assert.Contains("outer loop", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2 point", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("at least 3", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void C_collinear_loop_is_refused_not_thrown()
    {
        // Three collinear points have zero area: a defective cut, never a section.
        var broken = new SectionContour(
            ImmutableArray.Create(
                Outer(ImmutableArray.Create((0.0, 0.0), (20.0, 0.0), (45.0, 0.0))),
                Hole(Rectangle(41, 41))),
            "synthetic");

        string reason = AssertRefused(broken, out _);

        Assert.Contains("area", reason, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- 7. frame independence

    [Fact]
    public void C_square_reads_the_same_after_a_30_degree_roll()
    {
        // The (u, v) basis is fixed by the stock axis, so a square tube rolled 30 degrees about
        // that axis has u/v EXTENTS of 61.5 x 61.5 — an extents-based reader would call it a
        // 61.5 mm square and cut the wrong stock. Support widths are rotation-invariant: 45.0.
        ImmutableArray<(double U, double V)> rolled = Rotate(Rectangle(45, 45), 30);

        var extents = SectionContourMath.Extents(new ContourLoop(rolled, IsOuter: true));
        Assert.Equal(61.5, extents.MaxU - extents.MinU, 0.1);   // what NOT to measure

        ParametricSection section = AssertClassified(
            Normalised(Outer(rolled), Hole(Rotate(Rectangle(41, 41), 30))),
            ContourSectionReader.FamilySquare, out _);

        Assert.Equal(45.0, section.D1Mm, 0.01);
        Assert.Equal(45.0, section.D2Mm, 0.01);
        Assert.Equal(2.0, section.Wall1Mm, 0.01);
        Assert.Equal(2.0, section.Wall2Mm, 0.01);
    }

    // ---------------------------------------------------------------- 8. contract pass-through

    [Fact]
    public void C_axis_is_unit_and_canonically_signed_and_topology_is_passed_through()
    {
        // DetectAxis' convention: the axis is unit and X-dominant (then +Y, then +Z), so the
        // same part read twice reports ONE axis. A reversed input must come back canonical.
        bool ok = ContourSectionReader.TryClassify(
            Normalised(Outer(Rectangle(45, 45)), Hole(Rectangle(41, 41))),
            (0, -1, 0), bodyFaceCount: 9, axisExtentMm: 345.0,
            out ParametricSection? section, out string? reason);

        Assert.True(ok, reason);
        Assert.NotNull(section);
        Assert.Equal(0.0, section!.Axis.X, 12);
        Assert.Equal(1.0, section.Axis.Y, 12);
        Assert.Equal(0.0, section.Axis.Z, 12);

        // BodyFaceCount / AxisExtentMm are the CALLER's measurements (phase D): passed through
        // unchanged, never recomputed here.
        Assert.Equal(9, section.BodyFaceCount);
        Assert.Equal(345.0, section.AxisExtentMm, 12);
    }

    // ---------------------------------------------------------------- 7. the outline screen

    [Fact]
    public void C_hexagonal_ring_is_refused_as_not_rectangular()
    {
        // A REAL hexagon tube (six sides, not a finely sampled circle): 45 mm across corners,
        // 3 mm wall. Its two perpendicular minima are 38.971 and 44.138, so it used to fall into
        // the RECT branch and read as a "verified" 38.971 x 44.138 rectangular tube with
        // 2.598/2.943 mm walls. The outline screen counts its six flats and refuses it by name.
        var hexagon = ImmutableArray.CreateBuilder<(double U, double V)>(6);
        var hexagonBore = ImmutableArray.CreateBuilder<(double U, double V)>(6);
        for (int i = 0; i < 6; i++)
        {
            double theta = i * Math.PI / 3;
            hexagon.Add((22.5 * Math.Cos(theta), 22.5 * Math.Sin(theta)));
            hexagonBore.Add((19.5 * Math.Cos(theta), 19.5 * Math.Sin(theta)));
        }

        string reason = AssertRefused(
            Normalised(Outer(hexagon.ToImmutable()), Hole(hexagonBore.ToImmutable())), out _);

        Assert.Contains("not a rectangular tube", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("3 maximum(s) per half turn", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hexagonal", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void C_elliptical_ring_is_refused_as_a_curved_section()
    {
        // A 50 x 30 elliptical tube, 2 mm wall. It has NO straight side, so the same screen names
        // the outline as curved instead of reading it as a 29.982 x 49.876 rectangular tube.
        static ImmutableArray<(double U, double V)> Ellipse(double major, double minor, int samples)
        {
            var ring = ImmutableArray.CreateBuilder<(double U, double V)>(samples);
            for (int i = 0; i < samples; i++)
            {
                double theta = i * 2 * Math.PI / samples;
                ring.Add((major * Math.Cos(theta), minor * Math.Sin(theta)));
            }

            return ring.ToImmutable();
        }

        string reason = AssertRefused(
            Normalised(Outer(Ellipse(25, 15, 180)), Hole(Ellipse(23, 13, 180))), out _);

        Assert.Contains("not a rectangular tube", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("curved", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void C_the_screen_names_the_refusal_kind_so_the_caller_can_tell_verdicts_from_doubts()
    {
        // The reader distinguishes "this is not a rectangular tube" (a verdict the caller must
        // refuse) from "there is no bore" and "multi-interval" (which the caller may still hand to
        // the established path). That distinction is an enum, never a message substring.
        var hexagon = ImmutableArray.CreateBuilder<(double U, double V)>(6);
        for (int i = 0; i < 6; i++)
        {
            double theta = i * Math.PI / 3;
            hexagon.Add((22.5 * Math.Cos(theta), 22.5 * Math.Sin(theta)));
        }

        ContourSectionReader.TryClassify(
            Normalised(Outer(hexagon.ToImmutable()), Hole(Rectangle(30, 30))),
            AxisZ, BodyFaceCount, AxisExtentMm, out _, out _,
            out ContourSectionReader.ContourRefusal notRectangular);
        Assert.Equal(ContourSectionReader.ContourRefusal.NotRectangular, notRectangular);

        ContourSectionReader.TryClassify(
            Normalised(Outer(Rectangle(45, 45))), AxisZ, BodyFaceCount, AxisExtentMm,
            out _, out _, out ContourSectionReader.ContourRefusal noBore);
        Assert.Equal(ContourSectionReader.ContourRefusal.NoBore, noBore);

        bool ok = ContourSectionReader.TryClassify(
            Normalised(Outer(Rectangle(60, 40)), Hole(Rectangle(53.6, 33.6))),
            AxisZ, BodyFaceCount, AxisExtentMm, out ParametricSection? section, out string? reason,
            out ContourSectionReader.ContourRefusal none);
        Assert.True(ok, reason);
        Assert.NotNull(section);
        Assert.Equal(ContourSectionReader.ContourRefusal.None, none);
    }


    [Fact]
    public void C_refuses_a_non_finite_axis_extent_instead_of_storing_it()
    {
        // Fail closed: a NaN length must never reach the nester inside a "classified" section.
        bool ok = ContourSectionReader.TryClassify(
            Normalised(Outer(Rectangle(45, 45)), Hole(Rectangle(41, 41))),
            AxisZ, BodyFaceCount, double.NaN, out ParametricSection? section, out string? reason);

        Assert.False(ok);
        Assert.Null(section);
        Assert.StartsWith("contour:", reason!, StringComparison.Ordinal);
    }
}
