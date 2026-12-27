using System.Collections.Immutable;
using Argent.Domain.Toolpath;
using Argent.Geometry.Recognition;
using OcctSharp;

namespace Argent.Geometry.Export;

/// <summary>
/// Extracts real 3D laser cutting contours (inner holes/slots/cutouts and left/right end cuts:
/// 90° square, miter, V/compound miter, saddle/cope/fishmouth, stepped/notched ends) from a
/// placed B-Rep solid in canonical stock coordinates (<c>+X</c> along the bar, cross-section
/// centred on <c>Y = 0, Z = 0</c>) across all supported closed and open profile families.
/// </summary>
public static class LaserContourExtractor
{
    private const double LongitudinalNormalXLimit = 0.05;
    private const double PlanarNormalAgreementCos = 0.999;
    private const double SideClusterNormalCos = 0.995;
    private const double FullSideCoverageThreshold = 0.50;
    private const double SharpCornerNormalCos = 0.995;
    private const double SharpBevelStepDeg = 1.0;
    private const double StitchToleranceMm = 0.05;
    private const double DegenerateEdgeLengthMm = 1e-4;
    private const double MinimumContourPerimeterMm = 0.1;
    private const double BevelZeroSnapDeg = 1e-4;

    private enum ProfileKind
    {
        Unknown = 0,
        RoundPipe,
        Square,
        RectangularTube,
        Channel,
        Angle,
        IBeam,
    }

    private enum FaceRole
    {
        CutFace = 0,
        PrimaryCutSurface = 1,
        SecondaryBody = 2,
    }

    private sealed class FaceInfo
    {
        public int Index;
        public Shape Face = null!;
        public FaceSurfaceSnapshot Snapshot;
        public bool HasSnapshot;
        public bool IsLongitudinal;
        public bool IsPlanar;
        public Vec3D AvgNormal;
        public Vec3D AvgNormalYz;
        public Vec3D AvgPoint;
        public double PlaneOffsetYz;
        public double AvgDotRadial;
        public double MaxSupportDeficit;
        public double MinX = double.PositiveInfinity;
        public double MaxX = double.NegativeInfinity;
        public double MinY = double.PositiveInfinity;
        public double MaxY = double.NegativeInfinity;
        public double MinZ = double.PositiveInfinity;
        public double MaxZ = double.NegativeInfinity;
        public double SpanX => double.IsFinite(MinX) && double.IsFinite(MaxX) ? Math.Max(0.0, MaxX - MinX) : 0.0;
        public FaceRole Role = FaceRole.CutFace;
        public bool IsHullFace;
        public bool IsWebOrFillet;
        public Vec3D WebApproachNormal;
    }

    private sealed class SampledCutEdge
    {
        public int EdgeIndex;
        public int OuterFaceIndex;
        public int CutFaceIndex;
        public ContourSamplePoint[] Points = Array.Empty<ContourSamplePoint>();
        public double LengthMm;
        public bool IsSelfClosed;
        public bool FromInnerWire;
    }

    private sealed class StitchedContour
    {
        public bool IsClosed;
        public List<ContourSamplePoint> Points = new();
        public HashSet<int> OuterFaceIndices = new();
        public bool FromInnerWire;
        public double MinXMm;
        public double MaxXMm;
        public double MinYMm;
        public double MaxYMm;
        public double MinZMm;
        public double MaxZMm;
        public double PerimeterMm;
        public Vec3D Centroid;
        public ContourKind Kind;
        public bool IsOuterContour;
    }

    /// <summary>
    /// Extracts ordered 3D laser contours from <paramref name="placedSolid"/> in canonical stock
    /// coordinates (<c>+X</c> along the bar from <c>StartMm</c> to <c>StartMm + LengthMm</c>,
    /// cross-section centred on <c>Y = 0, Z = 0</c>).
    /// </summary>
    public static ExtractedPartContours ExtractPartContours(
        Shape placedSolid,
        ExportPartInput input,
        string profileFamily,
        double sectionWidthMm,
        double sectionHeightMm,
        double wallThicknessMm)
    {
        ArgumentNullException.ThrowIfNull(placedSolid);
        ArgumentNullException.ThrowIfNull(input);

        var warnings = ImmutableArray.CreateBuilder<string>();
        string cleanFamily = string.IsNullOrWhiteSpace(profileFamily) ? "Unknown" : profileFamily.Trim();
        ProfileKind profileKind = ParseProfileKind(cleanFamily);

        if (placedSolid.IsNull)
        {
            warnings.Add($"{input.InstanceId}: placed solid is null; no contours extracted.");
            return BuildResult(input, cleanFamily, input.StartMm, Math.Max(0.0, input.ExpectedLengthMm),
                sectionWidthMm, sectionHeightMm, wallThicknessMm,
                ImmutableArray<ExtractedContour>.Empty, warnings.ToImmutable());
        }

        var (solidMinX, solidMaxX) = SolidMeasurement.Stations(placedSolid, (1, 0, 0));
        var (solidMinY, solidMaxY) = SolidMeasurement.Stations(placedSolid, (0, 1, 0));
        var (solidMinZ, solidMaxZ) = SolidMeasurement.Stations(placedSolid, (0, 0, 1));

        double solidSpanX = solidMaxX - solidMinX;
        double solidSpanY = solidMaxY - solidMinY;
        double solidSpanZ = solidMaxZ - solidMinZ;

        if (!double.IsFinite(solidSpanX) || solidSpanX <= 1e-6)
        {
            warnings.Add($"{input.InstanceId}: placed solid has non-positive or non-finite axial span ({solidSpanX:F3} mm).");
            return BuildResult(input, cleanFamily, input.StartMm, Math.Max(0.0, input.ExpectedLengthMm),
                sectionWidthMm, sectionHeightMm, wallThicknessMm,
                ImmutableArray<ExtractedContour>.Empty, warnings.ToImmutable());
        }

        double solidNormalSign = DetermineSolidNormalSign(placedSolid);
        double effectiveWidth = double.IsFinite(sectionWidthMm) && sectionWidthMm > 0 ? sectionWidthMm : solidSpanY;
        double effectiveHeight = double.IsFinite(sectionHeightMm) && sectionHeightMm > 0 ? sectionHeightMm : solidSpanZ;
        double effectiveWall = double.IsFinite(wallThicknessMm) && wallThicknessMm >= 0 ? wallThicknessMm : 0.0;

        using TopologyAdjacencyMap adj = placedSolid.GetTopologyAdjacency(ShapeKind.Edge, ShapeKind.Face);
        int faceCount = adj.Ancestors.Count;
        int edgeCount = adj.Items.Count;

        if (faceCount == 0 || edgeCount == 0)
        {
            warnings.Add($"{input.InstanceId}: solid contains {faceCount} face(s) and {edgeCount} edge(s); no contours extracted.");
            return BuildResult(input, cleanFamily, solidMinX, solidSpanX,
                effectiveWidth, effectiveHeight, effectiveWall,
                ImmutableArray<ExtractedContour>.Empty, warnings.ToImmutable());
        }

        // 1. Sample every edge coarsely once to collect exact face extents and the 2D YZ cross-section hull.
        var faceInfos = new FaceInfo[faceCount];
        for (int fi = 0; fi < faceCount; fi++)
        {
            faceInfos[fi] = new FaceInfo
            {
                Index = fi,
                Face = adj.Ancestors[fi],
            };
        }

        var edgeCoarsePoints = new Vec3D[edgeCount][];
        var faceIncidentEdges = new List<int>[faceCount];
        for (int fi = 0; fi < faceCount; fi++)
            faceIncidentEdges[fi] = new List<int>();

        var sectionYzCloud = new List<(double Y, double Z)>(edgeCount * 5);

        for (int ei = 0; ei < edgeCount; ei++)
        {
            Shape edge = adj.Items[ei];
            Vec3D[] pts = SampleEdgeCoarse(edge);
            edgeCoarsePoints[ei] = pts;

            foreach (Vec3D p in pts)
            {
                if (p.IsFinite)
                    sectionYzCloud.Add((p.Y, p.Z));
            }

            ReadOnlySpan<int> ancestors = adj.GetAncestorIndices(ei).Span;
            for (int k = 0; k < ancestors.Length; k++)
            {
                int fi = ancestors[k];
                if (fi < 0 || fi >= faceCount)
                    continue;

                faceIncidentEdges[fi].Add(ei);
                FaceInfo info = faceInfos[fi];
                foreach (Vec3D p in pts)
                {
                    if (!p.IsFinite)
                        continue;

                    if (p.X < info.MinX) info.MinX = p.X;
                    if (p.X > info.MaxX) info.MaxX = p.X;
                    if (p.Y < info.MinY) info.MinY = p.Y;
                    if (p.Y > info.MaxY) info.MaxY = p.Y;
                    if (p.Z < info.MinZ) info.MinZ = p.Z;
                    if (p.Z > info.MaxZ) info.MaxZ = p.Z;
                }
            }
        }

        List<(double Y, double Z)> sectionHull = BuildConvexHull2D(sectionYzCloud);

        // 2. Analyze surface geometry & normals on every face.
        for (int fi = 0; fi < faceCount; fi++)
        {
            AnalyzeFace(faceInfos[fi], adj, faceIncidentEdges[fi], sectionHull, solidNormalSign);
        }

        // 3. Classify every face into PrimaryCutSurface, SecondaryBody, or CutFace.
        bool isClosedTube = ClassifyFaces(
            profileKind,
            faceInfos,
            adj,
            sectionHull,
            solidSpanX,
            effectiveWall);

        // 4. Identify inner-wire edges on multi-wire PrimaryCutSurface faces so even a very long
        //    interior rectangular slot on an open profile is unconditionally recognized as a cut.
        HashSet<int> innerWireEdgeIndices = FindInnerWireEdges(faceInfos, adj, faceIncidentEdges, edgeCoarsePoints);

        // 5. Collect and densely sample every cut edge (PrimaryCutSurface <-> CutFace, or inner wire).
        var sampledEdges = new List<SampledCutEdge>();
        for (int ei = 0; ei < edgeCount; ei++)
        {
            ReadOnlySpan<int> ancestors = adj.GetAncestorIndices(ei).Span;
            if (ancestors.Length != 2)
                continue;

            int f0 = ancestors[0];
            int f1 = ancestors[1];
            if (f0 == f1 || f0 < 0 || f1 < 0 || f0 >= faceCount || f1 >= faceCount)
                continue;

            FaceInfo info0 = faceInfos[f0];
            FaceInfo info1 = faceInfos[f1];

            int outerIdx = -1;
            int cutIdx = -1;
            bool isInnerWire = innerWireEdgeIndices.Contains(ei);

            if (info0.Role == FaceRole.PrimaryCutSurface && info1.Role == FaceRole.CutFace)
            {
                outerIdx = f0;
                cutIdx = f1;
            }
            else if (info1.Role == FaceRole.PrimaryCutSurface && info0.Role == FaceRole.CutFace)
            {
                outerIdx = f1;
                cutIdx = f0;
            }
            else if (isInnerWire)
            {
                if (info0.Role == FaceRole.PrimaryCutSurface && info1.Role != FaceRole.PrimaryCutSurface)
                {
                    outerIdx = f0;
                    cutIdx = f1;
                }
                else if (info1.Role == FaceRole.PrimaryCutSurface && info0.Role != FaceRole.PrimaryCutSurface)
                {
                    outerIdx = f1;
                    cutIdx = f0;
                }
            }

            if (outerIdx < 0 || cutIdx < 0)
                continue;

            SampledCutEdge? sampled = SampleCutEdge(
                ei,
                adj.Items[ei],
                faceInfos[outerIdx],
                faceInfos[cutIdx],
                solidNormalSign,
                isInnerWire,
                warnings,
                input.InstanceId);

            if (sampled is not null)
                sampledEdges.Add(sampled);
        }

        // 6. Stitch cut edges into continuous closed loops and open contours.
        List<StitchedContour> stitched = StitchCutEdges(sampledEdges);

        // 7. Classify each stitched contour (EndCutLeft, EndCutRight, InnerHole, InnerSlot, InnerCutout).
        double solidMidX = 0.5 * (solidMinX + solidMaxX);
        foreach (StitchedContour sc in stitched)
        {
            FinalizeContourMetrics(sc);
            ClassifyContour(sc, isClosedTube, faceInfos, solidMinX, solidMaxX, solidMidX);
        }

        // Remove any degenerate micro-fragments below perimeter threshold.
        stitched.RemoveAll(c =>
            c.PerimeterMm < MinimumContourPerimeterMm ||
            (c.IsClosed ? c.Points.Count < 3 : c.Points.Count < 2));

        // 8. Canonical deterministic ordering and ID assignment.
        stitched.Sort(CompareContours);
        ImmutableArray<ExtractedContour> contours = AssignIdsAndValidate(stitched, input.InstanceId, warnings);

        // 9. Defensive end-cut completeness warnings.
        if (contours.IsEmpty)
        {
            warnings.Add($"{input.InstanceId}: B-Rep contour extraction produced zero laser contours.");
        }
        else
        {
            bool hasLeft = contours.Any(c => c.Kind == ContourKind.EndCutLeft);
            bool hasRight = contours.Any(c => c.Kind == ContourKind.EndCutRight);
            if (!hasLeft)
                warnings.Add($"{input.InstanceId}: no left end-cut contour detected near X={solidMinX:F2} mm.");
            if (!hasRight)
                warnings.Add($"{input.InstanceId}: no right end-cut contour detected near X={solidMaxX:F2} mm.");
        }

        return BuildResult(
            input,
            cleanFamily,
            solidMinX,
            solidSpanX,
            effectiveWidth,
            effectiveHeight,
            effectiveWall,
            contours,
            warnings.ToImmutable());
    }

