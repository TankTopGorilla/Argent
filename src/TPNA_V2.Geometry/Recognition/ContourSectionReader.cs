using System.Collections.Immutable;
using System.Globalization;
using OcctSharp;
using TPNA_V2.Domain;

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

    /// <summary>
    /// Open C-channel family (UNP), in the vocabulary the open-profile measurement uses. A channel has
    /// a web and two flanges and one mouth; <see cref="FamilyRect"/> is deliberately NOT reused, because
    /// a rectangular tube is closed and a channel is not.
    /// </summary>
    public const string FamilyChannel = "Channel";

    /// <summary>
    /// Equal-leg angle family (L profile). The legs are measured, never assumed: a classified angle
    /// reports BOTH leg thicknesses, so an unequal-leg angle shows up as an angle with two different
    /// measured legs rather than being silently called "equal".
    /// </summary>
    public const string FamilyAngle = "Angle";

    /// <summary>
    /// Open I-beam / H-beam family (IPE, HEA, HEB, HEM, INP): two symmetric opposite flanges joined
    /// by a single centered web, presenting two open mouths. <c>HeightMm</c> is overall depth H
    /// (between outer flange faces) and <c>WidthMm</c> is flange width B (which may exceed H on
    /// wide-flange profiles such as HE100A).
    /// </summary>
    public const string FamilyIBeam = "IBeam";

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

    /// <summary>
    /// Fraction of a side of the outline's own minimum-area rectangle that must be COVERED by the
    /// outline for that side to count as a full face of the section. A flat face is covered exactly
    /// (measured 1.0000 on all three full sides of the C80x8 channel and two of the L110x110x9 angle),
    /// so anything below this is either a rounded-off face or not a face at all. This is a fraction of
    /// a side, not a length: it can never smuggle a dimension into the classification.
    /// </summary>
    private const double OccupancyFullFraction = 0.98;

    /// <summary>
    /// Fraction of a side that must be BARE for it to count as an open mouth. The channel's mouth is
    /// covered only by its two 1.823 mm flange toes: measured 0.0595 of the side, 1.6x under this gate.
    /// An angle's two free sides measure 0.0341. A side merely pitted by a hole or a notch stays well
    /// above this, which is what keeps a notched or drilled profile out of the channel arm.
    /// </summary>
    private const double OccupancyBareFraction = 0.10;

    /// <summary>
    /// Distance (mm) within which an outline vertex counts as lying ON a side of the minimum-area
    /// rectangle. This is the product's own 0.05 mm dimension quantum applied to a membership question:
    /// the extruded profile's flat faces land on the side exactly (measured worst deviation 0.0 mm at
    /// 1E-15), so this absorbs tessellation round-off and nothing else.
    /// </summary>
    private const double SideOnLineToleranceMm = 0.05;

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
                // PHASE 2: a supported open profile is MEASURED here, so the reason a machinist reads
                // says what the part is and how big it is, instead of "not supported yet". An
                // unsupported concave shape gets its refusal unchanged — including the numbers of the
                // frame it was judged in, so the verdict is checkable.
                bool open = TryClassifyOpen(contour, out OpenSectionMeasurement? openMeasurement, out string? openWhy);
                reason = open
                    ? Refuse(DescribeOpen(openMeasurement!))
                    : Refuse(
                        "1 loop and no bore, and that single outline is CONCAVE (it turns back on " +
                        "itself): an OPEN profile - a channel, an angle - not a closed tube. A tube " +
                        "needs an inner loop to measure a wall, and an open profile has no closed bore " +
                        "to measure. " + (openWhy is null
                            ? "open sections are not supported yet, so no verified profile is issued"
                            : Unprefixed(openWhy)));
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

    /// <summary>
    /// One line naming a MEASURED open profile and its dimensions, for the refusal a machinist reads.
    /// A refusal has to say what the part IS, and for a supported profile the honest answer is the
    /// measurement — including the fact that the flange is drafted when it is.
    /// </summary>
    private static string DescribeOpen(OpenSectionMeasurement open)
    {
        string dimensions = open.Family switch
        {
            FamilyChannel =>
                $"{Fmt(open.HeightMm, "F3")} x {Fmt(open.WidthMm, "F3")} mm " +
                $"web {Fmt(open.WebThicknessMm, "F3")} mm, flange {Fmt(open.FlangeThicknessMm, "F3")} mm " +
                $"at mid-depth, clear mouth {Fmt(open.ClearSpanMm, "F3")} mm " +
                $"(clear between legs at mid-depth {Fmt(open.ClearSpanAtMidDepthMm, "F3")} mm)",
            FamilyIBeam =>
                $"{Fmt(open.HeightMm, "F3")} x {Fmt(open.WidthMm, "F3")} mm (depth x flange width) " +
                $"web {Fmt(open.WebThicknessMm, "F3")} mm, flange {Fmt(open.FlangeThicknessMm, "F3")} mm " +
                $"at mid-wing, clear between flanges {Fmt(open.ClearSpanMm, "F3")} mm",
            _ =>
                $"{Fmt(open.HeightMm, "F3")} x {Fmt(open.WidthMm, "F3")} mm " +
                $"legs {Fmt(open.FlangeThicknessMm, "F3")} mm, inner flat {Fmt(open.ClearSpanMm, "F3")} mm",
        };

        string taper = open.TaperDeg >= 0.05
            ? $" The leg faces are DRAFTED {Fmt(open.TaperDeg, "F3")} deg (measured), so the flange is not " +
              "constant-thickness; the value above is its mid-depth thickness."
            : string.Empty;

        return
            $"OPEN profile, MEASURED: {open.Family} {dimensions}. {open.WebSide}. " +
            $"This is a supported open section, but the domain model cannot hold an open section yet, so no " +
            $"verified profile is issued by this path — the measurement is evidence, not a definition.{taper} " +
            $"Measured from the outline alone: {open.Evidence}";
    }

    // ------------------------------------------------------------------ TryClassifyOpen

    /// <summary>
    /// Tries to classify a single-loop CONCAVE contour as a SUPPORTED OPEN PROFILE (a channel or an
    /// equal-leg angle) and MEASURE it. Returns false with a reason for every open shape this phase
    /// does not support — refusing by default is what stops a fabricated profile reaching a saw.
    ///
    /// <para><b>What it is for.</b> An open section has no bore, so <see cref="TryClassify"/> can only
    /// say "1 loop, CONCAVE" and refuse. That refusal is correct but useless: the C80x8 channel is the
    /// most common profile in the fixture set and it is refused in ~1 s. This method converts the same
    /// loop into geometry a nester can use. <b>The fast terminal refusal is not weakened</b>: a caller
    /// that only gets <c>false</c> keeps today's behaviour exactly, and anything this method does not
    /// recognise still refuses.</para>
    ///
    /// <para><b>Why no dimension is consulted.</b> The C80x8 channel's bounding box is 80 x 45, and
    /// <c>80 - 45 = 35</c> is as consistent with an 80-wide web as with a 45-wide one, so no bbox, ratio
    /// or candidate dimension can settle which side is the web. The shape can: the classifier measures
    /// <b>which of the four sides of the outline's own minimum-area rectangle the outline lies on</b>,
    /// and reads the ANSWER's topology (3 full + 1 bare = channel; 2 adjacent full + 2 bare = angle).
    /// The web is then the full side opposite the bare one — a statement about occupancy, not size.
    /// </para>
    ///
    /// <para><b>Why the classification is pose-invariant, on purpose.</b> Phase 1 measured
    /// <c>rot90(L110x110x9) == mirror(L110x110x9)</c>: the outline of an equal-leg angle is 4-fold
    /// symmetric, so handedness is not defined by this geometry. The classifier therefore makes no
    /// handedness claim and reports the same family and the same measured numbers for every rigid pose.
    /// D2 ("mirror is a different part") is untouched — it is decided by the contour identity, which
    /// compares the outline itself, never by this family classification.</para>
    /// </summary>
    /// <param name="contour">A normalised contour. Only the single-loop case is inspected.</param>
    /// <param name="measurement">The measurement when the profile is supported, else null.</param>
    /// <param name="reason">Why it refused, naming the shape it actually is when it can.</param>
    public static bool TryClassifyOpen(
        SectionContour contour,
        out OpenSectionMeasurement? measurement,
        out string? reason)
    {
        measurement = null;
        reason = null;

        if (contour is null)
        {
            reason = Refuse("the contour is null");
            return false;
        }

        ImmutableArray<ContourLoop> loops = contour.Loops;
        int loopCount = loops.IsDefault ? 0 : loops.Length;
        if (loopCount != 1)
        {
            // Deliberately NOT the refusal of interest here: a tube (2 loops) or a multi-cavity
            // section (> 2) is not an open profile at all, and the caller owns those verdicts.
            reason = Refuse(
                $"{loopCount} loop(s): an open profile is ONE closed outline with no bore, so this is " +
                "not an open profile");
            return false;
        }

        ContourLoop only = loops[0];
        if (only is null)
        {
            reason = Refuse("loop 0 is null");
            return false;
        }

        bool convex;
        try
        {
            convex = SectionContourMath.IsConvex(only);
        }
        catch (ArgumentException ex)
        {
            reason = Refuse(ex.Message);
            return false;
        }

        if (convex)
        {
            reason = Refuse(
                "1 loop, and that single outline is CONVEX: a solid bar, not an open profile (an open " +
                "profile turns back on itself at its mouth)");
            return false;
        }

        try
        {
            return TryMeasureOpen(only, out measurement, out reason);
        }
        catch (ArgumentException ex)
        {
            // Same contract as TryClassify: a geometry verdict is a return value, never an exception.
            measurement = null;
            reason = Refuse(ex.Message);
            return false;
        }
    }

    /// <summary>The measurement itself. Pure; every quantity is taken from the loop's own frame.</summary>
    private static bool TryMeasureOpen(
        ContourLoop loop,
        out OpenSectionMeasurement? measurement,
        out string? reason)
    {
        measurement = null;

        int mouths = CountReflexRuns(loop);
        if (mouths == 0)
        {
            reason = Refuse(
                "0 reflex run(s) in the outline: an open profile has 1 or 2 mouths, so this " +
                "is a closed outline, not an open profile");
            return false;
        }

        if (mouths > 2)
        {
            reason = Refuse(
                $"{mouths} reflex run(s) in the outline: an open profile has 1 or 2 mouths, so this " +
                $"is a {mouths}-mouth silhouette, not a channel, angle or I-beam");
            return false;
        }

        if (!TryMinAreaFrame(loop, out OpenFrame frame))
        {
            reason = Refuse("the outline's minimum-area frame could not be established");
            return false;
        }

        // The two sides at constant SHORT coordinate run ALONG the long axis: these are the web and mouth.
        double occAp = SideOccupancy(frame, +1, runsAlongLongAxis: true);
        double occAm = SideOccupancy(frame, -1, runsAlongLongAxis: true);
        // The two sides at constant LONG coordinate run ALONG the short axis: these are the flange faces.
        double occBp = SideOccupancy(frame, +1, runsAlongLongAxis: false);
        double occBm = SideOccupancy(frame, -1, runsAlongLongAxis: false);

        bool fullAp = occAp >= OccupancyFullFraction, fullAm = occAm >= OccupancyFullFraction;
        bool fullBp = occBp >= OccupancyFullFraction, fullBm = occBm >= OccupancyFullFraction;
        bool bareAp = occAp <= OccupancyBareFraction, bareAm = occAm <= OccupancyBareFraction;
        bool bareBp = occBp <= OccupancyBareFraction, bareBm = occBm <= OccupancyBareFraction;
        int full = (fullAp ? 1 : 0) + (fullAm ? 1 : 0) + (fullBp ? 1 : 0) + (fullBm ? 1 : 0);

        // POSE-INVARIANT by construction. A rigid rotation only swaps opposite sides with each other, so
        // an ordered four-tuple is not a property of the shape - but the sorted multiset of the four
        // occupancies is. That multiset is exactly what the classification keys on, so the evidence a
        // reader checks is the evidence the classifier used.
        double[] occupancies = { occAp, occAm, occBp, occBm };
        Array.Sort(occupancies);
        string occupancy = "sideOccupancy[desc " +
            string.Join(" ", occupancies.Reverse().Select(o => Fmt(o, "F4"))) + "]";

        if (mouths == 2)
        {
            return TryMeasureIBeam(
                frame,
                occAp, occAm, occBp, occBm,
                full, fullAp, fullAm, fullBp, fullBm,
                occupancy,
                out measurement,
                out reason);
        }

        // ---- CHANNEL: three sides full, and exactly one of the two LONG sides is the BARE mouth ------
        // The mouth side is named by (fullAp ^ fullAm): exactly one long side is full, so the OTHER long
        // side is the mouth. It must be BARE, not merely "not full". A 10 mm slot punched into a flange
        // face covers a quarter of that side (measured 0.2500 on a V-notch with ONE reflex run) and
        // passed this arm before the bare clause existed: three full sides and a "mouth", yet there is no
        // mouth between two legs at all - its own clearAtMidDepth measures 0.000. A notch in a face is
        // not an open mouth, so the same OccupancyBareFraction that names the mouth elsewhere is required
        // here. No new epsilon and no dimension is consulted: this is still a statement about which of
        // the four sides of the outline's own rectangle the outline LIES ON.
        if (full == 3 && (fullAp ^ fullAm) && (bareAp || bareAm) && fullBp && fullBm)
        {
            int webSign = fullAp ? +1 : -1;   // the web is the full long side; the mouth is the bare one

            // The web is a side that RUNS ALONG the long axis; the flanges run along the short one.
            double web = AdjacentThickness(frame, webSign, runsAlongLongAxis: true);
            double flangeAtPlus = AdjacentThickness(frame, +1, runsAlongLongAxis: false);
            double flangeAtMinus = AdjacentThickness(frame, -1, runsAlongLongAxis: false);
            double clearAtMidDepth = BetweenLegsAtMidDepth(frame);

            if (!double.IsFinite(web) || web <= 0 ||
                !double.IsFinite(flangeAtPlus) || flangeAtPlus <= 0 ||
                !double.IsFinite(flangeAtMinus) || flangeAtMinus <= 0 ||
                !double.IsFinite(clearAtMidDepth))
            {
                reason = Refuse(
                    "the outline reads as a channel but a member has no measurable thickness " +
                    $"({occupancy}, web={Fmt(web)}, flanges={Fmt(flangeAtPlus)}/{Fmt(flangeAtMinus)}) - " +
                    "no dimensions are issued rather than a fabricated one");
                return false;
            }

            double flange = 0.5 * (flangeAtPlus + flangeAtMinus);
            double taperDeg = MeasureFlangeTaperDeg(frame);
            double clearSpan = LargestBareGap(frame, -webSign, runsAlongLongAxis: true);

            measurement = new OpenSectionMeasurement(
                FamilyChannel,
                // Height = the LONG extent (the mouth width), width = the SHORT one (flange projection).
                HeightMm: frame.LongLengthMm,
                WidthMm: frame.ShortLengthMm,
                WebThicknessMm: web,
                FlangeThicknessMm: flange,
                TaperDeg: taperDeg,
                ClearSpanMm: clearSpan,
                ClearSpanAtMidDepthMm: clearAtMidDepth,
                WebSide: "web: the full side opposite the mouth",
                Evidence: $"{occupancy} flange+={Fmt(flangeAtPlus)} flange-={Fmt(flangeAtMinus)} " +
                          $"taperDeg={Fmt(taperDeg, "F3")} mouth=short{(webSign > 0 ? "+" : "-")}")
            {
                // PHASE 4: the frame rotation and the four occupancies travel with the measurement.
                // The order is [short+, short-, long+, long-] - the same numbers the Evidence string
                // above prints, so the rule a consumer applies and the evidence a machinist reads
                // cannot drift apart.
                LongAxisU = frame.LongAxisU,
                LongAxisV = frame.LongAxisV,
                SideOccupancy = ImmutableArray.Create(occAp, occAm, occBp, occBm),
            };
            reason = null;
            return true;
        }

        // ---- ANGLE: two ADJACENT sides full, the opposite two bare --------------------------------
        bool adjacent = (fullAp && fullBp) || (fullAp && fullBm) || (fullAm && fullBp) || (fullAm && fullBm);
        if (full == 2 && adjacent && (bareAp || bareAm) && (bareBp || bareBm))
        {
            // Each leg's thickness is measured adjacent to whichever of ITS OWN faces is full.
            double legLong = AdjacentThickness(frame, fullAp ? +1 : -1, runsAlongLongAxis: true);
            double legShort = AdjacentThickness(frame, fullBp ? +1 : -1, runsAlongLongAxis: false);

            if (!double.IsFinite(legLong) || legLong <= 0 || !double.IsFinite(legShort) || legShort <= 0)
            {
                reason = Refuse(
                    "the outline reads as an angle but a leg has no measurable thickness " +
                    $"({occupancy}, legs={Fmt(legLong)}/{Fmt(legShort)}) - no dimensions are issued " +
                    "rather than a fabricated one");
                return false;
            }

            measurement = new OpenSectionMeasurement(
                FamilyAngle,
                HeightMm: frame.LongLengthMm,
                WidthMm: frame.ShortLengthMm,
                // An angle has NO web. NaN, deliberately: a consumer must not read a 0 as "measured zero".
                WebThicknessMm: double.NaN,
                // The MEAN of the two measured legs. An unequal-leg angle therefore reports a mean that
                // sits between two real legs, which the evidence names individually — see the record's doc.
                FlangeThicknessMm: 0.5 * (legLong + legShort),
                TaperDeg: 0.0,
                // An angle has no mouth between two legs, so its clear run is the INNER flat of a leg:
                // that leg's length minus its own thickness. For L110x110x9 the measurement gives
                // 110.000 - 9.000 = 101.000, the flat the shop actually clamps against.
                ClearSpanMm: frame.LongLengthMm - Math.Min(legLong, legShort),
                ClearSpanAtMidDepthMm: double.NaN,
                WebSide: "n/a: an angle has no web",
                Evidence: $"{occupancy} legLong={Fmt(legLong)} legShort={Fmt(legShort)}")
            {
                // PHASE 4: the same carry as the channel arm - the frame's rotation plus the four
                // occupancies. An angle has no web, so its facing datum is the leg whose outer face
                // is full on the side that runs along the long axis.
                LongAxisU = frame.LongAxisU,
                LongAxisV = frame.LongAxisV,
                SideOccupancy = ImmutableArray.Create(occAp, occAm, occBp, occBm),
            };
            reason = null;
            return true;
        }

        reason = Refuse(
            $"{full} full side(s) of the outline's own rectangle (adjacent={adjacent}; {occupancy}): not a " +
            "channel or angle. A channel has three full sides and one bare mouth; an angle has two " +
            "adjacent full sides and two bare ones. No verified profile is issued for this shape");
        return false;
    }

    /// <summary>
    /// Classifies and measures a 2-mouth concave contour as an I-beam / H-beam (IPE, HEA, HEB, HEM,
    /// INP). Supports both narrow-flange profiles (<c>DepthMm &gt; WidthMm</c>, e.g. IPE) and
    /// wide-flange profiles (<c>WidthMm &gt;= DepthMm</c>, e.g. HE100A where H=96, B=100).
    /// </summary>
    private static bool TryMeasureIBeam(
        OpenFrame frame,
        double occAp, double occAm, double occBp, double occBm,
        int full, bool fullAp, bool fullAm, bool fullBp, bool fullBm,
        string occupancy,
        out OpenSectionMeasurement? measurement,
        out string? reason)
    {
        measurement = null;

        bool flangesAlongLong = fullAp && fullAm && !fullBp && !fullBm;
        bool flangesAlongShort = fullBp && fullBm && !fullAp && !fullAm;
        if (full != 2 || !(flangesAlongLong ^ flangesAlongShort))
        {
            reason = Refuse(
                $"{full} full side(s) on a 2-mouth outline ({occupancy}): not a channel or angle, " +
                "and not an I-beam (an I-beam has exactly two opposite full flange sides and two open mouth sides)");
            return false;
        }

        // Depth H = distance between outer flange faces; Width B = flange width.
        // Wide-flange H-beams (e.g. HE100A: H=96, B=100) have WidthMm > DepthMm, so we never
        // assume depth is the longer axis.
        double flangeWidthMm = flangesAlongLong ? frame.LongLengthMm : frame.ShortLengthMm;
        double depthMm = flangesAlongLong ? frame.ShortLengthMm : frame.LongLengthMm;
        double halfB = 0.5 * flangeWidthMm;
        double halfH = 0.5 * depthMm;
        double mouthOccPlus = flangesAlongLong ? occBp : occAp;
        double mouthOccMinus = flangesAlongLong ? occBm : occAm;

        // ---- 1. Single centered web joining the two flanges -----------------------------------
        // Sweep across the flange-span axis at mid-depth and corroborate slightly above/below
        // mid-depth so a slanted/Z web or a split/boxed section is rejected.
        bool sweepAlongFlangeAxis = !flangesAlongLong;
        List<(double A, double B)> webMid = Sweep(frame, sweepAlongShortAxis: sweepAlongFlangeAxis, stationOverride: 0.0);
        if (webMid.Count != 1)
        {
            reason = Refuse(
                $"2-mouth outline has {webMid.Count} material interval(s) at mid-depth ({occupancy}): " +
                "not a channel or angle, and not an I-beam (expected a single centered web)");
            return false;
        }

        double web = webMid[0].B - webMid[0].A;
        double webCenter = 0.5 * (webMid[0].A + webMid[0].B);
        if (!double.IsFinite(web) || web <= 0 || web >= 0.5 * flangeWidthMm)
        {
            reason = Refuse(
                $"2-mouth outline web thickness {Fmt(web)} mm is unusable for flange width {Fmt(flangeWidthMm)} mm " +
                $"({occupancy}): not a channel or angle, and not an I-beam");
            return false;
        }

        double maxWebOffset = Math.Max(0.5, 0.05 * flangeWidthMm);
        if (Math.Abs(webCenter) > maxWebOffset)
        {
            reason = Refuse(
                $"2-mouth outline web is off-center by {Fmt(Math.Abs(webCenter))} mm (limit {Fmt(maxWebOffset)} mm; " +
                $"{occupancy}): not a channel or angle, and not an I-beam");
            return false;
        }

        double webCheckDepth = 0.15 * halfH;
        List<(double A, double B)> webUpper = Sweep(frame, sweepAlongShortAxis: sweepAlongFlangeAxis, stationOverride: +webCheckDepth);
        List<(double A, double B)> webLower = Sweep(frame, sweepAlongShortAxis: sweepAlongFlangeAxis, stationOverride: -webCheckDepth);
        if (webUpper.Count != 1 || webLower.Count != 1)
        {
            reason = Refuse(
                $"2-mouth outline does not carry a continuous centered web across mid-depth ({occupancy}): " +
                "not a channel or angle, and not an I-beam");
            return false;
        }

        double webUpperCenter = 0.5 * (webUpper[0].A + webUpper[0].B);
        double webLowerCenter = 0.5 * (webLower[0].A + webLower[0].B);
        if (Math.Abs(webUpperCenter - webCenter) > maxWebOffset ||
            Math.Abs(webLowerCenter - webCenter) > maxWebOffset)
        {
            reason = Refuse(
                $"2-mouth outline web tilts off-center (centers {Fmt(webLowerCenter)}/{Fmt(webCenter)}/{Fmt(webUpperCenter)} mm; " +
                $"{occupancy}): not a channel or angle, and not an I-beam");
            return false;
        }

        // ---- 2. Both symmetric flanges probed on the flange wings (clear of web + root fillets) --
        // Probing at flangeCoord = 0 hits the central web (reading full depth H); probing at ±wingPos
        // sits cleanly on each flange overhang past the root fillets and inside any toe chamfers.
        double wingPos = Math.Clamp(0.60 * halfB, 0.5 * (halfB + 0.5 * web), 0.75 * halfB);
        bool sweepAlongDepthAxis = flangesAlongLong;
        List<(double A, double B)> plusWing = Sweep(frame, sweepAlongShortAxis: sweepAlongDepthAxis, stationOverride: +wingPos);
        List<(double A, double B)> minusWing = Sweep(frame, sweepAlongShortAxis: sweepAlongDepthAxis, stationOverride: -wingPos);

        if (plusWing.Count != 2 || minusWing.Count != 2)
        {
            reason = Refuse(
                $"2-mouth outline does not present two facing flanges on both wings at +/-{Fmt(wingPos)} mm " +
                $"(intervals {plusWing.Count}/{minusWing.Count}; {occupancy}): not a channel or angle, and not an I-beam");
            return false;
        }

        if (Math.Abs(plusWing[0].A + halfH) > SideOnLineToleranceMm ||
            Math.Abs(plusWing[1].B - halfH) > SideOnLineToleranceMm ||
            Math.Abs(minusWing[0].A + halfH) > SideOnLineToleranceMm ||
            Math.Abs(minusWing[1].B - halfH) > SideOnLineToleranceMm)
        {
            reason = Refuse(
                $"2-mouth outline flange wings do not sit on the opposite outer faces ({occupancy}): " +
                "not a channel or angle, and not an I-beam");
            return false;
        }

        double fBotPlus = plusWing[0].B - plusWing[0].A;
        double fTopPlus = plusWing[1].B - plusWing[1].A;
        double fBotMinus = minusWing[0].B - minusWing[0].A;
        double fTopMinus = minusWing[1].B - minusWing[1].A;
        double flange = 0.25 * (fBotPlus + fTopPlus + fBotMinus + fTopMinus);
        double minFlange = Math.Min(Math.Min(fBotPlus, fTopPlus), Math.Min(fBotMinus, fTopMinus));
        double maxFlange = Math.Max(Math.Max(fBotPlus, fTopPlus), Math.Max(fBotMinus, fTopMinus));

        if (!double.IsFinite(flange) || minFlange <= 0 || 2.0 * flange >= depthMm)
        {
            reason = Refuse(
                $"2-mouth outline flange thickness is unusable (wings {Fmt(fBotPlus)}/{Fmt(fTopPlus)}/{Fmt(fBotMinus)}/{Fmt(fTopMinus)} mm " +
                $"on depth {Fmt(depthMm)} mm; {occupancy}): not a channel or angle, and not an I-beam");
            return false;
        }

        double maxFlangeSpread = Math.Max(0.25, 0.15 * flange);
        if (maxFlange - minFlange > maxFlangeSpread)
        {
            reason = Refuse(
                $"2-mouth outline flanges are asymmetric ({Fmt(minFlange)}..{Fmt(maxFlange)} mm, spread > {Fmt(maxFlangeSpread)} mm; " +
                $"{occupancy}): not a channel or angle, and not an I-beam");
            return false;
        }

        // ---- 3. Mouth occupancy gate ----------------------------------------------------------
        // On a parallel-flange I-beam the two flange outer edges cover (2 * flange / depthMm) of each
        // mouth side (e.g. 16 / 96 = 0.1667 on HE100A), so compare against (2 * tf / H) + bare margin,
        // capped at OpenProfileFacingRule.IBeamMouthMaxFraction so every accepted profile is orientable.
        double maxMouthOcc = Math.Min(
            OpenProfileFacingRule.IBeamMouthMaxFraction,
            (2.0 * flange / depthMm) + OccupancyBareFraction);
        if (mouthOccPlus > maxMouthOcc || mouthOccMinus > maxMouthOcc)
        {
            reason = Refuse(
                $"2-mouth outline mouth occupancies ({Fmt(mouthOccPlus, "F4")}/{Fmt(mouthOccMinus, "F4")}) " +
                $"exceed I-beam gate {Fmt(maxMouthOcc, "F4")} ({occupancy}): not a channel or angle, and not an I-beam");
            return false;
        }

        double taperDeg = MeasureIBeamFlangeTaperDeg(frame, flangesAlongLong, halfB, 0.5 * web);
        double clearPlus = LargestBareGap(frame, +1, runsAlongLongAxis: !flangesAlongLong);
        double clearMinus = LargestBareGap(frame, -1, runsAlongLongAxis: !flangesAlongLong);
        double clearSpan = Math.Min(clearPlus, clearMinus);
        double clearAtWing = 0.5 * ((plusWing[1].A - plusWing[0].B) + (minusWing[1].A - minusWing[0].B));

        if (!double.IsFinite(clearSpan) || clearSpan <= 0 || !double.IsFinite(clearAtWing) || clearAtWing <= 0)
        {
            reason = Refuse(
                $"2-mouth outline has no positive clear span between flanges ({Fmt(clearSpan)}/{Fmt(clearAtWing)} mm; " +
                $"{occupancy}): not a channel or angle, and not an I-beam");
            return false;
        }

        measurement = new OpenSectionMeasurement(
            FamilyIBeam,
            HeightMm: depthMm,
            WidthMm: flangeWidthMm,
            WebThicknessMm: web,
            FlangeThicknessMm: flange,
            TaperDeg: taperDeg,
            ClearSpanMm: clearSpan,
            ClearSpanAtMidDepthMm: clearAtWing,
            WebSide: "web: centered between two opposite flanges",
            Evidence: $"{occupancy} flange+={Fmt(0.5 * (fBotPlus + fTopPlus))} flange-={Fmt(0.5 * (fBotMinus + fTopMinus))} " +
                      $"web={Fmt(web)} taperDeg={Fmt(taperDeg, "F3")} flangesAlong={(flangesAlongLong ? "long" : "short")}")
        {
            LongAxisU = frame.LongAxisU,
            LongAxisV = frame.LongAxisV,
            SideOccupancy = ImmutableArray.Create(occAp, occAm, occBp, occBm),
        };
        reason = null;
        return true;
    }

    /// <summary>
    /// Draft angle (degrees) of an I-beam's inner flange faces, measured across the outer wing zone
    /// clear of root fillets and toe chamfers. Returns 0 for parallel flanges (IPE/HEA/HEB).
    /// </summary>
    private static double MeasureIBeamFlangeTaperDeg(
        OpenFrame frame, bool flangesAlongLong, double halfB, double halfWeb)
    {
        double lo = Math.Max(0.50 * halfB, halfWeb + 0.35 * (halfB - halfWeb));
        double hi = 0.85 * halfB;
        if (!(hi > lo + 1e-6)) return 0;

        const int steps = 24;
        var samples = new List<(double Dist, double Thickness)>(steps * 2);
        for (int s = 0; s <= steps; s++)
        {
            double dist = lo + (hi - lo) * s / steps;
            foreach (int sign in new[] { +1, -1 })
            {
                List<(double A, double B)> intervals =
                    Sweep(frame, sweepAlongShortAxis: flangesAlongLong, stationOverride: sign * dist);
                if (intervals.Count != 2) continue;
                double meanTf = 0.5 * ((intervals[0].B - intervals[0].A) + (intervals[1].B - intervals[1].A));
                samples.Add((dist, meanTf));
            }
        }

        if (samples.Count < 6) return 0;

        double meanD = samples.Average(t => t.Dist);
        double meanT = samples.Average(t => t.Thickness);
        double num = samples.Sum(t => (t.Dist - meanD) * (t.Thickness - meanT));
        double den = samples.Sum(t => (t.Dist - meanD) * (t.Dist - meanD));
        if (!(den > 1e-12)) return 0;

        double degrees = Math.Atan(Math.Abs(num / den)) * 180.0 / Math.PI;
        return degrees < 0.05 ? 0 : degrees;
    }

    /// <summary>
    /// Maximal cyclic runs of REFLEX vertices separated by strictly CONVEX vertices — the mouths
    /// (concave pockets) of the outline. Collinear straight-edge vertices (such as IGES 64-sample
    /// BSpline straight edges along an I-beam web) are ignored so STEP, IGES, and synthetic rings
    /// report the exact same mouth count. Reuses <see cref="SectionContourMath.ConvexityDepthToleranceMm"/>.
    /// </summary>
    private static int CountReflexRuns(ContourLoop loop)
    {
        (double U, double V)[] ring = loop.Points.Select(p => (p.U, p.V)).ToArray();
        int n = ring.Length;
        if (n < 4) return 0;

        int winding = SectionContourMath.SignedArea(loop) >= 0 ? 1 : -1;
        var turns = new List<int>(n);
        for (int i = 0; i < n; i++)
        {
            (double aU, double aV) = ring[(i - 1 + n) % n];
            (double bU, double bV) = ring[i];
            (double cU, double cV) = ring[(i + 1) % n];

            double cross = ((bU - aU) * (cV - bV) - (bV - aV) * (cU - bU)) * winding;
            double chordU = cU - aU, chordV = cV - aV;
            double chord = Math.Sqrt(chordU * chordU + chordV * chordV);
            if (!(chord > 0)) continue;
            double depth = cross / chord;
            if (depth < -SectionContourMath.ConvexityDepthToleranceMm)
                turns.Add(-1);
            else if (depth > SectionContourMath.ConvexityDepthToleranceMm)
                turns.Add(+1);
        }

        int m = turns.Count;
        if (m == 0) return 0;

        int firstConvex = turns.IndexOf(+1);
        if (firstConvex < 0) return 0;

        int count = 0, walked = 0;
        while (walked < m)
        {
            int index = (firstConvex + walked) % m;
            if (turns[index] != -1)
            {
                walked++;
                continue;
            }

            int length = 0;
            while (length < m && turns[(index + length) % m] == -1) length++;
            count++;
            walked += length;
        }

        return count;
    }

    /// <summary>
    /// One side's occupancy, in the outline's minimum-area frame, as a fraction of that side's OWN length:
    /// the arc length of the outline lying ON the side.
    /// <para><b>The axis that NAMES a side is not the axis it RUNS along.</b> A side that runs along the
    /// LONG axis sits at a constant SHORT coordinate, so its length is the long extent and its occupancy
    /// accumulates along the long axis. Getting this backwards reads every side as empty (measured: all
    /// four occupancies 0.0000, so a channel came out as "0 full sides"), which is why the two roles are
    /// named separately below instead of sharing one boolean.</para>
    /// </summary>
    private static double SideOccupancy(OpenFrame frame, int sign, bool runsAlongLongAxis)
    {
        double sideHalfExtent = runsAlongLongAxis ? frame.HalfLongMm : frame.HalfShortMm;
        double fixedLimit = sign * (runsAlongLongAxis ? frame.HalfShortMm : frame.HalfLongMm);
        double sideLength = 2 * sideHalfExtent;
        if (!(sideLength > 0)) return 0;

        double sum = 0;
        for (int i = 0; i < frame.Ring.Length; i++)
        {
            (double aLong, double aShort) = frame.Ring[i];
            (double bLong, double bShort) = frame.Ring[(i + 1) % frame.Ring.Length];

            double aFixed = runsAlongLongAxis ? aShort : aLong;
            double bFixed = runsAlongLongAxis ? bShort : bLong;
            if (Math.Abs(aFixed - fixedLimit) > SideOnLineToleranceMm ||
                Math.Abs(bFixed - fixedLimit) > SideOnLineToleranceMm)
            {
                continue;
            }

            double aAlong = runsAlongLongAxis ? aLong : aShort;
            double bAlong = runsAlongLongAxis ? bLong : bShort;
            sum += Math.Abs(bAlong - aAlong);
        }

        return sum / sideLength;
    }

    /// <summary>
    /// Thickness of the member adjacent to one side: at the MID-POINT of that side's own length, sweep
    /// perpendicular to it and take the material interval touching the side. NaN when nothing touches it.
    /// </summary>
    private static double AdjacentThickness(OpenFrame frame, int sign, bool runsAlongLongAxis)
    {
        double limit = sign * (runsAlongLongAxis ? frame.HalfShortMm : frame.HalfLongMm);
        (double A, double B)? hit = null;
        double best = double.PositiveInfinity;

        // Perpendicular to a side that runs along the LONG axis means a ray along the SHORT axis.
        foreach ((double A, double B) interval in Sweep(frame, sweepAlongShortAxis: runsAlongLongAxis))
        {
            double distance = Math.Min(Math.Abs(interval.A - limit), Math.Abs(interval.B - limit));
            if (distance < best)
            {
                best = distance;
                hit = interval;
            }
        }

        return hit is null ? double.NaN : Math.Abs(hit.Value.B - hit.Value.A);
    }

    /// <summary>Clear distance between the two legs at the section's mid-depth, along the LONG axis.</summary>
    private static double BetweenLegsAtMidDepth(OpenFrame frame)
    {
        List<(double A, double B)> intervals = Sweep(frame, sweepAlongShortAxis: false);
        return intervals.Count == 2 ? intervals[1].A - intervals[0].B : double.NaN;
    }

    /// <summary>
    /// The widest run of one side that carries NO material — the profile's clear opening. Measured with an
    /// exact-on-line test: these faces are flat, so their coordinates are exact doubles and a 1E-6 mm
    /// window is already 50 000x finer than the product's 0.05 mm dimension quantum.
    /// </summary>
    private static double LargestBareGap(OpenFrame frame, int sign, bool runsAlongLongAxis)
    {
        double sideHalfExtent = runsAlongLongAxis ? frame.HalfLongMm : frame.HalfShortMm;
        double limit = sign * (runsAlongLongAxis ? frame.HalfShortMm : frame.HalfLongMm);

        var spans = new List<(double Lo, double Hi)>();
        for (int i = 0; i < frame.Ring.Length; i++)
        {
            (double aLong, double aShort) = frame.Ring[i];
            (double bLong, double bShort) = frame.Ring[(i + 1) % frame.Ring.Length];
            double aFixed = runsAlongLongAxis ? aShort : aLong;
            double bFixed = runsAlongLongAxis ? bShort : bLong;
            if (Math.Abs(aFixed - limit) > 1e-6 || Math.Abs(bFixed - limit) > 1e-6) continue;

            double aAlong = runsAlongLongAxis ? aLong : aShort;
            double bAlong = runsAlongLongAxis ? bLong : bShort;
            spans.Add((Math.Min(aAlong, bAlong), Math.Max(aAlong, bAlong)));
        }

        if (spans.Count == 0) return 2 * sideHalfExtent;   // nothing on that side at all

        spans.Sort();
        double gap = spans[0].Lo + sideHalfExtent;             // from the low end to the first span
        for (int i = 1; i < spans.Count; i++) gap = Math.Max(gap, spans[i].Lo - spans[i - 1].Hi);
        gap = Math.Max(gap, sideHalfExtent - spans[^1].Hi);    // from the last span to the high end
        return gap;
    }

    /// <summary>
    /// The draft of the section's leg faces, in degrees, from a least-squares slope of the measured
    /// thickness over the inner half of the perpendicular extent. Zero for parallel faces (the angle).
    /// </summary>
    private static double MeasureFlangeTaperDeg(OpenFrame frame)
    {
        const int stations = 64;
        var samples = new List<(double Along, double Thickness)>();
        for (int s = 0; s <= stations; s++)
        {
            double at = -frame.HalfShortMm + 2 * frame.HalfShortMm * s / stations;
            // Fixed SHORT coordinate -> the intervals are LONG-axis material widths: the flange thickness.
            List<(double A, double B)> intervals = Sweep(frame, sweepAlongShortAxis: false, stationOverride: at);
            if (intervals.Count != 2) continue;
            samples.Add((at, 0.5 * ((intervals[0].B - intervals[0].A) + (intervals[1].B - intervals[1].A))));
        }

        var inner = samples.Where(t => Math.Abs(t.Along) <= 0.5 * frame.HalfShortMm).ToList();
        if (inner.Count < 3) return 0;

        double meanAt = inner.Average(t => t.Along);
        double meanThickness = inner.Average(t => t.Thickness);
        double numerator = inner.Sum(t => (t.Along - meanAt) * (t.Thickness - meanThickness));
        double denominator = inner.Sum(t => (t.Along - meanAt) * (t.Along - meanAt));
        if (!(denominator > 1e-12)) return 0;

        double slope = numerator / denominator;
        double degrees = Math.Atan(Math.Abs(slope)) * 180.0 / Math.PI;

        // A slope below the reader's own measurement noise is parallel faces, not a draft: 0.01 deg over a
        // 45 mm leg is 7.9E-03 mm of thickness change, under the 0.05 mm dimension quantum.
        return degrees < 0.05 ? 0 : degrees;
    }

    /// <summary>
    /// Material intervals along one axis of the outline's own frame, sampled at the middle of the other.
    /// </summary>
    /// <param name="sweepAlongShortAxis">True: the ray runs along the SHORT axis at long = 0, so the
    /// returned intervals are SHORT coordinates. False: it runs along the LONG axis at short = 0, so the
    /// intervals are LONG coordinates.</param>
    /// <param name="stationOverride">The coordinate the ray is cast at, instead of the middle.</param>
    private static List<(double A, double B)> Sweep(
        OpenFrame frame, bool sweepAlongShortAxis, double? stationOverride = null)
    {
        double at = stationOverride ?? 0.0;
        var crossings = new List<double>();
        for (int i = 0; i < frame.Ring.Length; i++)
        {
            (double aLong, double aShort) = frame.Ring[i];
            (double bLong, double bShort) = frame.Ring[(i + 1) % frame.Ring.Length];

            double aFixed, bFixed, aAlong, bAlong;
            if (sweepAlongShortAxis)
            {
                // A ray at a fixed LONG coordinate; it crosses the outline along the SHORT axis.
                aFixed = aLong; bFixed = bLong; aAlong = aShort; bAlong = bShort;
            }
            else
            {
                // A ray at a fixed SHORT coordinate; it crosses the outline along the LONG axis.
                aFixed = aShort; bFixed = bShort; aAlong = aLong; bAlong = bLong;
            }

            if ((aFixed > at) == (bFixed > at)) continue;
            double span = bFixed - aFixed;
            if (!(Math.Abs(span) > 1e-15)) continue;
            crossings.Add(aAlong + (bAlong - aAlong) * (at - aFixed) / span);
        }

        crossings.Sort();
        var intervals = new List<(double A, double B)>(crossings.Count / 2);
        for (int i = 0; i + 1 < crossings.Count; i += 2)
        {
            intervals.Add((crossings[i], crossings[i + 1]));
        }

        return intervals;
    }

    /// <summary>
    /// The outline's own axis-aligned frame: minimum-area enclosing rectangle of its convex hull, with the
    /// LONG axis first. Every measurement above is taken here, which is why the classification is invariant
    /// under any rigid pose of the section.
    /// </summary>
    private static bool TryMinAreaFrame(ContourLoop loop, out OpenFrame frame)
    {
        frame = default;

        var points = loop.Points;
        int n = points.Length;
        if (n < 3) return false;

        (double U, double V)[] ring = Hull(points);
        if (ring.Length < 3) return false;

        double bestArea = double.PositiveInfinity;
        double bestCx = 0, bestCy = 0, bestAx = 1, bestAy = 0, bestHalfX = 0, bestHalfY = 0;

        for (int i = 0; i < ring.Length; i++)
        {
            (double aU, double aV) = ring[i];
            (double bU, double bV) = ring[(i + 1) % ring.Length];
            double edgeU = bU - aU, edgeV = bV - aV;
            double length = Math.Sqrt(edgeU * edgeU + edgeV * edgeV);
            if (!(length > 0)) continue;

            double axisU = edgeU / length, axisV = edgeV / length;
            double perpU = -axisV, perpV = axisU;

            double minA = double.PositiveInfinity, maxA = double.NegativeInfinity;
            double minB = double.PositiveInfinity, maxB = double.NegativeInfinity;
            foreach ((double U, double V) p in ring)
            {
                double along = p.U * axisU + p.V * axisV;
                double across = p.U * perpU + p.V * perpV;
                if (along < minA) minA = along;
                if (along > maxA) maxA = along;
                if (across < minB) minB = across;
                if (across > maxB) maxB = across;
            }

            double area = (maxA - minA) * (maxB - minB);
            if (!(area < bestArea - 1e-9)) continue;

            bestArea = area;
            double centreA = 0.5 * (minA + maxA);
            double centreB = 0.5 * (minB + maxB);
            bestCx = centreA * axisU + centreB * perpU;
            bestCy = centreA * axisV + centreB * perpV;
            bestAx = axisU;
            bestAy = axisV;
            bestHalfX = 0.5 * (maxA - minA);
            bestHalfY = 0.5 * (maxB - minB);
        }

        if (!double.IsFinite(bestArea) || !(bestArea > 0)) return false;

        // Long axis first: swap so the first axis is the LONGER one. This is what makes "which side is the
        // web" a per-frame question and not an artefact of how the calipers happened to land.
        double longAxisU = bestAx, longAxisV = bestAy;
        double halfLong = bestHalfX, halfShort = bestHalfY;
        if (halfShort > halfLong)
        {
            longAxisU = -bestAy;
            longAxisV = bestAx;
            (halfLong, halfShort) = (halfShort, halfLong);
        }

        double shortAxisU = -longAxisV, shortAxisV = longAxisU;

        var ringInFrame = new (double Long, double Short)[n];
        for (int i = 0; i < n; i++)
        {
            double du = points[i].U - bestCx, dv = points[i].V - bestCy;
            ringInFrame[i] = (du * longAxisU + dv * longAxisV, du * shortAxisU + dv * shortAxisV);
        }

        // The frame's rotation travels WITH the frame: longAxisU/V is the long axis inside (u, v),
        // the one fact a consumer that orients the part needs and cannot re-derive from the numbers.
        frame = new OpenFrame(
            ringInFrame, halfLong, halfShort, 2 * halfLong, 2 * halfShort,
            LongAxisU: longAxisU, LongAxisV: longAxisV);
        return true;
    }

    /// <summary>Monotone-chain convex hull of the loop's points; orientation is irrelevant to the frame.</summary>
    private static (double U, double V)[] Hull(ImmutableArray<(double U, double V)> points)
    {
        var sorted = points.OrderBy(p => p.U).ThenBy(p => p.V).ToList();
        if (sorted.Count < 3) return sorted.ToArray();

        var lower = new List<(double U, double V)>();
        foreach ((double U, double V) p in sorted)
        {
            while (lower.Count >= 2 && HullTurn(lower[^2], lower[^1], p) <= 0) lower.RemoveAt(lower.Count - 1);
            lower.Add(p);
        }

        var upper = new List<(double U, double V)>();
        for (int i = sorted.Count - 1; i >= 0; i--)
        {
            (double U, double V) p = sorted[i];
            while (upper.Count >= 2 && HullTurn(upper[^2], upper[^1], p) <= 0) upper.RemoveAt(upper.Count - 1);
            upper.Add(p);
        }

        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        lower.AddRange(upper);
        return lower.ToArray();
    }

    private static double HullTurn(
        (double U, double V) o, (double U, double V) a, (double U, double V) b) =>
        (a.U - o.U) * (b.V - o.V) - (a.V - o.V) * (b.U - o.U);

    /// <summary>The outline expressed in its own minimum-area rectangle: long axis first.
    /// <para><b>The rotation is part of the frame.</b> <see cref="LongAxisU"/>/<see cref="LongAxisV"/> are
    /// the LONG axis as a unit vector in the section's (u, v) basis (the SHORT axis is
    /// <c>(−LongAxisV, LongAxisU)</c>). Before Phase 4 this rotation was computed, used to build
    /// <see cref="Ring"/>, and then dropped — so every downstream consumer saw the numbers in the frame
    /// but not where the frame pointed, which is exactly what orienting an open profile needs.</para>
    /// </summary>
    private readonly record struct OpenFrame(
        (double Long, double Short)[] Ring,
        double HalfLongMm,
        double HalfShortMm,
        double LongLengthMm,
        double ShortLengthMm,
        double LongAxisU,
        double LongAxisV);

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
    /// <summary>Strips a leading <c>contour: </c> so a reason composed from another reason never says it
    /// twice. <see cref="Refuse"/> adds exactly one prefix to whatever it is given.</summary>
    private static string Unprefixed(string text) =>
        text.StartsWith("contour: ", StringComparison.Ordinal) ? text["contour: ".Length..] : text;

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
