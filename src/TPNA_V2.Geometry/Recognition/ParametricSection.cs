using OcctSharp;

namespace TPNA_V2.Geometry.Recognition;

/// <summary>
/// A prismatic tube section read from FACE TOPOLOGY (cylinder radii on one axis line,
/// planar wall offsets, the body group's axial extent) - no ray casting, no
/// solid classifier, no surface properties.
/// <para><b>Why this exists.</b> The 360-ray classifier scan costs 5-13 s on a clean pipe
/// and never finishes on a coped one (a cope patch makes near-tangent rays cross many
/// surface flips, each bisected 40x), so a coped R16 pipe (P3) exhausted the whole worker
/// budget. The same part is fully described by its faces: 10 cylinder faces, one body axis
/// group (radii 16 and 14), extent 790.569 mm - measured in 0.27 ms (probe evidence
/// <c>scratch/param-probe/out-p3.txt</c>).</para>
/// <para><b>Trust.</b> This is a MEASUREMENT, not a guess: every value comes from a face's
/// analytic surface or from sampled boundary curves. It is deliberately narrow - it reports
/// only the families the domain model can represent (round pipe, square/rectangular tube)
/// and rejects everything else with the reason, so the caller falls back to the ray path.
/// </para>
/// </summary>
/// <param name="Family">"RoundPipe" | "Square" | "RectangularTube".</param>
/// <param name="D1Mm">Outer section extent along the first profile axis (OD for a round pipe).</param>
/// <param name="D2Mm">Outer section extent along the perpendicular profile axis (OD for a round pipe).</param>
/// <param name="Wall1Mm">Wall on the first profile axis (the same single wall for a round pipe).</param>
/// <param name="Wall2Mm">Wall on the second profile axis.</param>
/// <param name="Axis">Unit body axis, canonically signed (X-dominant) like <see cref="SolidMeasurement.DetectAxis"/>.</param>
/// <param name="BodyFaceCount">Faces that formed the body group (the prismatic lateral surface).</param>
/// <param name="AxisExtentMm">Axial extent of the body group (edge-sampled, not vertex-only).</param>
public sealed record ParametricSection(
    string Family,
    double D1Mm,
    double D2Mm,
    double Wall1Mm,
    double Wall2Mm,
    (double X, double Y, double Z) Axis,
    int BodyFaceCount,
    double AxisExtentMm)
{
    /// <summary>
    /// Analytic outer SUPPORT-WIDTH profile (360 samples, same section basis as
    /// <see cref="SolidMeasurement.ScanSection"/>) derived from the measured section, or
    /// empty when the caller did not ask for one.
    /// <para>These are NOT ray measurements: for a prismatic tube the section is fully
    /// determined by the measured faces, so the support radius along each sample direction
    /// is computed exactly (circle for a round pipe; rounded rectangle - corner radii are
    /// the coaxial cylinder radii - for a tube). They exist so the domain's contour
    /// evidence can be built without a classifier scan, and they stay comparable with a
    /// fallback part's ray profile because both are sampled in the same basis.</para>
    /// </summary>
    public double[] OuterWidthsMm { get; init; } = Array.Empty<double>();

    /// <summary>Analytic inner support-width profile (see <see cref="OuterWidthsMm"/>).</summary>
    public double[] InnerWidthsMm { get; init; } = Array.Empty<double>();
}

/// <summary>
/// Reads a prismatic tube section from face topology. Pure face/surface arithmetic - no
/// rays, no classifier. Surface identity comes from <c>GetFaceSurfaceSnapshot</c>, radius
/// from <c>InspectRadius</c> (faces only) and normals/points from <c>EvaluateFace</c>.
/// </summary>
public static class ParametricSectionReader
{
    /// <summary>Support-profile sample count - the ray path's resolution (ScanSection's
    /// 360 rays), so the two paths' contour evidence is comparable sample-for-sample.</summary>
    private const int ProfileRays = 360;

    /// <summary>Two cylinder axes denote the same direction family above this cosine
    /// (probe-verified: opposite signs are one family - the axis sign is arbitrary).</summary>
    private const double SameAxisCos = 0.9999;

    /// <summary>Two normals denote the same direction within this cosine (~1.15 degrees):
    /// exported planes are exact, so this only absorbs round-off.</summary>
    private const double SameDirectionCos = 0.9999;

    /// <summary>A plane counts as parallel/perpendicular to an axis within this cosine.</summary>
    private const double PerpendicularCos = 0.02;

    /// <summary>Radius/offset clustering width, mm. Faces of one surface are exact; this
    /// only merges float noise, and is far below the 0.05 mm product screen.</summary>
    private const double ClusterToleranceMm = 1e-3;

    /// <summary>Corner-radius classification tolerance, mm (a fillet arc is tangent to its
    /// two planes; anything further off is a different feature, not a corner round).</summary>
    private const double FilletToleranceMm = 0.05;

    /// <summary>The prismatic gate: the body face group must cover this fraction of the
    /// part's overall axial extent, else the part is not a tube of that section.</summary>
    private const double BodyCoverage = 0.95;

    /// <summary>Bounded edge sampling per face group (each edge contributes 17 points).
    /// Far above any tube fixture; keeps a pathological face set from dominating.</summary>
    private const int MaxEdgesPerGroup = 4096;

    /// <summary>Two coaxial radii must share one axis LINE (not merely a direction): an
    /// offset bore is a different feature, not a wall. mm.</summary>
    private const double CoaxialToleranceMm = 0.5;

