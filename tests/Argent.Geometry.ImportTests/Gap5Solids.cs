using OcctSharp;

namespace Argent.Geometry.ImportTests;

/// <summary>
/// SYNTHETIC solids for the Gap-5 shape tests — built in the test process from analytic sketch
/// primitives (segments, circles, ellipses) extruded/revolved, plus boolean cuts for the welded
/// and drilled cases. Nothing is read from <c>TestFiles/</c>: these are shapes the project has
/// never seen, which is the point — the question is whether the classifiers make a SAFE decision
/// on them, and a committed customer file cannot ask that question.
/// <para>Every nominal below is the number the test asserts, not a value read back from a
/// constant, so a change to a tolerance or a family rule cannot move both sides at once.</para>
/// </summary>
internal static class Gap5Solids
{
    private const double FaceTolerance = 1e-7;

    /// <summary>D32x2 pipe: the OD and wall every tube case in this file is measured against.</summary>
    public const double PipeOuterDiameterMm = 32.0;
    public const double PipeWallMm = 2.0;

    // ------------------------------------------------------------------ construction kit

    private static SketchPoint2d P(double x, double y) => new(x, y);

    private static SketchCurveChain2d Polygon(IReadOnlyList<SketchPoint2d> points)
    {
        var curves = new List<SketchCurve2d>(points.Count);
        for (int i = 0; i < points.Count; i++)
        {
            curves.Add(SketchCurve2d.Segment(points[i], points[(i + 1) % points.Count]));
        }

        return SketchCurveChain2d.Create(curves, requireClosed: true, tolerance: FaceTolerance);
    }

    private static SketchCurveChain2d Circle(double cx, double cy, double radius) =>
        SketchCurveChain2d.Create(new[] { SketchCurve2d.Circle(P(cx, cy), radius) },
                                  requireClosed: true, tolerance: FaceTolerance);

    private static SketchCurveChain2d Ellipse(double cx, double cy, double major, double minor) =>
        SketchCurveChain2d.Create(new[] { SketchCurve2d.Ellipse(P(cx, cy), major, minor) },
                                  requireClosed: true, tolerance: FaceTolerance);

    /// <summary>Regular polygon, first vertex at angle 0.</summary>
    private static SketchCurveChain2d RegularPolygon(int sides, double circumradius)
    {
        var points = new List<SketchPoint2d>(sides);
        for (int i = 0; i < sides; i++)
        {
            double angle = i * 2 * Math.PI / sides;
            points.Add(P(circumradius * Math.Cos(angle), circumradius * Math.Sin(angle)));
        }

        return Polygon(points);
    }

    private static Shape Extrude(
        SketchCurveChain2d outer, IReadOnlyList<SketchCurveChain2d>? holes, double length) =>
        SketchProfile2d.Create(outer, holes, FaceTolerance).Extrude(SketchPlane.XY, length);

    /// <summary>A 3D planar face extruded along a direction: the boolean tool for an inclined cut.</summary>
    private static Shape Prism(IReadOnlyList<GpPoint> polygon, GpVec direction)
    {
        Shape wire = ShapeFactory.CreatePolygonWire(polygon, close: true);
        Shape face = ShapeFactory.CreatePlanarFace(wire);
        return face.Extrude(direction);
    }

    // ------------------------------------------------------------------ the shapes

    /// <summary>
    /// Regular hexagon tube: 45 mm ACROSS CORNERS (circumradius 22.5, across flats 38.971), 3 mm
    /// wall, 200 mm long. A well-defined section the domain has no profile for.
    /// </summary>
    public static Shape HexagonTube()
    {
        const double acrossCorners = 45.0, wall = 3.0, length = 200.0;
        return Extrude(RegularPolygon(6, acrossCorners / 2),
                       new[] { RegularPolygon(6, acrossCorners / 2 - wall) },
                       length);
    }

    /// <summary>Elliptical tube: 50 x 30 mm outside, 2 mm wall, 200 mm long.</summary>
    public static Shape OvalTube()
    {
        const double length = 200.0;
        return Extrude(Ellipse(0, 0, 25, 15), new[] { Ellipse(0, 0, 23, 13) }, length);
    }