    private static ExtractedPartContours BuildResult(
        ExportPartInput input,
        string profileFamily,
        double startMm,
        double lengthMm,
        double sectionWidthMm,
        double sectionHeightMm,
        double wallThicknessMm,
        ImmutableArray<ExtractedContour> contours,
        ImmutableArray<string> warnings) =>
        new(
            InstanceId: input.InstanceId,
            SourcePath: input.SourcePath,
            ProfileFamily: profileFamily,
            StartMm: startMm,
            LengthMm: lengthMm,
            SectionWidthMm: sectionWidthMm,
            SectionHeightMm: sectionHeightMm,
            WallThicknessMm: wallThicknessMm,
            IsReversed: input.IsReversed,
            RollDegrees: input.RollDegrees,
            AllowedOverlapBeforeMm: input.AllowedOverlapBeforeMm,
            CommonCutPartnerId: null,
            IsTailPiece: false,
            Contours: contours,
            Warnings: warnings);

    private static ProfileKind ParseProfileKind(string family)
    {
        string key = family.Trim().ToLowerInvariant();
        if (key.Contains("round", StringComparison.Ordinal) || key.Contains("pipe", StringComparison.Ordinal))
            return ProfileKind.RoundPipe;
        if (key.Contains("square", StringComparison.Ordinal) || key == "shs")
            return ProfileKind.Square;
        if (key.Contains("rect", StringComparison.Ordinal) || key == "rhs")
            return ProfileKind.RectangularTube;
        if (key.Contains("channel", StringComparison.Ordinal) || key.Contains("unp", StringComparison.Ordinal) ||
            key.Contains("upn", StringComparison.Ordinal) || key is "u" or "c")
            return ProfileKind.Channel;
        if (key.Contains("angle", StringComparison.Ordinal) || key == "l" || key.StartsWith("l-", StringComparison.Ordinal))
            return ProfileKind.Angle;
        if (key.Contains("ibeam", StringComparison.Ordinal) || key.Contains("i-beam", StringComparison.Ordinal) ||
            key.Contains("hbeam", StringComparison.Ordinal) || key.Contains("h-beam", StringComparison.Ordinal) ||
            key.Contains("hea", StringComparison.Ordinal) || key.Contains("heb", StringComparison.Ordinal) ||
            key.Contains("hem", StringComparison.Ordinal) || key.Contains("ipe", StringComparison.Ordinal) ||
            key.Contains("inp", StringComparison.Ordinal) || key is "i" or "h")
            return ProfileKind.IBeam;
        return ProfileKind.Unknown;
    }

    private static double DetermineSolidNormalSign(Shape solid)
    {
        try
        {
            double vol = solid.InspectProperties(InspectionPropertyKind.Volume).Mass;
            if (double.IsFinite(vol) && vol < -1e-6)
                return -1.0;
        }
        catch (Exception ex) when (ex is not NativeEnvironmentException)
        {
            // Default to outward (+1) when volume inspection is unavailable.
        }

        return 1.0;
    }

    // ------------------------------------------------------------------ face analysis & hull

    private static Vec3D[] SampleEdgeCoarse(Shape edge)
    {
        try
        {
            EdgeCurveSnapshot snap = edge.GetEdgeCurveSnapshot();
            double t0 = snap.FirstParameter;
            double t1 = snap.LastParameter;
            if (double.IsFinite(t0) && double.IsFinite(t1) && Math.Abs(t1 - t0) > 1e-12)
            {
                const int intervals = 4;
                var pts = new Vec3D[intervals + 1];
                for (int i = 0; i <= intervals; i++)
                {
                    double t = i == 0 ? t0 : (i == intervals ? t1 : t0 + ((t1 - t0) * i / intervals));
                    GpPoint p = edge.EvaluateEdge(t).Point;
                    pts[i] = new Vec3D(p.X, p.Y, p.Z);
                }

                return pts;
            }

            var p0 = new Vec3D(snap.StartPoint.X, snap.StartPoint.Y, snap.StartPoint.Z);
            var p1 = new Vec3D(snap.EndPoint.X, snap.EndPoint.Y, snap.EndPoint.Z);
            if (p0.IsFinite && p1.IsFinite)
                return new[] { p0, p1 };
        }
        catch (Exception ex) when (ex is not NativeEnvironmentException)
        {
            // Fall through to empty.
        }

        return Array.Empty<Vec3D>();
    }