    /// <summary>SQUARE vs RECT split - the same 0.5 mm rule <see cref="SolidMeasurement.ClassifySection"/> uses.</summary>
    private const double SquareSideDeltaMm = 0.5;

    /// <summary>One section carries ONE wall; the two axes' walls must agree within the
    /// product's fixed dimension screen (0.05 mm).</summary>
    private const double WallAgreementMm = 0.05;

    public static bool TryRead(Shape shape, out ParametricSection? section, out string? reason)
    {
        section = null;
        reason = null;

        List<FaceInfo> faces = Census(shape);
        if (faces.Count == 0)
        {
            reason = "parametric: the shape carries no faces";
            return false;
        }

        int cylinderFaces = faces.Count(f => f.Kind == FaceKind.Cylinder);
        int planeFaces = faces.Count(f => f.Kind == FaceKind.Plane);

        // Cylinder axis families, ranked by AXIAL EXTENT (never by area or radius: on the
        // coped P3 the cope patches' axes measured 450/650 mm while the body measured
        // 790.569 mm, and a cope patch's area is comparable to a body face's once it wraps).
        List<CylinderGroup> cylinderGroups = GroupCylinders(faces);
        foreach (CylinderGroup group in cylinderGroups)
            group.Extent = ExtentOf(group.Faces, group.Direction);
        CylinderGroup? largestCylinder = cylinderGroups
            .OrderByDescending(g => g.Extent)
            .FirstOrDefault();

        // Planar body: four planes per section axis (outer pair + inner pair), two
        // perpendicular normal directions. Corner fillets are cylinders and do not
        // disqualify a rectangular section.
        BodyCandidate? planeBody = TryPlaneBody(faces, out string? planeWhy);

        BodyCandidate? body;
        if (planeBody is not null &&
            planeBody.Extent >= (largestCylinder?.Extent ?? 0) - ClusterToleranceMm)
        {
            // A rectangular section bounded by planes is a rectangular tube even when its
            // corner fillets are cylinders that also run the full length.
            body = planeBody;
        }
        else if (largestCylinder is not null)
        {
            body = TryRoundBody(largestCylinder, out string? roundWhy);
            if (body is null)
            {
                if (planeBody is null)
                {
                    reason = "parametric: no prismatic tube body (" +
                             $"{faces.Count} faces = {cylinderFaces} cylinder / {planeFaces} plane; " +
                             $"{cylinderGroups.Count} cylinder axis group(s)); {roundWhy}" +
                             (planeWhy is null ? string.Empty : "; " + planeWhy);
                    return false;
                }

                body = planeBody;
            }
        }
        else if (planeBody is not null)
        {
            body = planeBody;
        }
        else
        {
            reason = "parametric: no prismatic tube body (" +
                     $"{faces.Count} faces = {cylinderFaces} cylinder / {planeFaces} plane; " +
                     $"{cylinderGroups.Count} cylinder axis group(s))" +
                     (planeWhy is null ? string.Empty : "; " + planeWhy);
            return false;
        }

        // Prismatic gate: the body faces must run (nearly) the whole part, else this is not
        // a prismatic tube of that section (an elbow, a saddle-cut boss, ...).
        (double tMin, double tMax) = SolidMeasurement.Stations(shape, (body.Axis.X, body.Axis.Y, body.Axis.Z));
        double overall = tMax - tMin;
        if (overall <= 0 || body.Extent < BodyCoverage * overall)
        {
            reason = "parametric: body face group covers " +
                     $"{(overall > 0 ? 100.0 * body.Extent / overall : 0):F1}% of the part's axial extent " +
                     $"({body.Extent:F3} of {overall:F3} mm) - not a prismatic tube";
            return false;
        }

        // Wall plausibility is a section rule, not a repair: the wall must be a real
        // thickness and thinner than half the section.
        double minOuter = Math.Min(body.D1Mm, body.D2Mm);
        if (!(body.Wall1Mm > 0) || !(body.Wall2Mm > 0))
        {
            reason = $"parametric: {body.Family} wall is not positive (wall {body.Wall1Mm:F3}/{body.Wall2Mm:F3} mm)";
            return false;
        }

        if (body.Wall1Mm * 2 >= minOuter || body.Wall2Mm * 2 >= minOuter)
        {
            reason = $"parametric: wall {Math.Max(body.Wall1Mm, body.Wall2Mm):F3} mm is not thinner than " +
                     $"half the smallest section extent {minOuter:F3} mm";
            return false;
        }

        (double[] outer, double[] inner) = BuildProfile(body);

        section = new ParametricSection(
            body.Family,
            body.D1Mm,
            body.D2Mm,
            body.Wall1Mm,
            body.Wall2Mm,
            (body.Axis.X, body.Axis.Y, body.Axis.Z),
            body.FaceCount,
            body.Extent)
        {
            OuterWidthsMm = outer,
            InnerWidthsMm = inner,
        };
        return true;
    }

    // ------------------------------------------------------------------ face census

    private enum FaceKind
    {
        Cylinder,
        Plane,
        Other,
    }

    private readonly record struct FaceInfo(
        Shape Face,
        FaceKind Kind,
        double Radius,
        Vec AxisDir,
        Vec AxisLoc,
        Vec Normal,
        double PlaneOffset);

