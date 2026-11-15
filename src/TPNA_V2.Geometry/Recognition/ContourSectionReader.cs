using System.Collections.Immutable;
using System.Globalization;
using OcctSharp;

namespace TPNA_V2.Geometry.Recognition;

/// <summary>
/// CAD→numbers bridge for the section-by-contour path: cuts a cross-section, turns the cut's
/// bare edges into normalised loops, and classifies those loops into the existing
/// <see cref="ParametricSection"/> contract.
///
/// <para><b>Why a cut and not a face census.</b> A section is the one representation STEP and
/// IGES agree on: the same Ø32 pipe is <c>Cylinder</c>+<c>Plane</c> read as STEP and
/// <c>SurfaceOfRevolution</c>+<c>BSplineSurface</c> read as IGES, with identical geometry. A
/// face-type census therefore had to measure its way around the enum. The contour answers the
/// two questions that matter directly: the loops are geometry, and their COUNT is the
/// multi-interval verdict.</para>
///
/// <para><b>What the cut actually delivers</b> (Phase A, <c>docs/section-contour-spec.md</c> §5):
/// <c>CreateSection</c> returns a compound of bare EDGES (0 faces, 0 wires) and
/// <c>CopyPolylines</c> returns one OPEN polyline per edge — <c>DrawingPolyline.Closed</c> was
/// false on every polyline ever measured, including a 180° arc. Loops therefore exist only after
/// stitching by endpoint identity, which is <see cref="SectionContourMath.Stitch"/>'s job.
/// Winding is equally untrustworthy (PIPE arrives both loops CCW, SQ45 and RECT both CW, SIGMA
/// mixed), so orientation is normalised from area and containment.</para>
///
/// <para><b>Dimensions come from support widths.</b> <see cref="SectionContourMath.Extents"/> is
/// measured in the section plane's <c>(u, v)</c> frame, which the STOCK AXIS fixes — not the
/// part's own faces. A square tube rolled 30° about its axis has 61.5 x 61.5 mm extents and
/// would be cut from the wrong stock; its support widths still read 45.000. Support widths are
/// also the convention the stored profile uses (a Ø32 tube stores 32.0, not the 16 mm radius),
/// so the classification and the arrays cannot disagree.</para>
/// </summary>
public static class ContourSectionReader
{
    /// <summary>
    /// Why a contour was refused, in the terms the CALLER needs: it decides whether the
    /// established ray path could still rescue the part. This is deliberately not a message
    /// substring — the caller must not have to parse prose to know whether a refusal is a
    /// verdict about the part or a statement that this reader could not settle it.
    /// </summary>
    public enum ContourRefusal
    {
        /// <summary>Not refused: the contour classified.</summary>
        None = 0,

        /// <summary>
        /// More than two loops — a multi-interval section. The caller deliberately falls through
        /// to the established path so the topology screen can issue its own product message
        /// (sigma cannot be laser cut); the loop count is already in the evidence.
        /// </summary>
        MultiInterval,

        /// <summary>
        /// One loop and no bore, where that single outline is CONVEX: a solid bar. There is no wall
        /// to measure. The caller may re-cut clear of mid-span before refusing, because a laser
        /// feature at exactly mid-span removes the bore there.
        /// </summary>
        NoBore,

        /// <summary>
        /// One loop and no bore, where that single outline is CONCAVE: an OPEN profile (a channel, an
        /// angle). A tube needs an inner loop to measure a wall, and an open profile has no closed
        /// bore to measure — but it also is not a solid bar, and the reason a machinist reads must say
        /// what the part actually is (<see cref="NoBore"/>'s text, "a solid bar is not a tube", is
        /// simply wrong for a channel).
        /// <para><b>The caller must still re-cut clear of mid-span first.</b> A pipe with a hole
        /// drilled through both walls has a CONCAVE single loop at mid-span too (measured: a D32x2
        /// pipe with a D12 cross-hole reads 1 loop with 62 reflex vertices at 50 %), so this refusal
        /// alone is not terminal — it is terminal only once the re-cut stations corroborate it.</para>
        /// </summary>
        OpenSection,

        /// <summary>
        /// The cut succeeded and the section's own OUTLINE is not a rectangular tube (a hexagonal,
        /// elliptical or other polygon section). No downstream path can represent it as a round
        /// pipe or a rectangular tube, so the caller must refuse the part by this reason instead
        /// of letting the width model fabricate a rectangle.
        /// </summary>
        NotRectangular,