    private static void AnalyzeFace(
        FaceInfo info,
        TopologyAdjacencyMap adj,
        List<int> incidentEdges,
        List<(double Y, double Z)> sectionHull,
        double solidNormalSign)
    {
        Shape face = info.Face;
        try
        {
            info.Snapshot = face.GetFaceSurfaceSnapshot();
            info.HasSnapshot = true;
        }
        catch (Exception ex) when (ex is not NativeEnvironmentException)
        {
            info.HasSnapshot = false;
        }

        var points = new List<Vec3D>(16);
        var normals = new List<Vec3D>(16);

        // Primary samples: pcurve evaluations along incident edge midpoints (guaranteed ON the trimmed face).
        foreach (int ei in incidentEdges)
        {
            Shape edge = adj.Items[ei];
            try
            {
                EdgeCurveSnapshot es = edge.GetEdgeCurveSnapshot();
                double t0 = es.FirstParameter;
                double t1 = es.LastParameter;
                if (!double.IsFinite(t0) || !double.IsFinite(t1) || Math.Abs(t1 - t0) <= 1e-12)
                    continue;

                double tMid = 0.5 * (t0 + t1);
                PcurveEvaluation pc = edge.EvaluatePcurve(face, tMid);
                SurfaceEvaluation se = face.EvaluateFace(pc.Point.X, pc.Point.Y);
                var p = new Vec3D(se.Point.X, se.Point.Y, se.Point.Z);
                var n = (new Vec3D(se.Normal.X, se.Normal.Y, se.Normal.Z) * solidNormalSign).Normalized();
                if (p.IsFinite && n.Length > 0.5)
                {
                    points.Add(p);
                    normals.Add(n);
                }
            }
            catch (Exception ex) when (ex is not NativeEnvironmentException)
            {
                // Ignore individual edge pcurve evaluation failures.
            }
        }

        // Secondary samples: interior 3x3 UV grid (catches curvature on cylindrical/revolved faces
        // whose edges happen to share a single generator, e.g. single-seam extruded pipes).
        if (info.HasSnapshot)
        {
            double u0 = info.Snapshot.FirstUParameter;
            double u1 = info.Snapshot.LastUParameter;
            double v0 = info.Snapshot.FirstVParameter;
            double v1 = info.Snapshot.LastVParameter;
            if (double.IsFinite(u0) && double.IsFinite(u1) && double.IsFinite(v0) && double.IsFinite(v1))
            {
                double[] fracs = { 0.15, 0.50, 0.85 };
                foreach (double fu in fracs)
                {
                    double u = u0 + ((u1 - u0) * fu);
                    foreach (double fv in fracs)
                    {
                        double v = v0 + ((v1 - v0) * fv);
                        try
                        {
                            SurfaceEvaluation se = face.EvaluateFace(u, v);
                            var p = new Vec3D(se.Point.X, se.Point.Y, se.Point.Z);
                            var n = (new Vec3D(se.Normal.X, se.Normal.Y, se.Normal.Z) * solidNormalSign).Normalized();
                            if (!p.IsFinite || n.Length <= 0.5)
                                continue;

                            // Guard against untrimmed UV corner samples lying far outside the trimmed face extents.
                            if (double.IsFinite(info.MinY) && double.IsFinite(info.MaxY) &&
                                double.IsFinite(info.MinZ) && double.IsFinite(info.MaxZ))
                            {
                                const double margin = 1.0;
                                if (p.Y < info.MinY - margin || p.Y > info.MaxY + margin ||
                                    p.Z < info.MinZ - margin || p.Z > info.MaxZ + margin)
                                {
                                    continue;
                                }
                            }

                            points.Add(p);
                            normals.Add(n);
                        }
                        catch (Exception ex) when (ex is not NativeEnvironmentException)
                        {
                            // Skip invalid UV sample.
                        }
                    }
                }
            }
        }

        if (normals.Count == 0)
        {
            info.IsLongitudinal = false;
            info.MaxSupportDeficit = double.PositiveInfinity;
            return;
        }

        double maxAbsNx = 0.0;
        double sumDotRadial = 0.0;
        double maxSupportDeficit = 0.0;
        Vec3D sumN = Vec3D.Zero;
        Vec3D sumP = Vec3D.Zero;
        Vec3D firstN = normals[0];
        double minDotFirst = 1.0;

        for (int i = 0; i < normals.Count; i++)
        {
            Vec3D n = normals[i];
            Vec3D p = points[i];
            maxAbsNx = Math.Max(maxAbsNx, Math.Abs(n.X));
            sumDotRadial += (n.Y * p.Y) + (n.Z * p.Z);
            sumN += n;
            sumP += p;
            minDotFirst = Math.Min(minDotFirst, Vec3D.Dot(firstN, n));

            var nYz = new Vec3D(0.0, n.Y, n.Z).Normalized();
            if (nYz.Length > 0.5 && sectionHull.Count > 0)
            {
                double maxSup = MaxHullSupport(sectionHull, nYz.Y, nYz.Z);
                double faceSup = (p.Y * nYz.Y) + (p.Z * nYz.Z);
                double deficit = maxSup - faceSup;
                if (deficit > maxSupportDeficit)
                    maxSupportDeficit = deficit;
            }
        }

        info.IsLongitudinal = maxAbsNx <= LongitudinalNormalXLimit;
        info.IsPlanar = (info.HasSnapshot && info.Snapshot.SurfaceType == SurfaceGeometryType.Plane) ||
                        minDotFirst >= PlanarNormalAgreementCos;
        info.AvgNormal = sumN.Normalized();
        if (info.AvgNormal.Length <= 0.5)
            info.AvgNormal = firstN;
        info.AvgNormalYz = new Vec3D(0.0, info.AvgNormal.Y, info.AvgNormal.Z).Normalized();
        info.AvgPoint = sumP * (1.0 / points.Count);
        info.PlaneOffsetYz = info.AvgNormalYz.Length > 0.5
            ? (info.AvgPoint.Y * info.AvgNormalYz.Y) + (info.AvgPoint.Z * info.AvgNormalYz.Z)
            : 0.0;
        info.AvgDotRadial = sumDotRadial / normals.Count;
        info.MaxSupportDeficit = maxSupportDeficit;
    }

    private static bool ClassifyFaces(
        ProfileKind profileKind,
        FaceInfo[] faces,
        TopologyAdjacencyMap adj,
        List<(double Y, double Z)> sectionHull,
        double solidSpanX,
        double wallThicknessMm)
    {
        bool isOpen = profileKind is ProfileKind.Channel or ProfileKind.Angle or ProfileKind.IBeam;
        bool isClosed = profileKind is ProfileKind.RoundPipe or ProfileKind.Square or ProfileKind.RectangularTube;

        double supportTol = wallThicknessMm > 0
            ? Math.Clamp(wallThicknessMm * 0.35, 0.15, 1.0)
            : 0.6;

        // Mark longitudinal outer-hull faces first.
        foreach (FaceInfo f in faces)
        {
            f.IsHullFace = f.IsLongitudinal && f.MaxSupportDeficit <= supportTol;
        }

        // If profile family is unknown, infer closed vs open from whether an inner bore exists
        // (a long inward-facing longitudinal face disjoint from the outer hull).
        if (!isOpen && !isClosed)
        {
            bool hasDisjointInnerBore = HasDisjointInnerBore(faces, adj, solidSpanX);
            isClosed = hasDisjointInnerBore;
            isOpen = !hasDisjointInnerBore;
        }

        if (isClosed)
        {
            ClassifyClosedTubeFaces(faces, adj);
            return true;
        }

        ClassifyOpenProfileFaces(profileKind, faces, adj, sectionHull, solidSpanX);
        return false;
    }