    private readonly record struct Vec(double X, double Y, double Z)
    {
        public static Vec operator +(Vec a, Vec b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec operator *(Vec a, double k) => new(a.X * k, a.Y * k, a.Z * k);

        public static double Dot(Vec a, Vec b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static Vec Cross(Vec a, Vec b) =>
            new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

        public Vec Unit
        {
            get
            {
                double n = Length;
                return n > 1e-12 ? new Vec(X / n, Y / n, Z / n) : new Vec(0, 0, 0);
            }
        }
    }

    /// <summary>
    /// Radius of a cylindrical band measured as the perpendicular distance from an evaluated
    /// surface point to the fitted axis line. Averaged over three points so one bad evaluation
    /// cannot decide a wall thickness.
    /// </summary>
    private static double MeasureRadius(
        Shape face, FaceSurfaceSnapshot snap, Vec axis, Vec axisPoint)
    {
        if (axis.Length < 0.5) return double.NaN;

        double v = 0.5 * (snap.FirstVParameter + snap.LastVParameter);
        double span = snap.LastUParameter - snap.FirstUParameter;
        if (span < 1e-12) return double.NaN;

        double sum = 0;
        int n = 0;
        foreach (double fraction in new[] { 0.25, 0.5, 0.75 })
        {
            GpPoint p = face.EvaluateFace(snap.FirstUParameter + fraction * span, v).Point;
            var point = new Vec(p.X, p.Y, p.Z);
            Vec delta = point - axisPoint;
            Vec perpendicular = delta - axis * Vec.Dot(delta, axis);
            double r = perpendicular.Length;
            if (!double.IsFinite(r) || r <= 0) continue;
            sum += r;
            n++;
        }

        return n == 0 ? double.NaN : sum / n;
    }

    /// <summary>
    /// Classifies one face as a cylinder, a plane, or other from its GEOMETRY, not from the
    /// surface-type enum.
    ///
    /// <para><b>Why not the enum.</b> The same Ø32 pipe is <c>Cylinder</c>+<c>Plane</c> when read
    /// as STEP and <c>SurfaceOfRevolution</c>+<c>BSplineSurface</c> when read as IGES — identical
    /// geometry, identical normals (verified: both give n = (0,±1,0) on the bands and
    /// n = (0,−0.707,∓0.707) on the miters). Classifying on the enum therefore rejected every
    /// IGES tube from the parametric path and dropped it into the 360-ray scan at ~450 ms/ray
    /// (240 s for one Ø32 pipe, 3× the worker budget).</para>
    ///
    /// <para><b>The tests.</b> A cylindrical band has a constant radius under
    /// <c>InspectRadius</c> and a normal perpendicular to a fixed axis; a planar cut face has
    /// collinear-in-plane normals. Both are measured through the same public probes the STEP path
    /// already used, so a genuine plane and a genuine cylinder are still told apart by
    /// measurement rather than by name.</para>
    /// </summary>
    private static FaceKind ClassifySurface(
        Shape face, FaceSurfaceSnapshot snap,
        out double radius, out Vec cylinderAxis, out Vec cylinderAxisPoint,
        out Vec planeNormal, out double planeOffset)
    {
        radius = 0;
        cylinderAxis = default;
        cylinderAxisPoint = default;
        planeNormal = default;
        planeOffset = 0;

        // A true plane first: its enum is reliable in both formats, and the fit is cheap.
        if (snap.SurfaceType == SurfaceGeometryType.Plane)
        {
            (Vec point, Vec normal) = MidEvaluation(face, snap);
            planeNormal = Canonical(normal);
            planeOffset = Vec.Dot(planeNormal, point);
            return FaceKind.Plane;
        }

        // Cylinder by MEASUREMENT: two radial normals give a stable axis, and the RADIUS is the
        // perpendicular distance from an evaluated surface point to that axis line.
        // `InspectRadius` is NOT usable here: it casts to Geom_Circle, so it throws
        // InvalidCastException on an IGES SurfaceOfRevolution even though the geometry is a
        // perfect 16 mm cylinder.
        if (snap.SurfaceType == SurfaceGeometryType.Cylinder ||
            snap.SurfaceType == SurfaceGeometryType.SurfaceOfRevolution)
        {
            Vec direction = RadialAxis(face, snap);
            if (direction.Length >= 0.5)
            {
                Vec axisPoint = AxisPointFromFace(face, snap, direction);
                double measured = MeasureRadius(face, snap, direction, axisPoint);
                if (double.IsFinite(measured) && measured > 0)
                {
                    radius = measured;
                    cylinderAxis = direction;
                    cylinderAxisPoint = axisPoint;
                    return FaceKind.Cylinder;
                }
            }
        }

        // A BSpline/other surface that is FLAT is a plane in IGES clothing: fit it.
        if (TryFlatFit(face, snap, out Vec flatNormal, out double flatResidual, out double flatOffset)
            && flatResidual <= FlatPlaneResidualMm)
        {
            // Canonical() may FLIP the normal (dominant component negative), so the offset must be
            // recomputed for the flipped normal. Storing the pre-flip offset beside the post-flip
            // normal describes a completely different plane: on the IGES 40x40x4 fixtures that
            // produced section spans of 2036x4636 mm with 36 mm walls, because the mismatch let the
            // part's axial LENGTH leak into the section width. The plane through a point p is
            // n·x = n·p, so recompute from the flipped normal and the same point.
            planeNormal = Canonical(flatNormal);
            planeOffset = flatOffset;
            return FaceKind.Plane;
        }

        return FaceKind.Other;
    }

    /// <summary>Residual below which a fitted surface counts as planar (mm). IGES stores saw-cut
    /// planes as <c>BSplineSurface</c>; their fit residual is numerical noise, while a cope
    /// saddle is millimetres off (P3: 11.5 mm).</summary>
    internal const double FlatPlaneResidualMm = 0.05;

    /// <summary>
    /// Fits a plane to a face's evaluated grid and reports the worst deviation, so a surface that
    /// is flat in GEOMETRY can be treated as a plane regardless of its declared type.
    /// </summary>
    private static bool TryFlatFit(
        Shape face, FaceSurfaceSnapshot snap,
        out Vec normal, out double residual, out double offset)
    {
        normal = default;
        residual = double.MaxValue;
        offset = 0;

        double u0 = snap.FirstUParameter, u1 = snap.LastUParameter;
        double v0 = snap.FirstVParameter, v1 = snap.LastVParameter;
        if (!double.IsFinite(u0) || !double.IsFinite(u1) ||
            !double.IsFinite(v0) || !double.IsFinite(v1))
        {
            return false;
        }

        var points = new List<Vec>(16);
        var normals = new List<Vec>(16);
        for (int i = 0; i < 4; i++)
        {
            for (int j = 0; j < 4; j++)
            {
                SurfaceEvaluation e = face.EvaluateFace(
                    u0 + (u1 - u0) * i / 3.0, v0 + (v1 - v0) * j / 3.0);
                points.Add(new Vec(e.Point.X, e.Point.Y, e.Point.Z));
                normals.Add(new Vec(e.Normal.X, e.Normal.Y, e.Normal.Z).Unit);
            }
        }

        // Planar ⇔ every normal agrees (antiparallel allowed on a shell).
        Vec first = normals[0];
        if (first.Length < 0.5) return false;
        foreach (Vec n in normals)
        {
            if (n.Length < 0.5) return false;
            if (Math.Abs(Vec.Dot(first, n)) < 0.999) return false;
        }

        // Canonicalise HERE, before the offset is computed, so the returned (normal, offset) pair is
        // always self-consistent. Canonical() flips a normal whose dominant component is negative;
        // computing d from the pre-flip normal and then storing the flipped normal describes a
        // different plane entirely. That mismatch let the part's axial LENGTH leak into the section
        // span on the IGES 40x40x4 fixtures (2036x4636 mm with 36 mm walls instead of 40x40x4).
        normal = Canonical(first);
        double d = Vec.Dot(normal, points[0]);
        double worst = 0;
        foreach (Vec p in points)
        {
            worst = Math.Max(worst, Math.Abs(Vec.Dot(normal, p) - d));
        }

        residual = worst;
        offset = d;
        return true;
    }

    private static List<FaceInfo> Census(Shape shape)
    {
        var faces = new List<FaceInfo>();
        foreach (Shape face in shape.GetFaces())
        {
            try
            {
                FaceSurfaceSnapshot snap = face.GetFaceSurfaceSnapshot();
                FaceKind kind = ClassifySurface(face, snap, out double radius,
                                                out Vec cylinderAxis, out Vec cylinderAxisPoint,
                                                out Vec planeNormal, out double planeOffset);
                switch (kind)
                {
                    case FaceKind.Cylinder:
                        faces.Add(new FaceInfo(
                            face, FaceKind.Cylinder, radius, cylinderAxis, cylinderAxisPoint,
                            default, 0));
                        break;
                    case FaceKind.Plane:
                        faces.Add(new FaceInfo(
                            face, FaceKind.Plane, 0, default, default, planeNormal, planeOffset));
                        break;
                    default:
                        faces.Add(new FaceInfo(face, FaceKind.Other, 0, default, default, default, 0));
                        break;
                }
            }
            catch (Exception)
            {
                // Unsupported/exotic surface: it cannot be part of a tube wall, and evidence
                // gathering must never abort the whole measurement. Counted as Other.
                faces.Add(new FaceInfo(face, FaceKind.Other, 0, default, default, default, 0));
            }
        }

        return faces;
    }

    /// <summary>Point and unit normal at the middle of the face's own UV box.</summary>
    private static (Vec Point, Vec Normal) MidEvaluation(Shape face, FaceSurfaceSnapshot snap)
    {
        double u = 0.5 * (snap.FirstUParameter + snap.LastUParameter);
        double v = 0.5 * (snap.FirstVParameter + snap.LastVParameter);
        SurfaceEvaluation eval = face.EvaluateFace(u, v);
        // The POINT is a world coordinate in millimetres (plane offsets must be distances);
        // only the NORMAL is normalised. Unit-ing the point turned every offset into a dot
        // product with a direction vector (0.36 instead of 20.000), which broke the square
        // tube's planar-body detection and forced a 29 s ray fallback.
        return (new Vec(eval.Point.X, eval.Point.Y, eval.Point.Z),
                new Vec(eval.Normal.X, eval.Normal.Y, eval.Normal.Z).Unit);
    }

    /// <summary>
    /// A point on the cylinder's axis, without relying on the face's ORIENTATION.
    /// <para><c>p - r*n</c> is only on the axis when the surface normal points outward; on an
    /// inward-oriented band (a bore's far half, a reversed coping patch) it lands 2r away and
    /// the coaxiality test then rejects a perfectly good pipe - measured exactly that on P1
    /// (axis origins "32.000 mm apart" = 2 x r16). Three points on the face define its own
    /// circle, and the circle's centre is the axis crossing regardless of orientation.</para>
    /// </summary>
    private static Vec AxisPointFromFace(Shape face, FaceSurfaceSnapshot snap, Vec direction)
    {
        Vec b1 = OrthonormalOf(direction);
        Vec b2 = Vec.Cross(direction, b1);

        double v = 0.5 * (snap.FirstVParameter + snap.LastVParameter);
        double u0 = snap.FirstUParameter;
        double span = snap.LastUParameter - snap.FirstUParameter;
        if (span < 1e-12) return default;

        var projected = new (double X, double Y)[3];
        double[] fractions = { 0.1, 0.5, 0.9 };
        for (int i = 0; i < 3; i++)
        {
            GpPoint p = face.EvaluateFace(u0 + fractions[i] * span, v).Point;
            var point = new Vec(p.X, p.Y, p.Z);
            projected[i] = (Vec.Dot(point, b1), Vec.Dot(point, b2));
        }

        // Circumcentre of the three projected points: they lie on the cylinder's section circle.
        (double X, double Y) p1 = projected[0], p2 = projected[1], p3 = projected[2];
        double ax = p2.X - p1.X, ay = p2.Y - p1.Y;
        double bx = p3.X - p1.X, by = p3.Y - p1.Y;
        double det = 2 * (ax * by - ay * bx);
        if (Math.Abs(det) < 1e-12) return default;

        double a2 = ax * ax + ay * ay;
        double c2 = bx * bx + by * by;
        double cx = p1.X + (by * a2 - ay * c2) / det;
        double cy = p1.Y + (ax * c2 - bx * a2) / det;
        return b1 * cx + b2 * cy;
    }

    /// <summary>Deterministic orthonormal of a unit direction (same recipe as
    /// <see cref="SolidMeasurement.SectionBasis"/>).</summary>
    private static Vec OrthonormalOf(Vec a)
    {
        Vec tmp = Math.Abs(a.X) < 0.9 ? new Vec(1, 0, 0) : new Vec(0, 1, 0);
        return Vec.Cross(a, tmp).Unit;
    }

    /// <summary>
    /// Cylinder axis direction from two radial normals a quarter of the U range apart:
    /// <c>n(u1) x n(u2)</c>. Two normals separated by pi would cross to zero, so the sample
    /// points are deliberately at 25 % and 75 % of the face's own U range.
    /// </summary>
    private static Vec RadialAxis(Shape face, FaceSurfaceSnapshot snap)
    {
        double v = 0.5 * (snap.FirstVParameter + snap.LastVParameter);
        double span = snap.LastUParameter - snap.FirstUParameter;
        SurfaceEvaluation a = face.EvaluateFace(snap.FirstUParameter + 0.25 * span, v);
        SurfaceEvaluation b = face.EvaluateFace(snap.FirstUParameter + 0.75 * span, v);
        Vec n1 = new Vec(a.Normal.X, a.Normal.Y, a.Normal.Z).Unit;
        Vec n2 = new Vec(b.Normal.X, b.Normal.Y, b.Normal.Z).Unit;
        Vec axis = Vec.Cross(n1, n2).Unit;
        if (axis.Length < 0.5) return default;
        return Canonical(axis);
    }

    // ------------------------------------------------------------------ axis groups

    private sealed class CylinderGroup
    {
        public Vec Direction;
        public List<FaceInfo> Faces = new();
        public double Extent;
    }

    private static List<CylinderGroup> GroupCylinders(List<FaceInfo> faces)
    {
        var groups = new List<CylinderGroup>();
        foreach (FaceInfo face in faces)
        {
            if (face.Kind != FaceKind.Cylinder) continue;

            CylinderGroup? match = groups.FirstOrDefault(g =>
                Math.Abs(Vec.Dot(g.Direction, face.AxisDir)) >= SameAxisCos);
            if (match is null)
            {
                match = new CylinderGroup { Direction = Canonical(face.AxisDir) };
                groups.Add(match);
            }

            match.Faces.Add(face);
        }

        return groups;
    }

    /// <summary>Canonical sign of an axis/normal: +X-dominant, then +Y, then +Z - the same
    /// convention <see cref="SolidMeasurement.DetectAxis"/> canonicalises votes to, so the
    /// measured ends keep their existing left/right meaning.</summary>
    private static Vec Canonical(Vec v)
    {
        const double eps = 1e-9;
        bool flip = v.X < -eps || (Math.Abs(v.X) <= eps && (v.Y < -eps || (Math.Abs(v.Y) <= eps && v.Z < 0)));
        return flip ? new Vec(-v.X, -v.Y, -v.Z) : v;
    }

    // ------------------------------------------------------------------ body candidates

    private sealed class BodyCandidate
    {
        public string Family = string.Empty;
        public Vec Axis;
        public double D1Mm;
        public double D2Mm;
        public double Wall1Mm;
        public double Wall2Mm;
        public int FaceCount;
        public double Extent;
        public Vec SectionNormal = new(1, 0, 0);
        public double FilletOuterMm;
        public double FilletInnerMm;
    }

    /// <summary>
    /// Round pipe: within the largest-extent cylinder group, exactly TWO distinct radii with
    /// &gt;= 2 faces each (trap 1 - radii from OTHER axis groups are never considered, so a cope
    /// patch carrying the mating tube's OD cannot poison the wall), coaxial within
    /// <see cref="CoaxialToleranceMm"/>.
    /// </summary>
    private static BodyCandidate? TryRoundBody(CylinderGroup group, out string? why)
    {
        var radii = group.Faces
            .GroupBy(f => Math.Round(f.Radius / ClusterToleranceMm) * ClusterToleranceMm)
            .OrderByDescending(g => g.Key)
            .ToList();

        if (radii.Count != 2 || radii.Any(r => r.Count() < 2))
        {
            why = $"cylinder body group has {radii.Count} distinct radii " +
                  $"({string.Join(", ", radii.Select(r => $"{r.Key:F3}x{r.Count()}"))}) - " +
                  "a round pipe needs exactly two with >= 2 faces each";
            return null;
        }

        double outer = radii[0].Key;
        double inner = radii[1].Key;
        if (!(inner > 0) || !(outer > inner))
        {
            why = $"cylinder body radii {outer:F3}/{inner:F3} do not describe a wall";
            return null;
        }

        // Coaxiality: the two radii must share one axis LINE. A lateral offset between them
        // is a different feature (an offset bore), not a tube wall.
        Vec axis = group.Direction;
        Vec origin = group.Faces[0].AxisLoc;
        double offAxis = 0;
        foreach (FaceInfo face in group.Faces)
        {
            Vec d = face.AxisLoc - origin;
            Vec lateral = d - axis * Vec.Dot(d, axis);
            offAxis = Math.Max(offAxis, lateral.Length);
        }

        if (offAxis > CoaxialToleranceMm)
        {
            why = $"cylinder body radii are not coaxial (axis origins {offAxis:F3} mm apart)";
            return null;
        }

        why = null;
        return new BodyCandidate
        {
            Family = "RoundPipe",
            Axis = Canonical(axis),
            D1Mm = 2 * outer,
            D2Mm = 2 * outer,
            Wall1Mm = outer - inner,
            Wall2Mm = outer - inner,
            FaceCount = group.Faces.Count,
            Extent = group.Extent,
        };
    }

    /// <summary>
    /// Rectangular tube: two perpendicular planar normal directions, each carrying exactly
    /// four plane offsets (outer pair + inner pair). Any other plane normal perpendicular to
    /// the candidate axis means the section is not a plain rectangle (sigma/T-slot shapes
    /// have many).
    /// </summary>
    private static BodyCandidate? TryPlaneBody(List<FaceInfo> faces, out string? why)
    {
        why = null;
        List<FaceInfo> planes = faces.Where(f => f.Kind == FaceKind.Plane).ToList();
        if (planes.Count < 4)
        {
            why = $"planar body needs >= 4 planes (found {planes.Count})";
            return null;
        }

        var directions = new List<(Vec Dir, List<FaceInfo> Faces)>();
        foreach (FaceInfo plane in planes)
        {
            int index = directions.FindIndex(d => Math.Abs(Vec.Dot(d.Dir, plane.Normal)) >= SameDirectionCos);
            if (index < 0)
            {
                directions.Add((plane.Normal, new List<FaceInfo> { plane }));
            }
            else
            {
                directions[index].Faces.Add(plane);
            }
        }

        BodyCandidate? best = null;
        for (int i = 0; i < directions.Count; i++)
        {
            for (int j = i + 1; j < directions.Count; j++)
            {
                (Vec n1, List<FaceInfo> faces1) = directions[i];
                (Vec n2, List<FaceInfo> faces2) = directions[j];
                if (Math.Abs(Vec.Dot(n1, n2)) > PerpendicularCos) continue;
                if (faces1.Count < 2 || faces2.Count < 2) continue;

                if (!TryPlaneSection(faces1, out double min1, out double max1, out double wall1)) continue;
                if (!TryPlaneSection(faces2, out double min2, out double max2, out double wall2)) continue;

                Vec axis = Canonical(Vec.Cross(n1, n2));

                // Every plane perpendicular to this axis must belong to one of the two
                // section directions: a third one is a different section shape (sigma slots).
                bool foreign = planes.Any(p =>
                    Math.Abs(Vec.Dot(p.Normal, axis)) <= PerpendicularCos &&
                    Math.Abs(Vec.Dot(p.Normal, n1)) < SameDirectionCos &&
                    Math.Abs(Vec.Dot(p.Normal, n2)) < SameDirectionCos);
                if (foreign) continue;

                double span1 = max1 - min1;
                double span2 = max2 - min2;
                if (!(span1 > 0) || !(span2 > 0)) continue;

                // Profile-axis convention (matches ClassifySection): the FIRST axis is the
                // smaller support width (that path picks the minimum-width direction as d1).
                // Without it a parametric part and its ray-measured twin report the same
                // section with the two sides swapped - orientation, not geometry.
                if (span2 < span1)
                {
                    (n1, n2) = (n2, n1);
                    (span1, span2) = (span2, span1);
                    (wall1, wall2) = (wall2, wall1);
                }

                // Rank by the axis extent of the faces forming the pair (same trap 2 rule as
                // the cylinder groups: extent, never area).
                double extent = ExtentOf(faces1.Concat(faces2).ToList(), axis);
                var candidate = new BodyCandidate
                {
                    Family = Math.Abs(span1 - span2) <= SquareSideDeltaMm ? "Square" : "RectangularTube",
                    Axis = axis,
                    D1Mm = span1,
                    D2Mm = span2,
                    Wall1Mm = wall1,
                    Wall2Mm = wall2,
                    FaceCount = faces1.Count + faces2.Count,
                    Extent = extent,
                    SectionNormal = n1,
                };

                (candidate.FilletOuterMm, candidate.FilletInnerMm) =
                    CornerRadii(faces, axis, n1, n2, candidate);

                if (best is null || candidate.Extent > best.Extent) best = candidate;
            }
        }

        if (best is null)
        {
            string detail = string.Join("; ", directions.Select(d =>
                $"n=({d.Dir.X:F3},{d.Dir.Y:F3},{d.Dir.Z:F3}) faces={d.Faces.Count} " +
                $"offsets=[{string.Join(",", d.Faces.Select(f => f.PlaneOffset.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)))}]"));
            why = "planar body: no perpendicular normal pair with four offsets each " +
                  $"({directions.Count} plane normal direction(s): {detail})";
            return null;
        }

        if (Math.Abs(best.Wall1Mm - best.Wall2Mm) > WallAgreementMm)
        {
            why = $"planar body walls disagree ({best.Wall1Mm:F3} vs {best.Wall2Mm:F3} mm) - " +
                  "not a uniform tube wall";
            return null;
        }

        return best;
    }

    /// <summary>Four distinct plane offsets along one normal direction: the outer pair is
    /// the section, the middle pair the bore. False when the counts do not describe a tube
    /// wall (a solid bar's two offsets, a slot's many).</summary>
    private static bool TryPlaneSection(List<FaceInfo> faces, out double min, out double max, out double wall)
    {
        min = max = wall = 0;
        var offsets = new List<double>();
        foreach (FaceInfo face in faces)
            if (!offsets.Any(o => Math.Abs(o - face.PlaneOffset) <= ClusterToleranceMm))
                offsets.Add(face.PlaneOffset);

        if (offsets.Count != 4) return false;

        offsets.Sort();
        min = offsets[0];
        max = offsets[3];
        wall = ((offsets[3] - offsets[0]) - (offsets[2] - offsets[1])) / 2.0;
        return true;
    }

    /// <summary>Corner radii of a rectangular section, read from the cylinders coaxial with
    /// the body axis: an arc tangent to the OUTER planes is the outer corner radius, one
    /// tangent to the INNER planes the inner. Zero when the section has sharp corners.</summary>
    private static (double Outer, double Inner) CornerRadii(
        List<FaceInfo> faces, Vec axis, Vec n1, Vec n2, BodyCandidate body)
    {
        double half1 = body.D1Mm / 2;
        double half2 = body.D2Mm / 2;
        double wall = (body.Wall1Mm + body.Wall2Mm) / 2;

        // Section centre in offset space: the midpoint of each direction's outer pair.
        double mid1 = SectionMidpoint(faces, n1);
        double mid2 = SectionMidpoint(faces, n2);

        double outer = 0, inner = 0;
        foreach (FaceInfo face in faces)
        {
            if (face.Kind != FaceKind.Cylinder) continue;
            if (Math.Abs(Vec.Dot(face.AxisDir, axis)) < SameAxisCos) continue;

            double p1 = Math.Abs(Vec.Dot(face.AxisLoc, n1) - mid1);
            double p2 = Math.Abs(Vec.Dot(face.AxisLoc, n2) - mid2);
            double r = face.Radius;

            double d1 = half1 - (p1 + r);
            double d2 = half2 - (p2 + r);
            if (Math.Abs(d1) <= FilletToleranceMm && Math.Abs(d2) <= FilletToleranceMm)
            {
                outer = Math.Max(outer, r);
            }
            else if (wall > FilletToleranceMm &&
                     Math.Abs(d1 - wall) <= FilletToleranceMm &&
                     Math.Abs(d2 - wall) <= FilletToleranceMm)
            {
                inner = Math.Max(inner, r);
            }
        }

        return (outer, inner);
    }

    private static double SectionMidpoint(List<FaceInfo> faces, Vec normal)
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (FaceInfo face in faces)
        {
            if (face.Kind != FaceKind.Plane) continue;
            if (Math.Abs(Vec.Dot(face.Normal, normal)) < SameDirectionCos) continue;
            lo = Math.Min(lo, face.PlaneOffset);
            hi = Math.Max(hi, face.PlaneOffset);
        }

        return double.IsFinite(lo) && double.IsFinite(hi) ? (lo + hi) / 2 : 0;
    }

    // ------------------------------------------------------------------ axial extent

    /// <summary>Axial extent of a face set: vertices AND sampled boundary curves (the true
    /// extreme of a mitered/coped end lies in the curve interior - the P1 pipe's vertex-only
    /// extent is 650 mm against the real 682 mm).</summary>
    private static double ExtentOf(IReadOnlyList<FaceInfo> faces, Vec dir)
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;

        void Consider(double x, double y, double z)
        {
            double t = x * dir.X + y * dir.Y + z * dir.Z;
            if (t < lo) lo = t;
            if (t > hi) hi = t;
        }

        foreach (FaceInfo face in faces)
        {
            foreach (Shape vertex in face.Face.GetSubShapes(ShapeKind.Vertex))
            {
                BoundingBox3d box = vertex.GetBoundingBox();
                Consider(0.5 * (box.Minimum.X + box.Maximum.X),
                         0.5 * (box.Minimum.Y + box.Maximum.Y),
                         0.5 * (box.Minimum.Z + box.Maximum.Z));
            }

            int edges = 0;
            foreach (Shape edge in face.Face.GetSubShapes(ShapeKind.Edge))
            {
                if (edges >= MaxEdgesPerGroup) break;
                SampleEdge(edge, 16, Consider);
                edges++;
            }
        }

        return double.IsFinite(lo) && lo <= hi ? hi - lo : 0;
    }