        /// <summary>Degenerate measurement: empty/all-collinear loop, no area, bad axis, a
        /// non-positive wall, or an axial extent that is not a length.</summary>
        Degenerate,
    }

    /// <summary>Production sampling from Phase A's measurements (delta &lt;= 0.0099 mm, 10x margin).</summary>
    public const bool Approximate = true;

    /// <summary>Polyline samples per curved section edge (Phase A's recommended production setting).</summary>
    public const int SamplesPerCurve = 64;

    /// <summary>Round-pipe family, in <see cref="ParametricSection.Family"/>'s vocabulary.</summary>
    public const string FamilyRound = "RoundPipe";

    /// <summary>Square-tube family, in <see cref="ParametricSection.Family"/>'s vocabulary.</summary>
    public const string FamilySquare = "Square";

    /// <summary>Rectangular-tube family, in <see cref="ParametricSection.Family"/>'s vocabulary.</summary>
    public const string FamilyRect = "RectangularTube";

    /// <summary>Support-profile samples: the section scan's own 360-ray basis, so a contour
    /// profile and a ray profile are comparable sample-by-sample.</summary>
    private const int ProfileSamples = EndProfileBuilder.Samples;

    /// <summary>
    /// Dimension screen (mm) — the same 0.05 mm quantum the product's fixed dimension rules use.
    /// Phase A measured a worst contour error of 0.0099 mm at this sampling, so the screen sits
    /// 5x above the measurement noise and 10x below the 0.5 mm SQUARE/RECT split.
    /// </summary>
    private const double DimensionToleranceMm = 0.05;

    /// <summary>
    /// Planarity gate (mm). Phase A measured &lt;= 3.3E-14 mm off the section plane on every
    /// fixture, so the 2D projection is lossless; a point millimetres off the plane is a
    /// defective cut, not noise, and the projection would then be a lie.
    /// </summary>
    private const double PlanarityToleranceMm = 1e-6;

    /// <summary>
    /// Maximum implied corner radius a SQUARE may have, as a fraction of its side. Sharp squares
    /// imply 0; the Phase A SQ45 fixture (R4 on a 45 mm side) implies 4/45 = 0.089. A regular
    /// hexagon implies 0.313 and a regular octagon 0.401, so this separates a rounded square
    /// from any other regular polygon of the same width.
    /// </summary>
    private const double MaxImpliedCornerFraction = 0.25;

    /// <summary>Upper bound on the support-width maximum relative to D*sqrt(2), for SQUARE.</summary>
    private const double MaxCornerExcess = 1.02;

    /// <summary>Minimum |cos| between two profile directions for them to count as perpendicular.</summary>
    private const double PerpendicularCos = 0.05;

    /// <summary>
    /// Height a support-width maximum must stand above the nearer of its two neighbouring minima
    /// to count as a CORNER of the section, mm. Below this the profile is smooth: it is the same
    /// 0.05 mm quantum the product's dimension screen uses, applied to a shape question.
    /// </summary>
    private const double PeakProminenceMm = 0.05;

    // ------------------------------------------------------------------ TryRead