    private static bool HasDisjointInnerBore(FaceInfo[] faces, TopologyAdjacencyMap adj, double solidSpanX)
    {
        var hullIndices = new HashSet<int>();
        foreach (FaceInfo f in faces)
        {
            if (f.IsHullFace && f.AvgDotRadial > 0)
                hullIndices.Add(f.Index);
        }

        if (hullIndices.Count == 0)
            return false;

        var adjacentToHull = new HashSet<int>();
        for (int ei = 0; ei < adj.Items.Count; ei++)
        {
            ReadOnlySpan<int> anc = adj.GetAncestorIndices(ei).Span;
            if (anc.Length != 2)
                continue;

            if (hullIndices.Contains(anc[0])) adjacentToHull.Add(anc[1]);
            if (hullIndices.Contains(anc[1])) adjacentToHull.Add(anc[0]);
        }

        foreach (FaceInfo f in faces)
        {
            if (f.IsLongitudinal && !f.IsHullFace && f.AvgDotRadial < -0.5 &&
                f.SpanX >= 0.40 * solidSpanX && !adjacentToHull.Contains(f.Index))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Closed tubes (RoundPipe, Square, RectangularTube):
    /// Every outer convex-hull longitudinal face with outward normal is a PrimaryCutSurface.
    /// Because the outer wall and inner bore are separated by wall thickness, NO inner bore face
    /// can ever share a B-Rep edge with a PrimaryCutSurface — so every non-primary face bordering
    /// a PrimaryCutSurface is guaranteed to be a CutFace (end cut, hole, slot, notch).
    /// </summary>
    private static void ClassifyClosedTubeFaces(FaceInfo[] faces, TopologyAdjacencyMap adj)
    {
        foreach (FaceInfo f in faces)
        {
            if (f.IsHullFace && f.AvgDotRadial > 0.0)
                f.Role = FaceRole.PrimaryCutSurface;
            else
                f.Role = FaceRole.CutFace;
        }

        // Mark non-primary longitudinal faces that do NOT share any edge with a PrimaryCutSurface
        // (i.e. inner bore faces) as SecondaryBody for clarity.
        var touchesPrimary = new bool[faces.Length];
        for (int ei = 0; ei < adj.Items.Count; ei++)
        {
            ReadOnlySpan<int> anc = adj.GetAncestorIndices(ei).Span;
            if (anc.Length != 2)
                continue;

            int a = anc[0], b = anc[1];
            if (faces[a].Role == FaceRole.PrimaryCutSurface && faces[b].Role != FaceRole.PrimaryCutSurface)
                touchesPrimary[b] = true;
            else if (faces[b].Role == FaceRole.PrimaryCutSurface && faces[a].Role != FaceRole.PrimaryCutSurface)
                touchesPrimary[a] = true;
        }

        foreach (FaceInfo f in faces)
        {
            if (f.Role != FaceRole.PrimaryCutSurface && f.IsLongitudinal && !touchesPrimary[f.Index])
                f.Role = FaceRole.SecondaryBody;
        }
    }

    /// <summary>
    /// Open profiles (Channel, Angle, I-Beam):
    /// Uses rotation-invariant side-occupancy clustering of convex-hull longitudinal faces to
    /// pick ONLY the FULL outer profile walls (never flange/leg toes or inner cavities).
    /// For I-beams, also includes ONE canonical side of the central web (and its adjacent
    /// same-side root fillets) so flange cuts and web cuts/bolt holes are all extracted cleanly
    /// without double-cutting either side of the web or flanges.
    /// </summary>
    private static void ClassifyOpenProfileFaces(
        ProfileKind profileKind,
        FaceInfo[] faces,
        TopologyAdjacencyMap adj,
        List<(double Y, double Z)> sectionHull,
        double solidSpanX)
    {
        // Cluster planar hull faces with substantial axial span by outward normal direction.
        var sideClusters = new List<(Vec3D NormalYz, List<FaceInfo> Faces, double Coverage)>();
        foreach (FaceInfo f in faces)
        {
            if (!f.IsHullFace || !f.IsPlanar || f.SpanX < 0.20 * solidSpanX || f.AvgNormalYz.Length <= 0.5)
                continue;

            int idx = sideClusters.FindIndex(c => Vec3D.Dot(c.NormalYz, f.AvgNormalYz) >= SideClusterNormalCos);
            if (idx < 0)
                sideClusters.Add((f.AvgNormalYz, new List<FaceInfo> { f }, 0.0));
            else
                sideClusters[idx].Faces.Add(f);
        }

        var fullSideNormals = new List<Vec3D>();
        for (int i = 0; i < sideClusters.Count; i++)
        {
            var cluster = sideClusters[i];
            double coverage = ComputeSideCoverage(cluster.Faces, cluster.NormalYz, sectionHull);
            sideClusters[i] = (cluster.NormalYz, cluster.Faces, coverage);

            if (coverage >= FullSideCoverageThreshold)
            {
                fullSideNormals.Add(cluster.NormalYz);
                foreach (FaceInfo f in cluster.Faces)
                    f.Role = FaceRole.PrimaryCutSurface;
            }
        }

        // Defensive fallback if an open profile had unusual aspect or short faces: promote top hull sides.
        if (fullSideNormals.Count == 0 && sideClusters.Count > 0)
        {
            int want = profileKind == ProfileKind.Channel ? 3 : 2;
            foreach (var cluster in sideClusters.OrderByDescending(c => c.Coverage).Take(want))
            {
                fullSideNormals.Add(cluster.NormalYz);
                foreach (FaceInfo f in cluster.Faces)
                    f.Role = FaceRole.PrimaryCutSurface;
            }
        }

        // Include convex outer corner fillet cylinders connecting two FULL outer sides (cold-formed C/L profiles).
        foreach (FaceInfo f in faces)
        {
            if (f.Role == FaceRole.PrimaryCutSurface || !f.IsHullFace || f.IsPlanar || f.SpanX < 0.20 * solidSpanX)
                continue;

            int positiveDots = 0;
            foreach (Vec3D sideN in fullSideNormals)
            {
                if (Vec3D.Dot(f.AvgNormalYz, sideN) > 0.15)
                    positiveDots++;
            }

            if (positiveDots >= 2)
                f.Role = FaceRole.PrimaryCutSurface;
        }

        // For I-Beam (or unknown open profile with 2 opposite full sides): also select ONE side of the central web
        // plus its adjacent same-side root fillets.
        bool hasOppositeFlanges = fullSideNormals.Count == 2 &&
                                  Vec3D.Dot(fullSideNormals[0], fullSideNormals[1]) < -0.95;
        if (profileKind == ProfileKind.IBeam || (profileKind == ProfileKind.Unknown && hasOppositeFlanges))
        {
            SelectIBeamWebFaces(faces, adj, fullSideNormals, sectionHull, solidSpanX);
        }

        // Classify remaining longitudinal faces into SecondaryBody (raw extruded stock walls: toes,
        // inner flange undersides, inner web, unselected web side, fillets) vs CutFace (short
        // horizontal cope steps like IBmP3 F[16]/F[19], slot walls, notch floors).
        var longSecondaryPlanes = new List<(Vec3D NormalYz, double OffsetYz)>();
        foreach (FaceInfo f in faces)
        {
            if (f.Role == FaceRole.PrimaryCutSurface)
                continue;

            if (!f.IsLongitudinal)
            {
                f.Role = FaceRole.CutFace;
                continue;
            }

            // Raw extruded faces run a large fraction of the bar length (flange toes, inner walls, fillets).
            bool isRawExtruded = f.SpanX >= 0.35 * solidSpanX;
            if (isRawExtruded)
            {
                f.Role = FaceRole.SecondaryBody;
                if (f.IsPlanar && f.AvgNormalYz.Length > 0.5)
                    longSecondaryPlanes.Add((f.AvgNormalYz, f.PlaneOffsetYz));
            }
            else
            {
                f.Role = FaceRole.CutFace;
            }
        }

        // Promote split raw-profile faces (e.g. a flange toe split into a long and short piece by a mid-span notch)
        // ONLY when they share the exact SAME signed normal and offset as an already-identified raw body face.
        // Note: horizontal cope floor faces on coped I-beams (e.g. Z=+40, N=+Z) have OPPOSITE normal from the
        // flange underside (Z=+40, N=-Z), so signed-normal matching keeps them accurately classified as CutFace!
        foreach (FaceInfo f in faces)
        {
            if (f.Role != FaceRole.CutFace || !f.IsLongitudinal || !f.IsPlanar || f.AvgNormalYz.Length <= 0.5)
                continue;

            foreach (var (sn, sd) in longSecondaryPlanes)
            {
                if (Vec3D.Dot(f.AvgNormalYz, sn) >= SideClusterNormalCos &&
                    Math.Abs(f.PlaneOffsetYz - sd) <= 0.2)
                {
                    f.Role = FaceRole.SecondaryBody;
                    break;
                }
            }
        }
    }

    private static void SelectIBeamWebFaces(
        FaceInfo[] faces,
        TopologyAdjacencyMap adj,
        List<Vec3D> fullSideNormals,
        List<(double Y, double Z)> sectionHull,
        double solidSpanX)
    {
        if (fullSideNormals.Count == 0)
            return;

        Vec3D flangeN = fullSideNormals[0];
        // Web normal is perpendicular to flange normal in the YZ plane, canonically signed (+Y preferred, then +Z).
        Vec3D webN = new Vec3D(0.0, -flangeN.Z, flangeN.Y).Normalized();
        if (webN.Y < -1e-6 || (Math.Abs(webN.Y) <= 1e-6 && webN.Z < 0))
            webN = -webN;

        double minWeb = double.PositiveInfinity, maxWeb = double.NegativeInfinity;
        foreach (var (y, z) in sectionHull)
        {
            double p = (y * webN.Y) + (z * webN.Z);
            if (p < minWeb) minWeb = p;
            if (p > maxWeb) maxWeb = p;
        }

        double spanWeb = double.IsFinite(minWeb) && double.IsFinite(maxWeb) ? maxWeb - minWeb : 0.0;
        if (spanWeb <= 1e-3)
            return;

        var selectedWebIndices = new HashSet<int>();
        foreach (FaceInfo f in faces)
        {
            if (f.Role == FaceRole.PrimaryCutSurface || !f.IsLongitudinal || !f.IsPlanar || f.IsHullFace)
                continue;
            if (f.SpanX < 0.35 * solidSpanX)
                continue;
            if (Vec3D.Dot(f.AvgNormalYz, webN) < 0.98)
                continue;

            // Central web sits near the middle of the flange width (well inside the outer toes).
            double centerWeb = 0.5 * (minWeb + maxWeb);
            if (Math.Abs(f.PlaneOffsetYz - centerWeb) <= 0.35 * spanWeb)
            {
                f.Role = FaceRole.PrimaryCutSurface;
                f.IsWebOrFillet = true;
                f.WebApproachNormal = webN;
                selectedWebIndices.Add(f.Index);
            }
        }

        if (selectedWebIndices.Count == 0)
            return;

        // Also include the same-side root fillets directly adjacent to the selected web face.
        for (int ei = 0; ei < adj.Items.Count; ei++)
        {
            ReadOnlySpan<int> anc = adj.GetAncestorIndices(ei).Span;
            if (anc.Length != 2)
                continue;

            int a = anc[0], b = anc[1];
            int other = -1;
            if (selectedWebIndices.Contains(a) && !selectedWebIndices.Contains(b)) other = b;
            else if (selectedWebIndices.Contains(b) && !selectedWebIndices.Contains(a)) other = a;

            if (other < 0)
                continue;

            FaceInfo cand = faces[other];
            if (cand.Role != FaceRole.PrimaryCutSurface &&
                cand.IsLongitudinal &&
                !cand.IsPlanar &&
                !cand.IsHullFace &&
                cand.SpanX >= 0.35 * solidSpanX &&
                Vec3D.Dot(cand.AvgNormalYz, webN) > 0.15)
            {
                cand.Role = FaceRole.PrimaryCutSurface;
                cand.IsWebOrFillet = true;
                cand.WebApproachNormal = webN;
            }
        }
    }

    private static double ComputeSideCoverage(
        List<FaceInfo> clusterFaces,
        Vec3D normalYz,
        List<(double Y, double Z)> sectionHull)
    {
        if (sectionHull.Count == 0 || clusterFaces.Count == 0)
            return 0.0;

        double ty = -normalYz.Z;
        double tz = normalYz.Y;
        double totalMin = double.PositiveInfinity, totalMax = double.NegativeInfinity;
        foreach (var (y, z) in sectionHull)
        {
            double t = (y * ty) + (z * tz);
            if (t < totalMin) totalMin = t;
            if (t > totalMax) totalMax = t;
        }

        double totalSpan = totalMax - totalMin;
        if (totalSpan <= 1e-6)
            return 0.0;

        var intervals = new List<(double Lo, double Hi)>(clusterFaces.Count);
        foreach (FaceInfo f in clusterFaces)
        {
            // Project face YZ bounding box corners onto tangent T_yz (exact for axis-aligned & rolled planar faces).
            double[] ys = { f.MinY, f.MaxY };
            double[] zs = { f.MinZ, f.MaxZ };
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            foreach (double y in ys)
            {
                foreach (double z in zs)
                {
                    double t = (y * ty) + (z * tz);
                    if (t < lo) lo = t;
                    if (t > hi) hi = t;
                }
            }

            if (double.IsFinite(lo) && double.IsFinite(hi) && hi > lo)
                intervals.Add((lo, hi));
        }

        if (intervals.Count == 0)
            return 0.0;

        intervals.Sort((a, b) => a.Lo.CompareTo(b.Lo));
        double covered = 0.0;
        double curLo = intervals[0].Lo;
        double curHi = intervals[0].Hi;
        for (int i = 1; i < intervals.Count; i++)
        {
            if (intervals[i].Lo <= curHi + 1e-6)
            {
                curHi = Math.Max(curHi, intervals[i].Hi);
            }
            else
            {
                covered += curHi - curLo;
                curLo = intervals[i].Lo;
                curHi = intervals[i].Hi;
            }
        }

        covered += curHi - curLo;
        return Math.Clamp(covered / totalSpan, 0.0, 1.0);
    }

    /// <summary>
    /// Identifies edges belonging to interior wires (holes / slots) on multi-wire PrimaryCutSurface faces.
    /// </summary>
    private static HashSet<int> FindInnerWireEdges(
        FaceInfo[] faces,
        TopologyAdjacencyMap adj,
        List<int>[] faceIncidentEdges,
        Vec3D[][] edgeCoarsePoints)
    {
        var result = new HashSet<int>();
        foreach (FaceInfo f in faces)
        {
            if (f.Role != FaceRole.PrimaryCutSurface)
                continue;

            Shape[] wires;
            try
            {
                wires = f.Face.GetSubShapes(ShapeKind.Wire);
            }
            catch (Exception ex) when (ex is not NativeEnvironmentException)
            {
                continue;
            }

            if (wires.Length <= 1)
                continue;

            // Identify outer wire as the wire with largest 3D bounding-box diagonal / total edge length.
            int outerWireIdx = -1;
            double bestScore = -1.0;
            var wireEdgesList = new List<Shape[]?>(wires.Length);

            for (int wi = 0; wi < wires.Length; wi++)
            {
                Shape[] wEdges;
                try
                {
                    wEdges = wires[wi].GetSubShapes(ShapeKind.Edge);
                }
                catch (Exception ex) when (ex is not NativeEnvironmentException)
                {
                    wireEdgesList.Add(null);
                    continue;
                }

                wireEdgesList.Add(wEdges);
                double lenSum = 0.0;
                foreach (Shape we in wEdges)
                {
                    try
                    {
                        double l = we.GetEdgeLength();
                        if (double.IsFinite(l) && l > 0)
                            lenSum += l;
                    }
                    catch (Exception ex) when (ex is not NativeEnvironmentException)
                    {
                        // Ignore degenerate edge.
                    }
                }

                if (lenSum > bestScore)
                {
                    bestScore = lenSum;
                    outerWireIdx = wi;
                }
            }

            if (outerWireIdx < 0)
                continue;

            // Match every edge from inner wires back to adjacency edge indices via Shape.IsSame.
            List<int> candidates = faceIncidentEdges[f.Index];
            for (int wi = 0; wi < wires.Length; wi++)
            {
                if (wi == outerWireIdx)
                    continue;

                Shape[]? wEdges = wireEdgesList[wi];
                if (wEdges is null)
                    continue;

                foreach (Shape we in wEdges)
                {
                    bool matched = false;
                    foreach (int ei in candidates)
                    {
                        try
                        {
                            if (adj.Items[ei].IsSame(we))
                            {
                                result.Add(ei);
                                matched = true;
                                break;
                            }
                        }
                        catch (Exception ex) when (ex is not NativeEnvironmentException)
                        {
                            // Fall back to midpoint check below.
                        }
                    }

                    if (!matched)
                    {
                        Vec3D[] wPts = SampleEdgeCoarse(we);
                        if (wPts.Length > 0)
                        {
                            Vec3D wMid = wPts[wPts.Length / 2];
                            foreach (int ei in candidates)
                            {
                                Vec3D[] cPts = edgeCoarsePoints[ei];
                                if (cPts.Length > 0 && cPts[cPts.Length / 2].DistanceTo(wMid) <= 1e-2)
                                {
                                    result.Add(ei);
                                    break;
                                }
                            }
                        }
                    }
                }
            }
        }

        return result;
    }

    // ------------------------------------------------------------------ 2D convex hull & support

    private static List<(double Y, double Z)> BuildConvexHull2D(List<(double Y, double Z)> points)
    {
        if (points.Count <= 3)
            return new List<(double Y, double Z)>(points);

        var sorted = points
            .Where(p => double.IsFinite(p.Y) && double.IsFinite(p.Z))
            .OrderBy(p => p.Y)
            .ThenBy(p => p.Z)
            .ToList();

        if (sorted.Count <= 3)
            return sorted;

        static double Cross2D((double Y, double Z) o, (double Y, double Z) a, (double Y, double Z) b) =>
            ((a.Y - o.Y) * (b.Z - o.Z)) - ((a.Z - o.Z) * (b.Y - o.Y));

        var lower = new List<(double Y, double Z)>();
        foreach (var p in sorted)
        {
            while (lower.Count >= 2 && Cross2D(lower[^2], lower[^1], p) <= 1e-9)
                lower.RemoveAt(lower.Count - 1);
            lower.Add(p);
        }

        var upper = new List<(double Y, double Z)>();
        for (int i = sorted.Count - 1; i >= 0; i--)
        {
            var p = sorted[i];
            while (upper.Count >= 2 && Cross2D(upper[^2], upper[^1], p) <= 1e-9)
                upper.RemoveAt(upper.Count - 1);
            upper.Add(p);
        }

        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        lower.AddRange(upper);
        return lower;
    }

    private static double MaxHullSupport(List<(double Y, double Z)> hull, double ny, double nz)
    {
        double max = double.NegativeInfinity;
        for (int i = 0; i < hull.Count; i++)
        {
            double v = (hull[i].Y * ny) + (hull[i].Z * nz);
            if (v > max) max = v;
        }

        return max;
    }

    // ------------------------------------------------------------------ edge sampling & bevel math

    private static SampledCutEdge? SampleCutEdge(
        int edgeIndex,
        Shape edge,
        FaceInfo outerFace,
        FaceInfo cutFace,
        double solidNormalSign,
        bool fromInnerWire,
        ImmutableArray<string>.Builder warnings,
        string instanceId)
    {
        EdgeCurveSnapshot snap;
        double edgeLen;
        try
        {
            snap = edge.GetEdgeCurveSnapshot();
            edgeLen = edge.GetEdgeLength();
        }
        catch (Exception ex) when (ex is not NativeEnvironmentException)
        {
            warnings.Add($"{instanceId}: skipped unreadable cut edge #{edgeIndex}: {ex.Message}");
            return null;
        }

        if (!double.IsFinite(edgeLen) || edgeLen < DegenerateEdgeLengthMm)
            return null;

        double t0 = snap.FirstParameter;
        double t1 = snap.LastParameter;
        if (!double.IsFinite(t0) || !double.IsFinite(t1) || Math.Abs(t1 - t0) <= 1e-12)
            return null;

        var startPt = new Vec3D(snap.StartPoint.X, snap.StartPoint.Y, snap.StartPoint.Z);
        var endPt = new Vec3D(snap.EndPoint.X, snap.EndPoint.Y, snap.EndPoint.Z);
        bool isSelfClosed = startPt.IsFinite && endPt.IsFinite &&
                            startPt.DistanceTo(endPt) <= StitchToleranceMm &&
                            edgeLen > 0.1;

        int intervals = ChooseSampleIntervals(snap.CurveType, edgeLen, isSelfClosed);
        var points = new List<ContourSamplePoint>(intervals + 1);

        for (int i = 0; i <= intervals; i++)
        {
            double t = i == 0 ? t0 : (i == intervals ? t1 : t0 + ((t1 - t0) * i / intervals));

            Vec3D pos;
            try
            {
                GpPoint gp = edge.EvaluateEdge(t).Point;
                pos = new Vec3D(gp.X, gp.Y, gp.Z);
            }
            catch (Exception ex) when (ex is not NativeEnvironmentException)
            {
                continue;
            }

            if (!pos.IsFinite)
                continue;

            // For I-beam central web and root-fillet faces, always approach from the accessible
            // open web side (WebApproachNormal) so curved root fillets never emit occluded
            // flange-underside normals (0,0,+-1) that point through solid flanges or trigger
            // bogus 90 deg bevels on horizontal cope floors.
            Vec3D surfNormal = outerFace.IsWebOrFillet && outerFace.WebApproachNormal.Length > 0.5
                ? outerFace.WebApproachNormal
                : EvaluateSurfaceNormalOnEdge(edge, outerFace, t, t0, t1, pos, solidNormalSign, projectRadialYz: true);
            Vec3D cutNormal = EvaluateSurfaceNormalOnEdge(edge, cutFace, t, t0, t1, pos, solidNormalSign, projectRadialYz: false);

            if (!surfNormal.IsFinite || surfNormal.Length < 0.5)
                surfNormal = FallbackSurfaceNormal(pos, outerFace);
            if (!cutNormal.IsFinite || cutNormal.Length < 0.5)
                cutNormal = FallbackCutNormal(cutFace, surfNormal);

            // Compute exact 5-axis machine-frame X-Z bevel angle so u_head(B) = (sin B, 0, cos B)
            // satisfies n_cut_m · u_head(B) == 0 after R_x(+alpha) brings surfNormal to +Z.
            double bevelDeg = TubeKinematicsSolver.ComputeMachineBevelDeg(cutNormal, surfNormal);
            if (!double.IsFinite(bevelDeg) || Math.Abs(bevelDeg) < BevelZeroSnapDeg)
                bevelDeg = 0.0;

            points.Add(new ContourSamplePoint(pos, surfNormal, cutNormal, bevelDeg));
        }

        if (points.Count < 2)
            return null;

        return new SampledCutEdge
        {
            EdgeIndex = edgeIndex,
            OuterFaceIndex = outerFace.Index,
            CutFaceIndex = cutFace.Index,
            Points = points.ToArray(),
            LengthMm = edgeLen,
            IsSelfClosed = isSelfClosed,
            FromInnerWire = fromInnerWire,
        };
    }

    private static int ChooseSampleIntervals(CurveGeometryType curveType, double edgeLenMm, bool isSelfClosed)
    {
        if (curveType == CurveGeometryType.Line)
        {
            // At least 2 points (1 interval) for short edges; add midpoint(s) for longer straight segments.
            return edgeLenMm <= 20.0
                ? 1
                : Math.Clamp((int)Math.Ceiling(edgeLenMm / 30.0), 2, 12);
        }

        if (isSelfClosed)
        {
            int n = Math.Clamp((int)Math.Ceiling(edgeLenMm / 2.0), 36, 64);
            // Round up to multiple of 4 so 0°, 90°, 180°, 270° extrema are sampled exactly.
            return ((n + 3) / 4) * 4;
        }

        int openN = Math.Clamp((int)Math.Ceiling(edgeLenMm / 2.0), 16, 48);
        // Round up to even so curve midpoints (half-circle / half-ellipse crowns) are sampled exactly.
        return (openN % 2 != 0) ? openN + 1 : openN;
    }

    private static Vec3D EvaluateSurfaceNormalOnEdge(
        Shape edge,
        FaceInfo faceInfo,
        double t,
        double t0,
        double t1,
        Vec3D pos,
        double solidNormalSign,
        bool projectRadialYz)
    {
        // Fast exact path for planar faces: normal is constant across the entire face.
        if (faceInfo.IsPlanar && faceInfo.AvgNormal.IsFinite && faceInfo.AvgNormal.Length > 0.5)
        {
            Vec3D n = faceInfo.AvgNormal;
            if (projectRadialYz)
            {
                var nYz = new Vec3D(0.0, n.Y, n.Z).Normalized();
                if (nYz.Length > 0.5)
                    return nYz;
            }

            return n;
        }

        // Exact pcurve evaluation on curved faces (cylinders, copes, BSpline surfaces, fillets).
        if (TryEvaluateViaPcurve(edge, faceInfo.Face, t, pos, solidNormalSign, out Vec3D pcurveNormal))
            return FinalizeNormal(pcurveNormal, projectRadialYz);

        // Endpoint singularity guard: nudge slightly inward along edge parameter.
        double span = t1 - t0;
        double nudgedT = Math.Abs(t - t0) < Math.Abs(span) * 1e-6
            ? t0 + (span * 1e-4)
            : Math.Abs(t - t1) < Math.Abs(span) * 1e-6
                ? t1 - (span * 1e-4)
                : t;
        if (nudgedT != t && TryEvaluateViaPcurve(edge, faceInfo.Face, nudgedT, pos, solidNormalSign, out Vec3D nudgedNormal))
            return FinalizeNormal(nudgedNormal, projectRadialYz);

        // Fallback: project 3D point onto the face surface.
        try
        {
            SurfaceProjection proj = faceInfo.Face.ProjectPointOnFace(new GpPoint(pos.X, pos.Y, pos.Z), 1e-3);
            if (proj.SolutionCount > 0 && double.IsFinite(proj.UParameter) && double.IsFinite(proj.VParameter))
            {
                SurfaceEvaluation se = faceInfo.Face.EvaluateFace(proj.UParameter, proj.VParameter);
                Vec3D n = (new Vec3D(se.Normal.X, se.Normal.Y, se.Normal.Z) * solidNormalSign).Normalized();
                if (n.IsFinite && n.Length > 0.5)
                    return FinalizeNormal(n, projectRadialYz);
            }
        }
        catch (Exception ex) when (ex is not NativeEnvironmentException)
        {
            // Fall through to cached average normal.
        }

        if (faceInfo.AvgNormal.IsFinite && faceInfo.AvgNormal.Length > 0.5)
            return FinalizeNormal(faceInfo.AvgNormal, projectRadialYz);

        return Vec3D.Zero;
    }

    private static bool TryEvaluateViaPcurve(
        Shape edge,
        Shape face,
        double t,
        Vec3D expectedPos,
        double solidNormalSign,
        out Vec3D normal)
    {
        normal = Vec3D.Zero;
        try
        {
            PcurveEvaluation pc = edge.EvaluatePcurve(face, t);
            SurfaceEvaluation se = face.EvaluateFace(pc.Point.X, pc.Point.Y);
            var evalPos = new Vec3D(se.Point.X, se.Point.Y, se.Point.Z);
            if (!evalPos.IsFinite || evalPos.DistanceTo(expectedPos) > 1.0)
                return false;

            Vec3D n = (new Vec3D(se.Normal.X, se.Normal.Y, se.Normal.Z) * solidNormalSign).Normalized();
            if (!n.IsFinite || n.Length <= 0.5)
                return false;

            normal = n;
            return true;
        }
        catch (Exception ex) when (ex is not NativeEnvironmentException)
        {
            return false;
        }
    }

    private static Vec3D FinalizeNormal(Vec3D n, bool projectRadialYz)
    {
        if (projectRadialYz)
        {
            var nYz = new Vec3D(0.0, n.Y, n.Z).Normalized();
            if (nYz.IsFinite && nYz.Length > 0.5)
                return nYz;
        }

        return n.Normalized();
    }

    private static Vec3D FallbackSurfaceNormal(Vec3D pos, FaceInfo outerFace)
    {
        if (outerFace.AvgNormalYz.IsFinite && outerFace.AvgNormalYz.Length > 0.5)
            return outerFace.AvgNormalYz;

        var radial = new Vec3D(0.0, pos.Y, pos.Z).Normalized();
        return radial.Length > 0.5 ? radial : Vec3D.UnitZ;
    }

    private static Vec3D FallbackCutNormal(FaceInfo cutFace, Vec3D surfNormal)
    {
        if (cutFace.AvgNormal.IsFinite && cutFace.AvgNormal.Length > 0.5)
            return cutFace.AvgNormal;

        _ = surfNormal;
        return Vec3D.UnitX;
    }

    // ------------------------------------------------------------------ edge-chain stitching

    private static List<StitchedContour> StitchCutEdges(List<SampledCutEdge> edges)
    {
        var result = new List<StitchedContour>();
        var openEdges = new List<SampledCutEdge>();

        foreach (SampledCutEdge e in edges)
        {
            if (e.IsSelfClosed)
            {
                var sc = new StitchedContour
                {
                    IsClosed = true,
                    FromInnerWire = e.FromInnerWire,
                };
                sc.OuterFaceIndices.Add(e.OuterFaceIndex);

                // Omit duplicate closing vertex (LeadInOutGenerator closes back to Points[0]).
                int count = e.Points.Length;
                if (count > 2 &&
                    e.Points[0].PositionMm.DistanceTo(e.Points[^1].PositionMm) <= StitchToleranceMm &&
                    Vec3D.Dot(e.Points[0].SurfaceNormal, e.Points[^1].SurfaceNormal) >= SharpCornerNormalCos &&
                    Math.Abs(e.Points[0].BevelAngleDeg - e.Points[^1].BevelAngleDeg) <= SharpBevelStepDeg)
                {
                    count--;
                }

                for (int i = 0; i < count; i++)
                    sc.Points.Add(e.Points[i]);

                RotateClosedLoopToCanonicalStart(sc);
                result.Add(sc);
            }
            else
            {
                openEdges.Add(e);
            }
        }

        if (openEdges.Count == 0)
            return result;

        // Build vertex clusters within StitchToleranceMm.
        var nodePositions = new List<Vec3D>();
        var edgeStartNode = new int[openEdges.Count];
        var edgeEndNode = new int[openEdges.Count];

        int GetOrCreateNode(Vec3D pt)
        {
            int best = -1;
            double bestDist = StitchToleranceMm;
            for (int i = 0; i < nodePositions.Count; i++)
            {
                double d = nodePositions[i].DistanceTo(pt);
                if (d <= bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }

            if (best >= 0)
                return best;

            nodePositions.Add(pt);
            return nodePositions.Count - 1;
        }

        for (int i = 0; i < openEdges.Count; i++)
        {
            edgeStartNode[i] = GetOrCreateNode(openEdges[i].Points[0].PositionMm);
            edgeEndNode[i] = GetOrCreateNode(openEdges[i].Points[^1].PositionMm);
        }

        var incident = new List<int>[nodePositions.Count];
        for (int n = 0; n < nodePositions.Count; n++)
            incident[n] = new List<int>();

        for (int i = 0; i < openEdges.Count; i++)
        {
            incident[edgeStartNode[i]].Add(i);
            if (edgeEndNode[i] != edgeStartNode[i])
                incident[edgeEndNode[i]].Add(i);
        }

        var used = new bool[openEdges.Count];

        // Pass 1: Trace open chains starting from odd-degree / degree-1 endpoints (e.g. open-profile flange toes).
        for (int n = 0; n < nodePositions.Count; n++)
        {
            while (CountUnused(incident[n], used) == 1)
            {
                int firstEdge = FirstUnused(incident[n], used);
                if (firstEdge < 0)
                    break;

                StitchedContour chain = TraceChain(
                    firstEdge,
                    startAtNode: n,
                    openEdges,
                    edgeStartNode,
                    edgeEndNode,
                    incident,
                    used);
                result.Add(chain);
            }
        }

        // Pass 2: Trace closed loops (and any remaining multi-degree components).
        for (int i = 0; i < openEdges.Count; i++)
        {
            if (used[i])
                continue;

            StitchedContour chain = TraceChain(
                i,
                startAtNode: edgeStartNode[i],
                openEdges,
                edgeStartNode,
                edgeEndNode,
                incident,
                used);
            result.Add(chain);
        }

        return result;
    }

    private static int CountUnused(List<int> edgeIndices, bool[] used)
    {
        int count = 0;
        for (int i = 0; i < edgeIndices.Count; i++)
        {
            if (!used[edgeIndices[i]])
                count++;
        }

        return count;
    }

    private static int FirstUnused(List<int> edgeIndices, bool[] used)
    {
        for (int i = 0; i < edgeIndices.Count; i++)
        {
            if (!used[edgeIndices[i]])
                return edgeIndices[i];
        }

        return -1;
    }

    private static StitchedContour TraceChain(
        int seedEdge,
        int startAtNode,
        List<SampledCutEdge> openEdges,
        int[] edgeStartNode,
        int[] edgeEndNode,
        List<int>[] incident,
        bool[] used)
    {
        var sc = new StitchedContour();
        int currentNode = startAtNode;
        int currentEdge = seedEdge;

        while (currentEdge >= 0)
        {
            used[currentEdge] = true;
            SampledCutEdge e = openEdges[currentEdge];
            sc.OuterFaceIndices.Add(e.OuterFaceIndex);
            if (e.FromInnerWire)
                sc.FromInnerWire = true;

            bool forward = edgeStartNode[currentEdge] == currentNode;
            int nextNode = forward ? edgeEndNode[currentEdge] : edgeStartNode[currentEdge];

            AppendEdgePoints(sc.Points, e.Points, forward);

            currentNode = nextNode;
            if (currentNode == startAtNode)
            {
                sc.IsClosed = true;
                break;
            }

            currentEdge = PickNextEdge(currentNode, e, forward, openEdges, edgeStartNode, edgeEndNode, incident, used);
        }

        // Handle closed loop seam between last and first point.
        if (!sc.IsClosed && sc.Points.Count >= 3 &&
            sc.Points[0].PositionMm.DistanceTo(sc.Points[^1].PositionMm) <= StitchToleranceMm)
        {
            sc.IsClosed = true;
        }

        if (sc.IsClosed && sc.Points.Count >= 3)
        {
            ContourSamplePoint first = sc.Points[0];
            ContourSamplePoint last = sc.Points[^1];
            if (first.PositionMm.DistanceTo(last.PositionMm) <= StitchToleranceMm &&
                Vec3D.Dot(first.SurfaceNormal, last.SurfaceNormal) >= SharpCornerNormalCos &&
                Math.Abs(first.BevelAngleDeg - last.BevelAngleDeg) <= SharpBevelStepDeg)
            {
                sc.Points.RemoveAt(sc.Points.Count - 1);
            }

            RotateClosedLoopToCanonicalStart(sc);
        }

        return sc;
    }

    private static void AppendEdgePoints(
        List<ContourSamplePoint> target,
        ContourSamplePoint[] edgePts,
        bool forward)
    {
        int start = forward ? 0 : edgePts.Length - 1;
        int end = forward ? edgePts.Length : -1;
        int step = forward ? 1 : -1;

        for (int idx = start; idx != end; idx += step)
        {
            ContourSamplePoint pt = edgePts[idx];
            if (target.Count > 0)
            {
                ContourSamplePoint prev = target[^1];
                if (prev.PositionMm.DistanceTo(pt.PositionMm) <= StitchToleranceMm)
                {
                    // Deduplicate smooth joins; preserve coincident corner pair when surface normal or bevel
                    // jumps sharply so the rotary/bevel axes index cleanly right at the corner.
                    bool sameNormal = Vec3D.Dot(prev.SurfaceNormal, pt.SurfaceNormal) >= SharpCornerNormalCos;
                    bool sameBevel = Math.Abs(prev.BevelAngleDeg - pt.BevelAngleDeg) <= SharpBevelStepDeg;
                    if (sameNormal && sameBevel)
                        continue;
                }
            }

            target.Add(pt);
        }
    }

    private static int PickNextEdge(
        int atNode,
        SampledCutEdge prevEdge,
        bool prevForward,
        List<SampledCutEdge> openEdges,
        int[] edgeStartNode,
        int[] edgeEndNode,
        List<int>[] incident,
        bool[] used)
    {
        List<int> adjEdges = incident[atNode];
        int single = -1;
        int unusedCount = 0;
        for (int i = 0; i < adjEdges.Count; i++)
        {
            int cand = adjEdges[i];
            if (!used[cand])
            {
                single = cand;
                unusedCount++;
            }
        }

        if (unusedCount <= 1)
            return single;

        // Multi-branch junction tie-breaker: prefer smooth tangent continuation & same cut/outer face.
        Vec3D prevDir = prevForward
            ? (prevEdge.Points[^1].PositionMm - prevEdge.Points[^2].PositionMm).Normalized()
            : (prevEdge.Points[0].PositionMm - prevEdge.Points[1].PositionMm).Normalized();

        int bestEdge = -1;
        double bestScore = double.NegativeInfinity;

        for (int i = 0; i < adjEdges.Count; i++)
        {
            int candIdx = adjEdges[i];
            if (used[candIdx])
                continue;

            SampledCutEdge cand = openEdges[candIdx];
            bool candForward = edgeStartNode[candIdx] == atNode;
            Vec3D candDir = candForward
                ? (cand.Points[1].PositionMm - cand.Points[0].PositionMm).Normalized()
                : (cand.Points[^2].PositionMm - cand.Points[^1].PositionMm).Normalized();

            double score = Vec3D.Dot(prevDir, candDir);
            if (cand.CutFaceIndex == prevEdge.CutFaceIndex) score += 0.5;
            if (cand.OuterFaceIndex == prevEdge.OuterFaceIndex) score += 0.25;
            if (cand.FromInnerWire == prevEdge.FromInnerWire) score += 0.5;

            if (score > bestScore)
            {
                bestScore = score;
                bestEdge = candIdx;
            }
        }

        return bestEdge;
    }

    private static void RotateClosedLoopToCanonicalStart(StitchedContour sc)
    {
        int n = sc.Points.Count;
        if (n < 3)
            return;

        // Start on a clean non-coincident point near the top (+Z surface normal) so entry tangent is
        // always non-zero and rotary angle starts near 0° when possible.
        int bestIdx = -1;
        double bestScore = double.NegativeInfinity;

        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            if (sc.Points[i].PositionMm.DistanceTo(sc.Points[next].PositionMm) <= StitchToleranceMm)
                continue;

            double score = (sc.Points[i].SurfaceNormal.Z * 100.0) +
                           (sc.Points[i].PositionMm.Z * 0.1) -
                           (sc.Points[i].PositionMm.X * 1e-4);
            if (score > bestScore)
            {
                bestScore = score;
                bestIdx = i;
            }
        }

        if (bestIdx <= 0)
            return;

        var rotated = new List<ContourSamplePoint>(n);
        for (int i = 0; i < n; i++)
            rotated.Add(sc.Points[(bestIdx + i) % n]);
        sc.Points = rotated;
    }

    // ------------------------------------------------------------------ classification & metrics

    private static void FinalizeContourMetrics(StitchedContour sc)
    {
        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        double minZ = double.PositiveInfinity, maxZ = double.NegativeInfinity;
        double perimeter = 0.0;
        Vec3D weightedSum = Vec3D.Zero;
        double weightTotal = 0.0;

        int n = sc.Points.Count;
        for (int i = 0; i < n; i++)
        {
            Vec3D p = sc.Points[i].PositionMm;
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
            if (p.Z < minZ) minZ = p.Z;
            if (p.Z > maxZ) maxZ = p.Z;

            if (i + 1 < n)
            {
                Vec3D q = sc.Points[i + 1].PositionMm;
                double d = p.DistanceTo(q);
                perimeter += d;
                weightedSum += ((p + q) * 0.5) * d;
                weightTotal += d;
            }
        }

        if (sc.IsClosed && n >= 2)
        {
            Vec3D p = sc.Points[^1].PositionMm;
            Vec3D q = sc.Points[0].PositionMm;
            double d = p.DistanceTo(q);
            perimeter += d;
            weightedSum += ((p + q) * 0.5) * d;
            weightTotal += d;
        }

        sc.MinXMm = minX;
        sc.MaxXMm = maxX;
        sc.MinYMm = minY;
        sc.MaxYMm = maxY;
        sc.MinZMm = minZ;
        sc.MaxZMm = maxZ;
        sc.PerimeterMm = perimeter;
        sc.Centroid = weightTotal > 1e-9
            ? weightedSum * (1.0 / weightTotal)
            : n > 0
                ? sc.Points.Aggregate(Vec3D.Zero, (acc, pt) => acc + pt.PositionMm) * (1.0 / n)
                : Vec3D.Zero;
    }

    private static void ClassifyContour(
        StitchedContour sc,
        bool isClosedTube,
        FaceInfo[] faces,
        double solidMinX,
        double solidMaxX,
        double solidMidX)
    {
        if (isClosedTube)
        {
            // Topological invariant: a closed-tube end cut wraps 360° around the tube centreline (Y=0, Z=0).
            // Interior holes, slots, and cutouts NEVER enclose the tube centreline (winding = 0).
            bool wrapsTubeAxis = !sc.FromInnerWire && sc.IsClosed && WrapsAroundOriginYz(sc.Points);
            if (wrapsTubeAxis)
            {
                double midX = 0.5 * (sc.MinXMm + sc.MaxXMm);
                sc.Kind = midX < solidMidX ? ContourKind.EndCutLeft : ContourKind.EndCutRight;
                sc.IsOuterContour = true;
                return;
            }

            sc.IsOuterContour = false;
            sc.Kind = sc.IsClosed ? ClassifyInteriorClosedFeature(sc.Points) : ContourKind.InnerCutout;
            return;
        }

        // Open profile (Channel, Angle, I-Beam):
        // Closed loops are interior holes/slots/cutouts; open contours touching a host plate's axial
        // start or end are EndCutLeft / EndCutRight (even for coped I-beam flanges recessed from the web tip!).
        if (sc.IsClosed || sc.FromInnerWire)
        {
            sc.IsOuterContour = false;
            sc.Kind = sc.IsClosed ? ClassifyInteriorClosedFeature(sc.Points) : ContourKind.InnerCutout;
            return;
        }

        double hostMinX = double.PositiveInfinity;
        double hostMaxX = double.NegativeInfinity;
        foreach (int fi in sc.OuterFaceIndices)
        {
            if (fi >= 0 && fi < faces.Length)
            {
                if (faces[fi].MinX < hostMinX) hostMinX = faces[fi].MinX;
                if (faces[fi].MaxX > hostMaxX) hostMaxX = faces[fi].MaxX;
            }
        }

        if (!double.IsFinite(hostMinX)) hostMinX = solidMinX;
        if (!double.IsFinite(hostMaxX)) hostMaxX = solidMaxX;

        const double hostEndTolMm = 1.0;
        bool touchesLeftEnd = sc.MinXMm <= hostMinX + hostEndTolMm;
        bool touchesRightEnd = sc.MaxXMm >= hostMaxX - hostEndTolMm;

        if (touchesLeftEnd || touchesRightEnd)
        {
            double midX = 0.5 * (sc.MinXMm + sc.MaxXMm);
            if (touchesLeftEnd && !touchesRightEnd)
                sc.Kind = ContourKind.EndCutLeft;
            else if (touchesRightEnd && !touchesLeftEnd)
                sc.Kind = ContourKind.EndCutRight;
            else
                sc.Kind = midX < solidMidX ? ContourKind.EndCutLeft : ContourKind.EndCutRight;

            sc.IsOuterContour = true;
            return;
        }

        // Open contour strictly inside the bar (e.g. a mid-span flange notch).
        sc.IsOuterContour = false;
        sc.Kind = ContourKind.InnerCutout;
    }

    private static bool WrapsAroundOriginYz(List<ContourSamplePoint> points)
    {
        int n = points.Count;
        if (n < 3)
            return false;

        double totalAngle = 0.0;
        for (int i = 0; i < n; i++)
        {
            Vec3D a = points[i].PositionMm;
            Vec3D b = points[(i + 1) % n].PositionMm;
            double ra = Math.Sqrt((a.Y * a.Y) + (a.Z * a.Z));
            double rb = Math.Sqrt((b.Y * b.Y) + (b.Z * b.Z));
            if (ra < 1e-6 || rb < 1e-6)
                continue;

            double cross = (a.Y * b.Z) - (a.Z * b.Y);
            double dot = (a.Y * b.Y) + (a.Z * b.Z);
            totalAngle += Math.Atan2(cross, dot);
        }

        return Math.Abs(totalAngle) > Math.PI;
    }

    private static ContourKind ClassifyInteriorClosedFeature(List<ContourSamplePoint> points)
    {
        int n = points.Count;
        if (n < 3)
            return ContourKind.InnerCutout;

        // Compute arc-length-weighted centroid and mean surface normal.
        Vec3D centroid = Vec3D.Zero;
        Vec3D normalSum = Vec3D.Zero;
        double lenSum = 0.0;

        for (int i = 0; i < n; i++)
        {
            Vec3D a = points[i].PositionMm;
            Vec3D b = points[(i + 1) % n].PositionMm;
            double seg = a.DistanceTo(b);
            if (seg <= 1e-9)
                continue;

            centroid += ((a + b) * 0.5) * seg;
            normalSum += (points[i].SurfaceNormal + points[(i + 1) % n].SurfaceNormal) * (0.5 * seg);
            lenSum += seg;
        }

        if (lenSum <= 1e-6)
            return ContourKind.InnerCutout;

        centroid *= 1.0 / lenSum;
        Vec3D planeNormal = normalSum.Normalized();
        if (planeNormal.Length < 0.5)
            planeNormal = Vec3D.UnitZ;

        // Project onto local tangent plane perpendicular to planeNormal (flattens cylindrical-pipe holes
        // into true 2D circles/slots without saddle distortion).
        Vec3D tmp = Math.Abs(planeNormal.X) < 0.9 ? Vec3D.UnitX : Vec3D.UnitY;
        Vec3D uAxis = Vec3D.Cross(planeNormal, tmp).Normalized();
        Vec3D vAxis = Vec3D.Cross(planeNormal, uAxis).Normalized();

        var uv = new (double U, double V)[n];
        for (int i = 0; i < n; i++)
        {
            Vec3D d = points[i].PositionMm - centroid;
            uv[i] = (Vec3D.Dot(d, uAxis), Vec3D.Dot(d, vAxis));
        }

        // 2D polygon area, perimeter, and weighted covariance for principal axes.
        double signedArea2 = 0.0;
        double perim2D = 0.0;
        double covUU = 0.0, covUV = 0.0, covVV = 0.0;
        double rMin = double.PositiveInfinity, rMax = double.NegativeInfinity, rSum = 0.0;

        for (int i = 0; i < n; i++)
        {
            var p = uv[i];
            var q = uv[(i + 1) % n];
            signedArea2 += (p.U * q.V) - (q.U * p.V);
            double seg = Math.Sqrt(((q.U - p.U) * (q.U - p.U)) + ((q.V - p.V) * (q.V - p.V)));
            perim2D += seg;

            double mu = 0.5 * (p.U + q.U);
            double mv = 0.5 * (p.V + q.V);
            covUU += mu * mu * seg;
            covUV += mu * mv * seg;
            covVV += mv * mv * seg;

            double r = Math.Sqrt((p.U * p.U) + (p.V * p.V));
            if (r < rMin) rMin = r;
            if (r > rMax) rMax = r;
            rSum += r;
        }

        double area = 0.5 * Math.Abs(signedArea2);
        double rMean = rSum / n;

        if (perim2D > 1e-6 && rMean > 1e-6)
        {
            double circularity = (4.0 * Math.PI * area) / (perim2D * perim2D);
            double relRadialSpread = (rMax - rMin) / rMean;
            if (relRadialSpread <= 0.12 && circularity >= 0.90)
                return ContourKind.InnerHole;
        }

        // Principal-axis oriented bounding box for slot aspect ratio and convexity fill ratio.
        double theta = 0.5 * Math.Atan2(2.0 * covUV, covUU - covVV);
        double cosT = Math.Cos(theta);
        double sinT = Math.Sin(theta);

        double minA = double.PositiveInfinity, maxA = double.NegativeInfinity;
        double minB = double.PositiveInfinity, maxB = double.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            double pa = (uv[i].U * cosT) + (uv[i].V * sinT);
            double pb = (-uv[i].U * sinT) + (uv[i].V * cosT);
            if (pa < minA) minA = pa;
            if (pa > maxA) maxA = pa;
            if (pb < minB) minB = pb;
            if (pb > maxB) maxB = pb;
        }

        double spanA = maxA - minA;
        double spanB = maxB - minB;
        double major = Math.Max(spanA, spanB);
        double minor = Math.Min(spanA, spanB);

        if (minor > 1e-6)
        {
            double aspect = major / minor;
            double fillRatio = area / (major * minor);
            if (aspect >= 1.35 && fillRatio >= 0.72)
                return ContourKind.InnerSlot;
        }

        return ContourKind.InnerCutout;
    }

    private static int CompareContours(StitchedContour a, StitchedContour b)
    {
        static int GroupOrder(ContourKind kind) => kind switch
        {
            ContourKind.InnerHole => 0,
            ContourKind.InnerSlot => 1,
            ContourKind.InnerCutout => 2,
            ContourKind.EndCutLeft => 3,
            ContourKind.EndCutRight => 4,
            ContourKind.Cutoff => 5,
            _ => 6,
        };

        int cmp = GroupOrder(a.Kind).CompareTo(GroupOrder(b.Kind));
        if (cmp != 0) return cmp;

        if (a.IsOuterContour)
        {
            // Order multi-plate end cuts (e.g. I-beam top flange -> web -> bottom flange) top-to-bottom.
            cmp = b.MaxZMm.CompareTo(a.MaxZMm);
            if (cmp != 0) return cmp;
            cmp = a.MinXMm.CompareTo(b.MinXMm);
            if (cmp != 0) return cmp;
            return a.Centroid.Y.CompareTo(b.Centroid.Y);
        }

        cmp = a.MinXMm.CompareTo(b.MinXMm);
        if (cmp != 0) return cmp;
        cmp = b.Centroid.Z.CompareTo(a.Centroid.Z);
        if (cmp != 0) return cmp;
        return a.Centroid.Y.CompareTo(b.Centroid.Y);
    }

    private static ImmutableArray<ExtractedContour> AssignIdsAndValidate(
        List<StitchedContour> contours,
        string instanceId,
        ImmutableArray<string>.Builder warnings)
    {
        int holeIdx = 0, slotIdx = 0, cutoutIdx = 0;
        int leftTotal = contours.Count(c => c.Kind == ContourKind.EndCutLeft);
        int rightTotal = contours.Count(c => c.Kind == ContourKind.EndCutRight);
        int leftIdx = 0, rightIdx = 0;

        var builder = ImmutableArray.CreateBuilder<ExtractedContour>(contours.Count);

        foreach (StitchedContour sc in contours)
        {
            string id = sc.Kind switch
            {
                ContourKind.InnerHole => $"{instanceId}:inner-hole-{++holeIdx}",
                ContourKind.InnerSlot => $"{instanceId}:inner-slot-{++slotIdx}",
                ContourKind.InnerCutout => $"{instanceId}:inner-cutout-{++cutoutIdx}",
                ContourKind.EndCutLeft => leftTotal > 1
                    ? $"{instanceId}:end-left-{++leftIdx}"
                    : $"{instanceId}:end-left",
                ContourKind.EndCutRight => rightTotal > 1
                    ? $"{instanceId}:end-right-{++rightIdx}"
                    : $"{instanceId}:end-right",
                _ => $"{instanceId}:cutoff-{++cutoutIdx}",
            };

            var validPts = ImmutableArray.CreateBuilder<ContourSamplePoint>(sc.Points.Count);
            foreach (ContourSamplePoint pt in sc.Points)
            {
                if (!pt.PositionMm.IsFinite || !pt.SurfaceNormal.IsFinite ||
                    !pt.CutFaceNormal.IsFinite || !double.IsFinite(pt.BevelAngleDeg))
                {
                    warnings.Add($"{instanceId}: dropped non-finite sample point from contour '{id}'.");
                    continue;
                }

                Vec3D sn = pt.SurfaceNormal.Normalized();
                Vec3D cn = pt.CutFaceNormal.Normalized();
                if (sn.Length < 0.5 || cn.Length < 0.5)
                {
                    warnings.Add($"{instanceId}: dropped degenerate normal sample from contour '{id}'.");
                    continue;
                }

                validPts.Add(new ContourSamplePoint(pt.PositionMm, sn, cn, pt.BevelAngleDeg));
            }

            ImmutableArray<ContourSamplePoint> pts = validPts.MoveToImmutable();
            if ((sc.IsClosed && pts.Length < 3) || (!sc.IsClosed && pts.Length < 2))
            {
                warnings.Add($"{instanceId}: skipped degenerate contour '{id}' ({pts.Length} valid points).");
                continue;
            }

            if (!double.IsFinite(sc.MinXMm) || !double.IsFinite(sc.MaxXMm) ||
                !double.IsFinite(sc.PerimeterMm) || sc.PerimeterMm <= 0)
            {
                warnings.Add($"{instanceId}: skipped contour '{id}' with invalid metrics.");
                continue;
            }

            builder.Add(new ExtractedContour(
                ContourId: id,
                Kind: sc.Kind,
                IsClosed: sc.IsClosed,
                Points: pts,
                MinXMm: sc.MinXMm,
                MaxXMm: sc.MaxXMm,
                PerimeterMm: sc.PerimeterMm,
                IsOuterContour: sc.IsOuterContour));
        }

        return builder.MoveToImmutable();
    }
}