    private static void SampleEdge(Shape edge, int perEdge, Action<double, double, double> consider)
    {
        try
        {
            EdgeCurveSnapshot curve = edge.GetEdgeCurveSnapshot();
            double t0 = curve.FirstParameter, t1 = curve.LastParameter;
            if (!double.IsFinite(t0) || !double.IsFinite(t1) || Math.Abs(t1 - t0) <= 1e-12) return;
            for (int i = 0; i <= perEdge; i++)
            {
                GpPoint p = edge.EvaluateEdge(t0 + (t1 - t0) * i / perEdge).Point;
                consider(p.X, p.Y, p.Z);
            }
        }
        catch (Exception)
        {
            // Exotic edge curve: bounded evidence gathering must not abort the measurement.
        }
    }

    // ------------------------------------------------------------------ support profile

    /// <summary>Analytic 360-sample outer/inner support radii of the measured section, in
    /// the same section basis the ray path uses (so a parametric part and a fallback part
    /// of the same section remain comparable).</summary>
    private static (double[] Outer, double[] Inner) BuildProfile(BodyCandidate body)
    {
        var outer = new double[ProfileRays];
        var inner = new double[ProfileRays];
        var (u, v) = SolidMeasurement.SectionBasis((body.Axis.X, body.Axis.Y, body.Axis.Z));

        if (body.Family == "RoundPipe")
        {
            double rOuter = body.D1Mm / 2;
            double rInner = rOuter - body.Wall1Mm;
            for (int i = 0; i < ProfileRays; i++)
            {
                outer[i] = 2 * rOuter;
                inner[i] = 2 * rInner;
            }

            return (outer, inner);
        }

        // Rectangular section: the first measured normal expressed in the (u,v) basis.
        Vec n1 = body.SectionNormal;
        double e1u = Vec.Dot(n1, new Vec(u.X, u.Y, u.Z));
        double e1v = Vec.Dot(n1, new Vec(v.X, v.Y, v.Z));
        double len = Math.Sqrt(e1u * e1u + e1v * e1v);
        if (len < 1e-9)
        {
            e1u = 1;
            e1v = 0;
        }
        else
        {
            e1u /= len;
            e1v /= len;
        }

        double half1 = body.D1Mm / 2, half2 = body.D2Mm / 2;
        double in1 = half1 - body.Wall1Mm, in2 = half2 - body.Wall2Mm;
        for (int i = 0; i < ProfileRays; i++)
        {
            double theta = i * 2 * Math.PI / ProfileRays;
            double du = Math.Cos(theta), dv = Math.Sin(theta);
            double d1 = Math.Abs(du * e1u + dv * e1v);   // component along the first section axis
            double d2 = Math.Abs(-du * e1v + dv * e1u);  // along the perpendicular axis
            outer[i] = SupportWidth(RayExit(half1, half2, body.FilletOuterMm, d1, d2));
            inner[i] = SupportWidth(RayExit(in1, in2, body.FilletInnerMm, d1, d2));
        }

        return (outer, inner);
    }