    /// <summary>
    /// Cuts <paramref name="shape"/> with a plane perpendicular to <paramref name="axis"/> at
    /// <paramref name="stationMm"/> and returns the normalised contour. Returns false with a
    /// named reason (never throws for a geometry verdict; a
    /// <see cref="NativeEnvironmentException"/> is allowed out).
    /// </summary>
    /// <remarks>
    /// <b>Plane origin.</b> The plane is <c>{p : p·a = t}</c>, so its position along the axis is
    /// all that matters; its position WITHIN the plane only chooses the 2D frame origin. The
    /// origin here is <c>t·a</c> — derived from the axis and station alone. A volume COM or a
    /// bounding-box centre is WRONG for a mitered prism (Phase A measured a 58 mm drift from a
    /// "largest polyline centroid" anchor), so neither is used.
    /// <para><b>Centring.</b> After projecting, the points' extent centre is subtracted. Because
    /// both basis vectors are perpendicular to the axis, <c>o0 + cu·u + cv·v</c> lies on the SAME
    /// plane and every projected point shifts by exactly <c>-(cu, cv)</c>: this is algebraically
    /// the Phase A two-pass refit (cut → extent centre → refit, residual 0.0-1.4E-14 mm) without
    /// paying for the second cut.</para>
    /// </remarks>
    public static bool TryRead(
        Shape shape,
        (double X, double Y, double Z) axis,
        double stationMm,
        out SectionContour? contour,
        out string? reason)
    {
        contour = null;
        reason = null;

        if (shape is null || shape.IsNull)
        {
            reason = Refuse("the shape is null - there is nothing to cut");
            return false;
        }

        if (!TryUnitAxis(axis, out (double X, double Y, double Z) a, out string? axisWhy))
        {
            reason = Refuse(axisWhy);
            return false;
        }

        if (!double.IsFinite(stationMm))
        {
            reason = Refuse($"the station is not a finite length ({Fmt(stationMm)} mm)");
            return false;
        }

        var (u, v) = SolidMeasurement.SectionBasis(a);
        var origin = new GpXyz(stationMm * a.X, stationMm * a.Y, stationMm * a.Z);

        Shape? section = null;
        try
        {
            section = TechnicalDrawing.CreateSection(
                shape, new GpPlane(origin, new GpXyz(a.X, a.Y, a.Z)), Approximate);
            if (section is null || section.IsNull)
            {
                reason = Refuse(
                    $"the section cut returned no shape at station {Fmt(stationMm)} mm " +
                    $"(axis {Axis3(a)}; the plane does not cross the solid)");
                return false;
            }

            IReadOnlyList<DrawingPolyline>? polylines =
                TechnicalDrawing.CopyPolylines(section, SamplesPerCurve);
            if (polylines is null || polylines.Count == 0)
            {
                reason = Refuse(
                    $"the section cut produced no polylines at station {Fmt(stationMm)} mm " +
                    $"(axis {Axis3(a)}; section kind {section.Kind})");
                return false;
            }

            // Project into the section plane's (u, v) frame, tracking the worst out-of-plane
            // deviation: the projection is only lossless while the section is planar.
            var edges = ImmutableArray.CreateBuilder<ContourEdge>(polylines.Count);
            double minU = double.PositiveInfinity, maxU = double.NegativeInfinity;
            double minV = double.PositiveInfinity, maxV = double.NegativeInfinity;
            double maxOffPlane = 0;

            for (int i = 0; i < polylines.Count; i++)
            {
                IReadOnlyList<GpPoint>? points = polylines[i].Points;
                int count = points?.Count ?? 0;
                if (count < 2)
                {
                    reason = Refuse(
                        $"section edge {i} of {polylines.Count} carries {count} point(s) - " +
                        "an edge needs at least 2 to have a direction");
                    return false;
                }

                var projected = ImmutableArray.CreateBuilder<(double U, double V)>(count);
                for (int k = 0; k < count; k++)
                {
                    GpPoint p = points![k];
                    double dx = p.X - origin.X, dy = p.Y - origin.Y, dz = p.Z - origin.Z;

                    double pu = dx * u.X + dy * u.Y + dz * u.Z;
                    double pv = dx * v.X + dy * v.Y + dz * v.Z;
                    double pa = dx * a.X + dy * a.Y + dz * a.Z;

                    if (!double.IsFinite(pu) || !double.IsFinite(pv) || !double.IsFinite(pa))
                    {
                        reason = Refuse(
                            $"section edge {i} point {k} is not finite - it is not a measurement");
                        return false;
                    }

                    maxOffPlane = Math.Max(maxOffPlane, Math.Abs(pa));
                    if (pu < minU) minU = pu;
                    if (pu > maxU) maxU = pu;
                    if (pv < minV) minV = pv;
                    if (pv > maxV) maxV = pv;

                    projected.Add((pu, pv));
                }

                edges.Add(new ContourEdge(projected.ToImmutable()));
            }

            if (maxOffPlane > PlanarityToleranceMm)
            {
                reason = Refuse(
                    $"the section is not planar: a point lies {Fmt(maxOffPlane, "E3")} mm off " +
                    $"the cut plane (limit {Fmt(PlanarityToleranceMm, "E1")} mm), so projecting " +
                    "it to 2D would lose geometry");
                return false;
            }

            // Exact in-plane refit: subtract the extent centre (see the remarks — this IS the
            // two-pass cut's origin, since u and v are perpendicular to the axis).
            double centreU = 0.5 * (minU + maxU);
            double centreV = 0.5 * (minV + maxV);

            var centred = ImmutableArray.CreateBuilder<ContourEdge>(edges.Count);
            foreach (ContourEdge edge in edges)
            {
                var moved = ImmutableArray.CreateBuilder<(double U, double V)>(edge.Points.Length);
                foreach ((double pu, double pv) in edge.Points)
                {
                    moved.Add((pu - centreU, pv - centreV));
                }

                centred.Add(new ContourEdge(moved.ToImmutable()));
            }

            ImmutableArray<ContourLoop> loops;
            try
            {
                loops = SectionContourMath.NormalizeOrientation(
                    SectionContourMath.Stitch(centred.ToImmutable()));
            }
            catch (ArgumentException ex)
            {
                // Stitch/NormalizeOrientation throw for an unclosable edge set, a degenerate ring
                // or two disjoint outer regions. Each is a verdict about THIS cut.
                reason = Refuse(ex.Message);
                return false;
            }

            contour = new SectionContour(loops, "section-edges");
            return true;
        }
        catch (Exception ex) when (ex is not NativeEnvironmentException)
        {
            reason = Refuse(
                $"the section cut failed at station {Fmt(stationMm)} mm (axis {Axis3(a)}): " +
                $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
        finally
        {
            section?.Dispose();
        }
    }

    // ------------------------------------------------------------------ TryClassify

    /// <summary>
    /// Classifies a normalised contour into the existing <see cref="ParametricSection"/>
    /// contract. Pure: no CAD types, no solid, no kernel.
    /// </summary>
    /// <param name="contour">A contour as <see cref="TryRead"/> returns one (outer CCW, holes CW).</param>
    /// <param name="axis">The stock axis. Only its DIRECTION is used: it is normalised and
    /// canonically signed, so the same part read twice reports one axis.</param>
    /// <param name="bodyFaceCount">The caller's measured body face count (phase D), passed through.</param>
    /// <param name="axisExtentMm">The caller's measured axial extent (phase D), passed through.</param>
    /// <remarks>
    /// <b>Family rules, in order.</b> ROUND when the outer support width is constant to 0.05 mm
    /// over all 360 samples (a circle is the only convex section with a direction-independent
    /// support width). SQUARE when the two profile extents agree to 0.05 mm and the corners are
    /// square — the support-width maximum must not exceed <c>D·sqrt2</c> and must imply a corner
    /// radius below a quarter of the side. RECT when the extents differ. More than two loops is
    /// multi-interval and is refused by loop COUNT, which replaces the old face-count special
    /// case as the semantic verdict.
    /// </remarks>
    public static bool TryClassify(
        SectionContour contour,
        (double X, double Y, double Z) axis,
        int bodyFaceCount,
        double axisExtentMm,
        out ParametricSection? section,
        out string? reason)
        => TryClassify(contour, axis, bodyFaceCount, axisExtentMm, out section, out reason, out _);

    /// <inheritdoc cref="TryClassify(SectionContour, ValueTuple{double,double,double}, int, double, out ParametricSection?, out string?)"/>
    /// <param name="refusal">Why it refused, in the caller's terms — see <see cref="ContourRefusal"/>.
    /// <see cref="ContourRefusal.None"/> when the method returns true.</param>
    public static bool TryClassify(
        SectionContour contour,
        (double X, double Y, double Z) axis,
        int bodyFaceCount,
        double axisExtentMm,
        out ParametricSection? section,
        out string? reason,
        out ContourRefusal refusal)
    {
        section = null;
        reason = null;
        // Every early return is an unusable measurement unless a branch names a stronger reason.
        refusal = ContourRefusal.Degenerate;

        if (contour is null)
        {
            reason = Refuse("the contour is null");
            return false;
        }

        ImmutableArray<ContourLoop> loops = contour.Loops;
        int loopCount = loops.IsDefault ? 0 : loops.Length;
        if (loopCount == 0)
        {
            reason = Refuse("the contour carries no loops - an empty contour is a failed cut");
            return false;
        }

        if (loopCount > 2)
        {
            // The semantic multi-interval verdict: extra loops are real holes (SIGMA measures 6),
            // and the single-wall tube model cannot represent them.
            reason = Refuse(
                $"multi-interval section: {loopCount} loops (a tube section has 2 - one outer " +
                "contour and one bore)");
            refusal = ContourRefusal.MultiInterval;
            return false;
        }

        if (loopCount == 1)
        {
            ContourLoop only = loops[0];
            if (only is null)
            {
                reason = Refuse("loop 0 is null");
                return false;
            }

            // ONE loop means a solid bar OR an open profile, and the difference is measurable on the
            // loop itself: a solid bar's outline is convex, an open profile's turns back on itself
            // (the channel notch, the angle's inner corner, and — measured on both real fixtures —
            // every sample of the tessellated fillet chain). Naming them separately is what lets the
            // caller tell a verdict from a doubt: NoBore's text ("a solid bar is not a tube") is a
            // false statement about a channel, and the caller must not spend the ray fallback
            // re-deriving a section this cut has already described.
            bool convex;
            try
            {
                convex = SectionContourMath.IsConvex(only);
            }
            catch (ArgumentException ex)
            {
                // A single loop that bounds no material has no convexity to report. That is a
                // DEGENERATE measurement, not an open profile: refuse it as such rather than
                // guessing, and never let it escape as an exception (this method's contract is that
                // a geometry verdict is a return value).
                reason = Refuse(ex.Message);
                refusal = ContourRefusal.Degenerate;
                return false;
            }

            if (!convex)
            {
                reason = Refuse(
                    "1 loop and no bore, and that single outline is CONCAVE (it turns back on " +
                    "itself): an OPEN profile - a channel, an angle - not a closed tube. A tube " +
                    "needs an inner loop to measure a wall, and an open profile has no closed bore " +
                    "to measure; open sections are not supported yet, so no verified profile is " +
                    "issued");
                refusal = ContourRefusal.OpenSection;
                return false;
            }

            reason = Refuse(
                "1 loop and no bore: a tube needs an inner loop to measure a wall, and a solid " +
                "bar is not a tube");
            refusal = ContourRefusal.NoBore;
            return false;
        }

        if (!TryUnitAxis(axis, out (double X, double Y, double Z) a, out string? axisWhy))
        {
            reason = Refuse(axisWhy);
            return false;
        }

        if (!double.IsFinite(axisExtentMm) || !(axisExtentMm > 0))
        {
            reason = Refuse(
                $"the axial extent is not a positive finite length ({Fmt(axisExtentMm)} mm)");
            return false;
        }

        ContourLoop? outer = null, inner = null;
        for (int i = 0; i < loops.Length; i++)
        {
            ContourLoop loop = loops[i];
            if (loop is null)
            {
                reason = Refuse($"loop {i} is null");
                return false;
            }

            if (loop.IsOuter)
            {
                if (outer is not null)
                {
                    reason = Refuse(
                        $"the contour marks more than one loop as outer (of {loopCount}) - " +
                        "it is not a normalised contour");
                    return false;
                }

                outer = loop;
            }
            else
            {
                inner = loop;
            }
        }

        if (outer is null || inner is null)
        {
            reason = Refuse(
                $"the contour is not normalised: {loopCount} loops but " +
                $"{(outer is null ? "no outer loop" : "no hole")} - " +
                "SectionContourMath.NormalizeOrientation marks exactly one outer loop");
            return false;
        }

        if (outer.Points.IsDefaultOrEmpty || outer.Points.Length < 3)
        {
            reason = Refuse(
                $"the outer loop carries {(outer.Points.IsDefault ? 0 : outer.Points.Length)} " +
                "point(s) - a loop needs at least 3 to bound an area");
            return false;
        }

        if (inner.Points.IsDefaultOrEmpty || inner.Points.Length < 3)
        {
            reason = Refuse(
                $"the inner loop carries {(inner.Points.IsDefault ? 0 : inner.Points.Length)} " +
                "point(s) - a loop needs at least 3 to bound an area");
            return false;
        }

        double outerArea, innerArea;
        try
        {
            outerArea = Math.Abs(SectionContourMath.SignedArea(outer));
            innerArea = Math.Abs(SectionContourMath.SignedArea(inner));
        }
        catch (ArgumentException ex)
        {
            reason = Refuse(ex.Message);
            return false;
        }

        if (!(outerArea > 0))
        {
            reason = Refuse(
                $"the outer loop bounds no area ({Fmt(outerArea)} mm2) - its points are " +
                "collinear or coincident");
            return false;
        }

        if (!(innerArea > 0))
        {
            reason = Refuse(
                $"the inner loop bounds no area ({Fmt(innerArea)} mm2) - its points are " +
                "collinear or coincident");
            return false;
        }

        if (!(innerArea < outerArea))
        {
            reason = Refuse(
                $"the inner loop ({Fmt(innerArea, "F3")} mm2) is not smaller than the outer " +
                $"({Fmt(outerArea, "F3")} mm2) - the loops are in the wrong roles");
            return false;
        }

        double[] outerWidths, innerWidths;
        try
        {
            outerWidths = SectionContourMath.SupportWidths(outer, ProfileSamples);
            innerWidths = SectionContourMath.SupportWidths(inner, ProfileSamples);
        }
        catch (ArgumentException ex)
        {
            reason = Refuse(ex.Message);
            return false;
        }

        // Profile axes: the minimum support width and the minimum PERPENDICULAR to it — the same
        // rule (and the same tie-break toward the lowest index) SolidMeasurement.ClassifySection
        // applies to a ray scan, so a contour part and its scanned twin report the same pair.
        int i1 = ArgMin(outerWidths);
        int j1 = PerpendicularMinimum(outerWidths, i1);
        double d1 = outerWidths[i1];
        double d2 = outerWidths[j1];

        if (!double.IsFinite(d1) || !double.IsFinite(d2) || !(d2 > 0))
        {
            reason = Refuse(
                $"the outer support widths are not usable (D1 {Fmt(d1)} mm, D2 {Fmt(d2)} mm)");
            return false;
        }

        // The smaller extent is D1: both existing producers order the profile pair that way
        // (ClassifySection picks the minimum width first; ParametricSectionReader swaps so
        // span1 <= span2), so a contour part and a face-topology part stay comparable.
        if (d2 < d1)
        {
            (i1, j1) = (j1, i1);
            (d1, d2) = (d2, d1);
        }

        double widthMax = outerWidths.Max();
        double widthMin = outerWidths.Min();
        string family;
        double wall1, wall2;

        if (widthMax - widthMin <= DimensionToleranceMm)
        {
            // A circle: the only convex section whose support width is direction-independent.
            family = FamilyRound;
            d1 = d2 = outerWidths.Average();

            // Centrally symmetric by construction, so the opposite rays cancel: the wall is half
            // the difference of the mean widths, exactly as ClassifySection's ROUND branch.
            double wall = 0.5 * (d1 - innerWidths.Average());
            wall1 = wall2 = wall;
        }
        else if (Math.Abs(d1 - d2) <= DimensionToleranceMm)
        {
            // Equal extents but not round: a rounded square (or another regular polygon). The
            // corner test separates them: a square's diagonal support width is D*sqrt2 on sharp
            // corners, and less as the corners round off.
            double diagonal = d1 * Math.Sqrt(2);
            double impliedRadius = (diagonal - widthMax) / (2 * (Math.Sqrt(2) - 1));

            if (widthMax > diagonal * MaxCornerExcess)
            {
                reason = Refuse(
                    $"the section has equal extents ({Fmt(d1, "F3")} x {Fmt(d2, "F3")} mm) but " +
                    $"its diagonal support width {Fmt(widthMax, "F3")} mm exceeds " +
                    $"{Fmt(diagonal, "F3")} mm = D*sqrt2: the shape is not a square");
                return false;
            }

            if (impliedRadius > MaxImpliedCornerFraction * d1)
            {
                reason = Refuse(
                    $"the section has equal extents ({Fmt(d1, "F3")} x {Fmt(d2, "F3")} mm) but " +
                    $"its corners imply a {Fmt(impliedRadius, "F3")} mm radius " +
                    $"(> {Fmt(MaxImpliedCornerFraction * d1, "F3")} mm) - a regular polygon, " +
                    "not a square");
                return false;
            }

            family = FamilySquare;
            wall1 = 0.5 * (d1 - innerWidths[i1]);
            wall2 = 0.5 * (d2 - innerWidths[j1]);
        }
        else
        {
            // THE RECTANGLE SCREEN. Until this existed, the RECT branch was the catch-all: any
            // section whose widths were neither constant (ROUND) nor equal (SQUARE) became a
            // "rectangular tube" with fabricated dimensions. Probe evidence (Gap 5, synthetic
            // solids, 40/50/60 % stations): a regular hexagon tube read 38.971 x 44.138 with
            // 2.598/2.943 mm walls, an elliptical tube 29.982 x 49.876 with 2.000 mm walls, and
            // both were issued as VERIFIED profiles. A rectangle's support width has exactly TWO
            // maxima per half turn whatever its corner radius and however it is rolled; a
            // hexagon has three, an ellipse one. The count is a property of the SHAPE — not of
            // the polyline density, which is why it names a smooth oval honestly instead of
            // calling it a "63-sided polygon".
            int overFullTurn = CountWidthPeaks(outerWidths);
            int perHalfTurn = Math.Max(1, overFullTurn / 2);
            if (overFullTurn % 2 != 0 || perHalfTurn != 2)
            {
                reason = Refuse(
                    "the section is not a rectangular tube: " +
                    (overFullTurn % 2 != 0
                        ? $"its support width has {overFullTurn} maxima over a full turn, which is " +
                          "not even centrally symmetric"
                        : $"its support width has {perHalfTurn} maximum(s) per half turn, and a " +
                          "plain or rounded rectangle has exactly 2") +
                    $" - {SectionOutlineName(perHalfTurn)} - measured extents {d1:F3} x {d2:F3} mm; " +
                    "only round-pipe and rectangular-tube sections are supported, so no verified " +
                    "profile is issued");
                refusal = ContourRefusal.NotRectangular;
                return false;
            }

            // Each wall is measured against its OWN loop's minimum bin on that direction, so a
            // bore cannot be paired with the other axis (which reads 6.4 and 0.0 on 60x40).
            family = FamilyRect;
            wall1 = 0.5 * (d1 - innerWidths[i1]);
            wall2 = 0.5 * (d2 - innerWidths[j1]);
        }

        if (!double.IsFinite(d1) || !double.IsFinite(d2) || !(d1 > 0) || !(d2 > 0))
        {
            reason = Refuse(
                $"the section extents are not positive finite lengths ({Fmt(d1)} x {Fmt(d2)} mm)");
            return false;
        }

        if (!double.IsFinite(wall1) || !double.IsFinite(wall2) || !(wall1 > 0) || !(wall2 > 0))
        {
            reason = Refuse(
                $"{family} wall is not positive (wall {Fmt(wall1)}/{Fmt(wall2)} mm for " +
                $"{Fmt(d1, "F3")} x {Fmt(d2, "F3")} mm) - the bore does not fit inside the section");
            return false;
        }

        double thinnest = Math.Min(d1, d2);
        if (wall1 * 2 >= thinnest || wall2 * 2 >= thinnest)
        {
            reason = Refuse(
                $"wall {Fmt(Math.Max(wall1, wall2))} mm is not thinner than half the smallest " +
                $"section extent {Fmt(thinnest, "F3")} mm");
            return false;
        }

        if (bodyFaceCount < 0)
        {
            reason = Refuse(
                $"the body face count is negative ({bodyFaceCount}) - not a measurement");
            return false;
        }

        section = new ParametricSection(
            family,
            d1,
            d2,
            wall1,
            wall2,
            a,
            bodyFaceCount,
            axisExtentMm)
        {
            OuterWidthsMm = outerWidths,
            InnerWidthsMm = innerWidths,
        };
        refusal = ContourRefusal.None;
        return true;
    }

    // ------------------------------------------------------------------ pure helpers

    /// <summary>
    /// Support-width maxima over a FULL turn: 2 for a curved section (an ellipse, an obround), 4
    /// for a rectangle (sharp or rounded, any roll — two per half turn), 6 for a hexagon, 8 for an
    /// octagon. Prominence-filtered, so numerical ripple on a smooth profile is not counted as a
    /// corner; an ODD count means the section is not centrally symmetric at all, which no tube is.
    /// </summary>
    private static int CountWidthPeaks(double[] widths)
    {
        int samples = widths.Length;
        if (samples < 8) return 0;

        var peaks = new List<int>();
        for (int i = 0; i < samples; i++)
        {
            int before = (i - 1 + samples) % samples, after = (i + 1) % samples;
            // >= on one side and > on the other keeps exactly one sample of a flat plateau.
            if (widths[i] >= widths[before] && widths[i] > widths[after]) peaks.Add(i);
        }

        int kept = 0;
        foreach (int peak in peaks)
        {
            // Walk both ways to the neighbouring minima; the LOWER dip is the peak's prominence
            // floor, so a shoulder that never descends is not a corner.
            double leftMini = widths[peak], rightMini = widths[peak];
            for (int step = 1; step < samples / 2; step++)
            {
                double value = widths[(peak - step + samples) % samples];
                if (value > leftMini) break;
                leftMini = value;
            }

            for (int step = 1; step < samples / 2; step++)
            {
                double value = widths[(peak + step) % samples];
                if (value > rightMini) break;
                rightMini = value;
            }

            if (widths[peak] - Math.Max(leftMini, rightMini) >= PeakProminenceMm) kept++;
        }

        return kept;
    }

    /// <summary>What a section whose support width peaks <paramref name="perHalfTurn"/> times most
    /// likely IS, in the words a machinist uses — so the refusal names the shape instead of only
    /// rejecting it.</summary>
    private static string SectionOutlineName(int perHalfTurn) => perHalfTurn switch
    {
        1 => "a curved (elliptical/oval) outline, not a four-sided one",
        3 => "a hexagonal (three-fold) outline",
        4 => "an octagonal (four-fold) outline",
        5 => "a ten-fold polygonal outline",
        6 => "a twelve-fold polygonal outline",
        _ => $"a {2 * perHalfTurn}-fold polygonal outline",
    };

    /// <summary>
    /// A unit axis with <c>DetectAxis</c>'s canonical sign (X-dominant, then +Y, then +Z), so the
    /// same part read twice reports the same axis. False with a reason for a zero or non-finite
    /// vector.
    /// </summary>
    private static bool TryUnitAxis(
        (double X, double Y, double Z) axis, out (double X, double Y, double Z) unit, out string? why)
    {
        unit = default;
        why = null;

        if (!double.IsFinite(axis.X) || !double.IsFinite(axis.Y) || !double.IsFinite(axis.Z))
        {
            why = $"the axis is not finite ({{{Fmt(axis.X)}, {Fmt(axis.Y)}, {Fmt(axis.Z)}}})";
            return false;
        }

        double length = Math.Sqrt(axis.X * axis.X + axis.Y * axis.Y + axis.Z * axis.Z);
        if (!(length > 1e-12))
        {
            why = $"the axis has no direction (length {Fmt(length, "E2")})";
            return false;
        }

        double x = axis.X / length, y = axis.Y / length, z = axis.Z / length;
        const double eps = 1e-9;
        bool flip = x < -eps || (Math.Abs(x) <= eps && (y < -eps || (Math.Abs(y) <= eps && z < 0)));
        unit = flip ? (-x, -y, -z) : (x, y, z);
        return true;
    }

    /// <summary>Lowest index holding the minimum value (deterministic, no sorting).</summary>
    private static int ArgMin(double[] values)
    {
        int best = 0;
        for (int i = 1; i < values.Length; i++)
        {
            if (values[i] < values[best]) best = i;
        }

        return best;
    }

    /// <summary>
    /// The minimum-width bin whose direction is perpendicular to bin <paramref name="index"/>
    /// (the section theta basis is <c>theta = i*2pi/samples</c>, so a bin's angle is its index).
    /// Mirrors <c>SolidMeasurement.ClassifySection</c>'s perpendicular search.
    /// </summary>
    private static int PerpendicularMinimum(double[] widths, int index)
    {
        int samples = widths.Length;
        int best = index;
        double bestWidth = double.PositiveInfinity;
        for (int j = 0; j < samples; j++)
        {
            double dot = Math.Cos((j - index) * 2 * Math.PI / samples);
            if (Math.Abs(dot) > PerpendicularCos) continue;
            if (widths[j] < bestWidth)
            {
                bestWidth = widths[j];
                best = j;
            }
        }

        // A symmetric section always has a perpendicular bin; if none exists, the global minimum
        // is the honest fallback rather than a fabricated axis.
        return double.IsFinite(bestWidth) ? best : ArgMin(widths);
    }

    /// <summary>Prefixes a reason with the vocabulary the caller screens on. A message that Phase
    /// B's arithmetic already labelled <c>section contour:</c> keeps its detail without the
    /// doubled prefix.</summary>
    private static string Refuse(string? why)
    {
        const string innerPrefix = "section contour: ";
        string text = string.IsNullOrWhiteSpace(why) ? "the section could not be read" : why!;
        if (text.StartsWith(innerPrefix, StringComparison.Ordinal))
        {
            text = text[innerPrefix.Length..];
        }

        return "contour: " + text;
    }

    private static string Axis3((double X, double Y, double Z) v) =>
        $"({Fmt(v.X, "F5")},{Fmt(v.Y, "F5")},{Fmt(v.Z, "F5")})";

    private static string Fmt(double value, string format = "G6") =>
        value.ToString(format, CultureInfo.InvariantCulture);
}