    /// <summary>Open section: C-channel 100 x 50 x 10, 300 mm long. A closed OUTLINE with NO bore.</summary>
    public static Shape Channel()
    {
        const double length = 300.0;
        var points = new List<SketchPoint2d>
        {
            P(0, 0), P(100, 0), P(100, 10), P(10, 10),
            P(10, 40), P(100, 40), P(100, 50), P(0, 50),
        };
        return Extrude(Polygon(points), null, length);
    }

    /// <summary>Multi-cavity extrusion: 80 x 40 outside, two r12 bores, 300 mm long.</summary>
    public static Shape TwoBore()
    {
        const double length = 300.0;
        var points = new List<SketchPoint2d> { P(-40, -20), P(40, -20), P(40, 20), P(-40, 20) };
        return Extrude(Polygon(points), new[] { Circle(-20, 0, 12), Circle(20, 0, 12) }, length);
    }

    /// <summary>
    /// 40 x 40 x 4 square tube, 200 mm long, with ONE end bevelled 30 degrees: a wedge is cut from
    /// the top end, so that end face is inclined by 40*tan(30) = 23.094 mm across the width.
    /// </summary>
    public static Shape BevelledSquareTube()
    {
        const double side = 40.0, wall = 4.0, length = 200.0, bevelDegrees = 30.0;
        double drop = side * Math.Tan(bevelDegrees * Math.PI / 180.0);

        var outer = new List<SketchPoint2d>
        {
            P(-side / 2, -side / 2), P(side / 2, -side / 2), P(side / 2, side / 2), P(-side / 2, side / 2),
        };
        var inner = new List<SketchPoint2d>
        {
            P(-side / 2 + wall, -side / 2 + wall), P(side / 2 - wall, -side / 2 + wall),
            P(side / 2 - wall, side / 2 - wall), P(-side / 2 + wall, side / 2 - wall),
        };
        using Shape tube = Extrude(Polygon(outer), new[] { Polygon(inner) }, length);

        var wedge = new List<GpPoint>
        {
            new(-side, -side / 2, length),
            new(-side, side / 2, length),
            new(-side, side / 2, length - drop),
        };
        using Shape tool = Prism(wedge, GpVec.Create(2 * side, 0, 0));
        return tube.Cut(tool);
    }

    /// <summary>
    /// D32 x 2 tube bent 90 degrees on a 100 mm centre-line radius: a real elbow, revolved from an
    /// annular profile. Not prismatic in any direction.
    /// </summary>
    public static Shape BentTube()
    {
        const double od = 32.0, wall = 2.0, bendRadius = 100.0;
        SketchProfile2d profile = SketchProfile2d.Create(
            Circle(bendRadius, 0, od / 2), new[] { Circle(bendRadius, 0, od / 2 - wall) }, FaceTolerance);
        return profile.Revolve(SketchPlane.XY, P(0, 0), SketchDirection2d.Create(0, 1), Math.PI / 2);
    }

    /// <summary>D32 tube with a 0.5 mm wall, 200 mm long.</summary>
    public static Shape ThinWallPipe()
    {
        const double od = PipeOuterDiameterMm, wall = 0.5, length = 200.0;
        return Extrude(Circle(0, 0, od / 2), new[] { Circle(0, 0, od / 2 - wall) }, length);
    }

    /// <summary>Solid round bar at the same OD: a round section with NO bore.</summary>
    public static Shape SolidBar()
    {
        const double od = PipeOuterDiameterMm, length = 200.0;
        return Extrude(Circle(0, 0, od / 2), null, length);
    }