    /// <summary>
    /// The ray path's <c>SectionObservation</c> convention is the support WIDTH along a
    /// direction - <c>r(theta) + r(theta+180)</c> (ClassifySection passes the summed arrays) - not
    /// the single radius. The synthesized section is centred on the scan origin, so the
    /// opposite ray measures the same radius and the width is twice it.
    /// </summary>
    private static double SupportWidth(double radius) => 2 * radius;

    /// <summary>
    /// Distance from the section centre to the boundary of a rounded rectangle (half extents
    /// <paramref name="a"/>, <paramref name="b"/>; corner radius <paramref name="radius"/>)
    /// along the unit direction (ad, bd) with ad, bd &gt;= 0. The boundary is four flat sides
    /// (valid where no corner arc reaches) plus four arcs; the exit is the nearest valid hit.
    /// Sharp corners are the radius 0 case.
    /// </summary>
    private static double RayExit(double a, double b, double radius, double ad, double bd)
    {
        double rf = Math.Clamp(radius, 0, Math.Min(a, b));
        double best = double.PositiveInfinity;

        if (ad > 1e-12)
        {
            double t = a / ad;
            if (t * bd <= b - rf + 1e-9) best = Math.Min(best, t);
        }

        if (bd > 1e-12)
        {
            double t = b / bd;
            if (t * ad <= a - rf + 1e-9) best = Math.Min(best, t);
        }

        if (rf > 0)
        {
            double cx = a - rf, cy = b - rf;
            double cd = cx * ad + cy * bd;
            double disc = cd * cd - (cx * cx + cy * cy - rf * rf);
            if (disc >= 0)
            {
                double t = cd + Math.Sqrt(disc);
                if (t * ad - cx >= -1e-9 && t * bd - cy >= -1e-9) best = Math.Min(best, t);
            }
        }

        return double.IsFinite(best) && best > 0 ? best : Math.Max(a, b);
    }
}