    /// <summary>
    /// D32 solid bar, 200 mm long, with a 6 x 6 mm KEYWAY over its first 90 mm (z = 0..90, cut
    /// into one side). Deliberately asymmetric, so the three stations the recogniser cuts disagree:
    /// mid-span (z=100) reads a full round CONVEX outline (<c>NoBore</c>), the 40 % station (z=80)
    /// reads a circle with a notch — CONCAVE, hence <c>OpenSection</c> — and the 60 % station
    /// (z=120) reads convex again.
    /// <para>This is the real geometry behind the rule's close call: a bar with a machined feature
    /// that ends before mid-span must NOT be refused as a plain solid bar. A keyway rather than a
    /// flat is deliberate — a flat chord leaves a CONVEX section (a disc segment) that no station
    /// could tell from a plain bar.</para>
    /// </summary>
    public static Shape KeywayBar()
    {
        const double od = PipeOuterDiameterMm, length = 200.0, width = 6.0, depth = 6.0, keywayEnd = 90.0;
        double floor = od / 2 - depth;

        var section = new List<GpPoint>
        {
            new(-width / 2, floor, -1.0),
            new(-width / 2, floor, keywayEnd + 1.0),
            new(-width / 2, od, keywayEnd + 1.0),
            new(-width / 2, od, -1.0),
        };

        using Shape bar = Extrude(Circle(0, 0, od / 2), null, length);
        using Shape cutter = Prism(section, GpVec.Create(width, 0, 0));
        return bar.Cut(cutter);
    }

    /// <summary>
    /// D32 x 2 pipe, 300 mm long, with a D12 hole drilled through BOTH walls exactly at mid-span:
    /// a real laser-cut feature that removes the bore exactly where the section cut is taken.
    /// </summary>
    public static Shape SideHolePipe()
    {
        const double od = PipeOuterDiameterMm, wall = PipeWallMm, length = 300.0, holeRadius = 6.0;

        using Shape tube = Extrude(Circle(0, 0, od / 2), new[] { Circle(0, 0, od / 2 - wall) }, length);
        using Shape drill = ShapeFactory.CreateCylinder(holeRadius, 4 * od);
        using GpTrsf layAlongX = GpTrsf.Create(0, 0, 0, 0, 1, 0, Math.PI / 2);
        using Shape rotated = drill.Transformed(layAlongX);
        using GpTrsf raiseToMidSpan = GpTrsf.Create(0, 0, length / 2);
        using Shape placed = rotated.Transformed(raiseToMidSpan);
        return tube.Cut(placed);
    }

    /// <summary>
    /// A solid bar whose section is an 80 x 50 rectangle with one shallow V notch cut into its top
    /// face, extruded along its full length: at EVERY station the outline has exactly ONE reflex run
    /// (the notch apex), so it passes the one-mouth screen and reaches the SIDE-OCCUPANCY rule.
    /// <para><b>The shape is chosen to be refused by the bare-mouth clause, not before it.</b> Measured
    /// side occupancies: three sides full (both flanks and the bottom) and the notched top side covered
    /// 0.2500 — not full, and above <c>OccupancyBareFraction</c>, so there is no mouth between two legs
    /// at all. That is a notch in a face, which is neither a channel (3 full + a BARE mouth) nor an
    /// angle (2 ADJACENT full), and the classifier must refuse it in the occupancy arm.</para>
    /// <para>This is the SOLID form of the silhouette <c>OpenProfileRecognitionTests</c> cites as
    /// measuring 0.2500, so the same number pins both the pure classifier and the export path.</para>
    /// </summary>
    public static Shape VNotchedBar()
    {
        const double width = 80.0, height = 50.0, length = 200.0;
        const double notchRight = 60.0, apexX = 20.0, apexY = 25.0;

        var points = new List<SketchPoint2d>
        {
            P(0, 0), P(width, 0), P(width, height),
            P(notchRight, height), P(apexX, apexY), P(0, height),
        };
        return Extrude(Polygon(points), null, length);
    }

    /// <summary>
    /// A solid square bar with a SLOT cut along its FULL length, into one face: the section is a
    /// concave rectangle-with-a-notch at EVERY station, so a mid-length cut cannot dodge it.
    /// <para><b>Why this shape and not <see cref="KeywayBar"/>.</b> The keyway ends at 90 mm of a
    /// 200 mm bar, so the mid-span cut is a plain circle and the exporter refuses it on CONVEXITY —
    /// never reaching the side-occupancy rule. This bar is slotted end to end, so the section reaches
    /// a concave outline at the mid-length cut.</para>
    /// <para><b>Note:</b> this one is refused EARLIER than <see cref="VNotchedBar"/> — its slot is open
    /// at the top face, so the outline has TWO reflex runs and the one-mouth screen refuses it. Both are
    /// honest refusals; only <see cref="VNotchedBar"/> exercises the occupancy rule.</para>
    /// </summary>
    public static Shape SlottedBar()
    {
        const double side = 40.0, length = 200.0, slotWidth = 8.0, slotDepth = 12.0;

        var points = new List<SketchPoint2d>
        {
            P(0, 0), P(side, 0), P(side, side), P((side + slotWidth) / 2, side),
            P((side + slotWidth) / 2, side - slotDepth), P((side - slotWidth) / 2, side - slotDepth),
            P((side - slotWidth) / 2, side), P(0, side),
        };
        return Extrude(Polygon(points), null, length);
    }

    /// <summary>
    /// 40 x 40 x 4 square tube, 200 mm long, with square ends and a D8 through-hole drilled
    /// across the tube at z = 30 mm (well inside the outer 25% band [0, 50]). The end itself
    /// is completely square and undamaged, while the clean span from z = 0 stops at the hole.
    /// </summary>
    public static Shape SquareTubeWithEndZoneHole()
    {
        const double side = 40.0, wall = 4.0, length = 200.0, holeRadius = 4.0, holeZ = 30.0;
        var outer = new List<SketchPoint2d>
        {
            P(-side / 2, -side / 2), P(side / 2, -side / 2), P(side / 2, side / 2), P(-side / 2, side / 2),
        };
        var inner = new List<SketchPoint2d>
        {
            P(-side / 2 + wall, -side / 2 + wall), P(side / 2 - wall, -side / 2 + wall),
            P(side / 2 - wall, side / 2 - wall), P(-side / 2 + wall, side / 2 - wall),
        };
        using Shape tube = Extrude(Polygon(outer), new[] { Polygon(inner) }, length);
        using Shape drill = ShapeFactory.CreateCylinder(holeRadius, 4 * side);
        using GpTrsf layAlongX = GpTrsf.Create(0, 0, 0, 0, 1, 0, Math.PI / 2);
        using Shape rotated = drill.Transformed(layAlongX);
        using GpTrsf translate = GpTrsf.Create(-2 * side, 0, holeZ);
        using Shape placed = rotated.Transformed(translate);
        return tube.Cut(placed);
    }

    /// <summary>
    /// 40 x 40 x 4 square tube, 200 mm long, with a 15 mm step notched out of the +Y half at
    /// the z = 200 end. The stepped end has two parallel planar faces separated by 15 mm along
    /// the axis and MUST classify as complex rather than square.
    /// </summary>
    public static Shape SteppedEndSquareTube()
    {
        const double side = 40.0, wall = 4.0, length = 200.0, stepDepth = 15.0;
        var outer = new List<SketchPoint2d>
        {
            P(-side / 2, -side / 2), P(side / 2, -side / 2), P(side / 2, side / 2), P(-side / 2, side / 2),
        };
        var inner = new List<SketchPoint2d>
        {
            P(-side / 2 + wall, -side / 2 + wall), P(side / 2 - wall, -side / 2 + wall),
            P(side / 2 - wall, side / 2 - wall), P(-side / 2 + wall, side / 2 - wall),
        };
        using Shape tube = Extrude(Polygon(outer), new[] { Polygon(inner) }, length);
        var notch = new List<GpPoint>
        {
            new(-side, 0, length - stepDepth),
            new(-side, side, length - stepDepth),
            new(-side, side, length + 2.0),
            new(-side, 0, length + 2.0),
        };
        using Shape tool = Prism(notch, GpVec.Create(2 * side, 0, 0));
        return tube.Cut(tool);
    }
}
