using System.Collections.Immutable;
using OcctSharp;
using Argent.Domain;
using Argent.Geometry.Cad;
using Argent.Geometry.Diagnostics;
using Argent.Geometry.Mapping;

namespace Argent.Geometry.Recognition;

/// <summary>One 360-ray section scan (support widths) at a station.
/// <see cref="TransitionCounts"/> records the TRUE number of material transitions per ray
/// (capped at <c>CountCap</c>), so multi-interval sections (T-slot/sigma, cavities) and
/// no-hit rays are visible as evidence instead of silently collapsing into the
/// single-interval width model. Width semantics are unchanged.</summary>
public sealed record SectionScan(double[] OuterWidths, double[] InnerWidths, double StationMm)
{
    /// <summary>Count cap for per-ray material transitions (3+ reported as the cap): the
    /// profile gate only distinguishes "exactly 2" from anything else, and multi-interval
    /// rays stop counting at the cap so the scan cost stays bounded (sigma IGES exceeded
    /// the worker budget while counting every transition).</summary>
    public const int CountCap = 3;

    /// <summary>True per-ray transition counts (length Rays). Initialized to -1 when the
    /// caller did not collect counts.</summary>
    public int[] TransitionCounts { get; init; } = Array.Empty<int>();

    /// <summary>Rays that needed the fine-resolution re-scan (thin-sliver recovery).</summary>
    public int FineRescans { get; init; }
}

/// <summary>
/// Cross-section and end-cut recognition on a recovered solid. Ported from the validated
/// Phase-0.1 recognition (spike/Phase0.CadSpike/Spike.GeomRec.cs) with the product
/// adjustments the Phase-0.1 report documents: support-function widths w(theta)=r(theta)+r(theta+180)
/// (never 2r from the COM line - mitered ends shift the COM), surface-based planarity
/// before the 1e-3 vertex fallback, and end-cut candidates restricted to end regions.
/// Angles are normal-vs-stock-axis everywhere (CSV saw = 90 - normal lives at import edges
/// only). Sigma/T-slot recognition is deliberately NOT implemented: approved sigma
/// fixtures exist (45x45SigmaProfileFrame) and the multi-interval ray evidence shows the
/// single-interval width model cannot represent them - those parts are rejected with an
/// explicit review/measurement failure (see PartRecognizer.UnsupportedProfileReason),
/// never silently mapped to a rectangular tube.
/// </summary>
public static class SolidMeasurement
{
    private const int Rays = 360;

    // Phase 2A diagnosis only: which caller is driving TryFacePlane ("axis" / "ends").
    private static string FaceCtx = string.Empty;

    /// <summary>Axis = majority direction of cross products of non-parallel planar face normals, area weighted.</summary>
    public static (double X, double Y, double Z) DetectAxis(Shape solid, out double weight)
    {
        long tAxisFaces = Phase2ADiag.Ts();
        long axisFaces = 0;
        FaceCtx = "axis";
        var normals = new List<(double X, double Y, double Z, double Area)>();
        foreach (Shape face in solid.GetFaces())
        {
            axisFaces++;
            if (TryFacePlane(face, out var n, out double res, out double area) && res < 1e-4)
                normals.Add((n.X, n.Y, n.Z, area));
        }

        Phase2ADiag.Sub("axis.faceLoop(TryFacePlane per face)", tAxisFaces);
        Phase2ADiag.Count("axis.faces", axisFaces);
        Phase2ADiag.Count("axis.planarFaceNormals", normals.Count);
        long tAxisVotes = Phase2ADiag.Ts();
        var votes = new List<(double X, double Y, double Z, double W)>();
        for (int i = 0; i < normals.Count; i++)
        {
            for (int j = i + 1; j < normals.Count; j++)
            {
                double cx = normals[i].Y * normals[j].Z - normals[i].Z * normals[j].Y;
                double cy = normals[i].Z * normals[j].X - normals[i].X * normals[j].Z;
                double cz = normals[i].X * normals[j].Y - normals[i].Y * normals[j].X;
                double len = Math.Sqrt(cx * cx + cy * cy + cz * cz);
                if (len < 0.1) continue; // near-parallel normals: no axis info
                cx /= len; cy /= len; cz /= len;
                if (cx < -1e-9 || (Math.Abs(cx) <= 1e-9 && (cy < -1e-9 || (Math.Abs(cy) <= 1e-9 && cz < 0))))
                { cx = -cx; cy = -cy; cz = -cz; } // canonical sign

                int best = -1;
                for (int k = 0; k < votes.Count; k++)
                    if (votes[k].X * cx + votes[k].Y * cy + votes[k].Z * cz > 0.99995) { best = k; break; }
                double w = normals[i].Area * normals[j].Area;
                if (best >= 0)
                    votes[best] = (votes[best].X, votes[best].Y, votes[best].Z, votes[best].W + w);
                else
                    votes.Add((cx, cy, cz, w));
            }
        }

        Phase2ADiag.Sub("axis.voteLoop(managed pair loop)", tAxisVotes);
        if (votes.Count == 0)
        {
            // Zero planar votes (e.g. a pure cylindrical pipe: face normals vary, pair
            // crosses cancel - evidence: 32x2 pipe fixture measured voteWeight=0 and lost
            // its true length). Fallback: the principal direction of the vertex cloud.
            // (A world-axis bounding-box fallback was tried and removed: on arbitrarily
            // rotated copies it measured 27-35 degrees off the true axis.)
            weight = 0;
            return PrincipalDirection(solid);
        }

        var win = votes.OrderByDescending(v => v.W).First();

        // Extent cross-check (evidence: IGES 32x2 pipe - V-miter end-face normals cross to
        // a direction PERPENDICULAR to the true axis with area^2 weight and won the vote;
        // the measured "length" collapsed to the 32 mm diameter). For linear stock the
        // axis is the direction of maximum extent; a vote axis that measures SHORTER than
        // the principal direction is not the stock axis.
        var voteAxis = (X: win.X, Y: win.Y, Z: win.Z);
        long tAxisExt = Phase2ADiag.Ts();
        double voteExtent = ProjectedExtent(solid, voteAxis);
        var dominant = PrincipalDirection(solid);
        double dominantExtent = ProjectedExtent(solid, dominant);
        Phase2ADiag.Sub("axis.extentCrossCheck(ProjectedExtent x2 + PrincipalDirection)", tAxisExt);
        weight = win.W;
        // Gross-error override only: a vote axis that is merely marginally shorter than the
        // principal direction (a mitered part's vertex cloud skews it by ~0.1%) must be
        // KEPT - swapping it tilted the axis by ~0.02-0.12 degrees and shifted the measured end
        // angles (P3 45.000 -> 45.016, P7 45.000 -> 45.118). The override exists for the
        // gross votes (IGES V-miter pipe: vote extent 32 mm vs true 682 mm, a 21x miss).
        if (dominantExtent > voteExtent * 1.05)
            return dominant;

        return voteAxis;
    }

    /// <summary>Extent of the solid's vertices projected on a unit direction.</summary>
    private static double ProjectedExtent(Shape solid, (double X, double Y, double Z) dir)
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (Shape vertex in solid.GetSubShapes(ShapeKind.Vertex))
        {
            var p = VertexPoint(vertex);
            double t = p.X * dir.X + p.Y * dir.Y + p.Z * dir.Z;
            if (t < lo) lo = t;
            if (t > hi) hi = t;
        }

        return double.IsFinite(lo) && double.IsFinite(hi) ? hi - lo : 0;
    }

    /// <summary>Vertex-only stations (kept for evidence/diagnostics - see
    /// <see cref="Stations"/> for why vertices alone are not sufficient).</summary>
    public static (double TMin, double TMax) VertexStations(Shape solid, (double X, double Y, double Z) axis)
    {
        double tMin = double.MaxValue, tMax = double.MinValue;
        foreach (Shape vertex in solid.GetSubShapes(ShapeKind.Vertex))
        {
            var p = VertexPoint(vertex);
            double t = p.X * axis.X + p.Y * axis.Y + p.Z * axis.Z;
            tMin = Math.Min(tMin, t);
            tMax = Math.Max(tMax, t);
        }

        return (tMin, tMax);
    }

    /// <summary>
    /// Axial stations along the stock axis, from vertices AND sampled edge curves.
    ///
    /// <para><b>Why edges too (correction pass).</b> A trimmed end face can carry too few
    /// or degenerate vertices, and the true axial extremes of a mitered end lie in the
    /// INTERIOR of its boundary ellipse, not at its seam vertex. Evidence: the 32x2 pipe
    /// P1 STEP export measured a 650.000 mm span while the SAME part's IGES export (whose
    /// end faces carry 256 tessellation vertices) measured 682.000 mm - the cutting-list
    /// length. Vertex-only extrema are therefore not a sufficient geometric-extrema
    /// method for curved cuts.</para>
    /// </summary>
    public static (double TMin, double TMax) Stations(Shape solid, (double X, double Y, double Z) axis)
    {
        var (tMin, tMax) = VertexStations(solid, axis);
        double lo = tMin, hi = tMax;
        foreach (Shape edge in solid.GetSubShapes(ShapeKind.Edge))
        {
            var samples = new List<(double X, double Y, double Z)>();
            long tEdge = Phase2ADiag.Ts();
            EdgeSamples(edge, 16, samples);
            Phase2ADiag.Sub("stations.EdgeSamples(GetEdgeCurveSnapshot + EvaluateEdge per sample)", tEdge);
            Phase2ADiag.Count("stations.edges");
            Phase2ADiag.Count("stations.samples", samples.Count);
            foreach (var p in samples)
            {
                double t = p.X * axis.X + p.Y * axis.Y + p.Z * axis.Z;
                lo = Math.Min(lo, t);
                hi = Math.Max(hi, t);
            }
        }

        return (lo, hi);
    }

    /// <summary>
    /// Bounded multi-interval probe. A single-interval tube shows at most two material
    /// transitions on every ray, so one ray with more than two proves the single-interval width
    /// model cannot represent the section. Stops at the first such ray.
    ///
    /// <para><b>96 rays, not 24.</b> The first version used 24 rays 15° apart, which missed the
    /// T-slot on P2 of the sigma fixture entirely (probe returned false, so the part fell through
    /// to the 360-ray scan: ~190 s per station). A slot subtends a small arc, so the probe needs
    /// to be dense relative to it. 96 rays (3.75°) costs ~7 s on a 257-face solid and detects the
    /// slot on both sigma parts.</para>
    /// </summary>
    public static bool HasMultipleMaterialIntervals(
        Shape solid, GpPoint ctr, (double X, double Y, double Z) axis, int probeRays = 96)
    {
        var u = Orthonormal(axis);
        var v = Cross(axis, u);
        using var cls = new PointClassifier(solid);
        for (int i = 0; i < probeRays; i++)
        {
            double th = i * 2 * Math.PI / probeRays;
            double dirX = Math.Cos(th) * u.X + Math.Sin(th) * v.X;
            double dirY = Math.Cos(th) * u.Y + Math.Sin(th) * v.Y;
            double dirZ = Math.Cos(th) * u.Z + Math.Sin(th) * v.Z;
            RayTransitions(cls, ctr, dirX, dirY, dirZ, 60.0, out int totalTransitions);
            if (totalTransitions > 2) return true;
        }

        return false;
    }

    /// <summary>
    /// 360 classifier rays in the plane perpendicular to the axis at the given station;
    /// returns outer and inner support radii per ray.
    /// </summary>
    public static SectionScan ScanSection(Shape solid, GpPoint ctr, (double X, double Y, double Z) axis, double stationMm)
    {
        var u = Orthonormal(axis);
        var v = Cross(axis, u);
        long tCls = Phase2ADiag.Ts();
        // ONE construction per solid. Building the plan dominates the cost, so it is hoisted
        // out of the 360-ray loop (P0: 100 classify calls = 2 ms once built).
        var cls = new PointClassifier(solid);
        Phase2ADiag.BeginClassifier("ScanSection", tCls);
        var outer = new double[Rays];
        var inner = new double[Rays];
        var counts = new int[Rays];
        int fineRescans = 0;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            for (int i = 0; i < Rays; i++)
            {
                double th = i * 2 * Math.PI / Rays;
                double dirX = Math.Cos(th) * u.X + Math.Sin(th) * v.X;
                double dirY = Math.Cos(th) * u.Y + Math.Sin(th) * v.Y;
                double dirZ = Math.Cos(th) * u.Z + Math.Sin(th) * v.Z;
                var tr = RayTransitions(cls, ctr, dirX, dirY, dirZ, 60.0, out int totalTransitions);
                // Thin-sliver recovery (evidence: 32x2 pipe fixture - near-tangent rays cross a
                // wall sliver thinner than the 1 mm march step and were skipped entirely, giving
                // [0]=54 [1]=8 rays of sentinel garbage). Rays that found fewer than two
                // boundaries are re-scanned at fine resolution; good rays are untouched.
                if (totalTransitions < 2)
                {
                    fineRescans++;
                    var fine = RayTransitionsFine(cls, ctr, dirX, dirY, dirZ, 60.0, out int fineCount);
                    if (fineCount > totalTransitions)
                    {
                        tr = fine;
                        totalTransitions = fineCount;
                    }
                }

                counts[i] = totalTransitions;
                if (tr.Count == 0) { inner[i] = 60; outer[i] = 60; }
                else
                {
                    bool startsIn = InMaterial(cls, ctr, dirX, dirY, dirZ, 0.0, ClsKind.OriginState);
                    if (startsIn) { inner[i] = 0; outer[i] = tr[0]; } // solid profile
                    else { inner[i] = tr.Count >= 1 ? tr[0] : 60; outer[i] = tr.Count >= 2 ? tr[1] : 60; }
                }

                // Bounded progress diagnostic (6 lines per scan): the coped-pipe workload spends
                // all of its time inside this loop, and the per-ray cost decides whether the
                // bottleneck is the classifier itself or the thin-sliver refinement.
                if ((i + 1) % 60 == 0)
                    Console.Error.WriteLine($"[phase] scan progress rays={i + 1}/{Rays} fine={fineRescans} " +
                        $"elapsed={stopwatch.ElapsedMilliseconds}ms");
            }
        }
        finally
        {
            Phase2ADiag.EndClassifier();
            cls.Dispose();
        }

        Phase2ADiag.Count("scan.rays", Rays);
        Phase2ADiag.Count("scan.fineRescans", fineRescans);
        return new SectionScan(outer, inner, stationMm) { TransitionCounts = counts, FineRescans = fineRescans };
    }

    /// <summary>
    /// Family + dimensions from support widths (validated rule): ROUND when the outer
    /// width is rotationally constant (+/-2%), otherwise the two perpendicular minima are
    /// the profile axes; SQUARE vs RECT by |d1 - d2| &lt;= 0.5 mm.
    /// </summary>
    public static SectionObservation ClassifySection(SectionScan scan)
    {
        double[] wOut = new double[Rays], wIn = new double[Rays];
        for (int i = 0; i < Rays; i++)
        {
            int opp = (i + Rays / 2) % Rays;
            wOut[i] = scan.OuterWidths[i] + scan.OuterWidths[opp];
            wIn[i] = scan.InnerWidths[i] + scan.InnerWidths[opp];
        }

        double maxW = wOut.Max(), minW = wOut.Min();
        bool round = (maxW - minW) / Math.Max(maxW, 1e-9) < 0.02;
        double profileAngle = 0;
        string family;
        double d1, d2, wall1, wall2;
        if (round)
        {
            family = "ROUND";
            d1 = d2 = wOut.Average();
            wall1 = wall2 = (wOut.Average() - wIn.Average()) / 2;
        }
        else
        {
            int i1 = Array.IndexOf(wOut, minW);
            double best2 = double.MaxValue;
            int j1 = 0;
            for (int j = 0; j < Rays; j++)
            {
                double dot = Math.Cos((j - i1) * 2 * Math.PI / Rays);
                if (Math.Abs(dot) > 0.05) continue; // want perpendicular
                if (wOut[j] < best2) { best2 = wOut[j]; j1 = j; }
            }

            d1 = wOut[i1]; d2 = wOut[j1];
            wall1 = (wOut[i1] - wIn[i1]) / 2; wall2 = (wOut[j1] - wIn[j1]) / 2;
            family = Math.Abs(d1 - d2) <= 0.5 ? "SQUARE" : "RECT";
            // The ONE rule: sample index -> degrees -> flipped by 180 above 90. Shared with the
            // parametric export section (Argent.Domain.SectionProfileAngle) so the two paths
            // cannot drift; i1 is still found here because minW also feeds the round gate above
            // and d1/d2 below.
            profileAngle = SectionProfileAngle.FromMinimumIndex(i1, Rays);
        }

        return new SectionObservation(family, d1, d2, wall1, wall2, profileAngle,
            wOut, wIn, scan.StationMm);
    }

    /// <summary>
    /// End-cut analysis: cut faces in the end regions, then per-end classification.
    /// <para>Each candidate carries its fitted plane <b>as a plane</b> - the face normal and the
    /// plane offset <c>d = n.centroid</c> - so the winning cluster's cut plane can be solved
    /// against the measured section contour (<see cref="EndProfileBuilder"/>) instead of being
    /// discarded after the angle is computed.</para>
    /// </summary>
    /// <param name="sectionOuterWidths">The measured section's 360 outer support WIDTHS
    /// (<c>SectionObservation.OuterWidths</c> / <c>ParametricSection.OuterWidthsMm</c>). They are
    /// converted once to support radii here; a null/short/malformed array is not repaired - the
    /// ends then classify exactly as before with <c>ProfileKind = "UNMEASURED"</c>.</param>
    public static (EndObservation A, EndObservation B) AnalyzeEnds(
        Shape solid, (double X, double Y, double Z) axis, double tMin, double tMax,
        IReadOnlyList<double>? sectionOuterWidths = null,
        SectionContour? referenceContour = null)
    {
        double span = tMax - tMin;
        var facesA = new List<((double X, double Y, double Z) Normal, double AngleDeg, double Area, bool Planar, double Residual, (double X, double Y, double Z) Centroid, double OffsetMm, Shape? Face)>();
        var facesB = new List<((double X, double Y, double Z) Normal, double AngleDeg, double Area, bool Planar, double Residual, (double X, double Y, double Z) Centroid, double OffsetMm, Shape? Face)>();

        FaceCtx = "ends";
        long endFaces = 0, endCandidates = 0;
        foreach (Shape f in solid.GetFaces())
        {
            endFaces++;
            long tSpEnd = Phase2ADiag.Ts();
            // Area inspection needs a FACE (it rejects solids), and its centre of mass is the
            // face's own centroid - the end-region test and the plane offset both read it.
            ShapeInspectionProperties props = f.InspectProperties(InspectionPropertyKind.Area);
            GpPoint c = props.CenterOfMass;
            Phase2ADiag.Sub("ends.InspectProperties(Area)+CenterOfMass(per face)", tSpEnd);
            double t = c.X * axis.X + c.Y * axis.Y + c.Z * axis.Z;
            // end-cut faces must lie in an END region - mid-part faces are not cut candidates
            bool nearA = t <= tMin + 0.25 * span;
            bool nearB = t >= tMax - 0.25 * span;
            if (nearA || nearB)
            {
                endCandidates++;
                long tTfp = Phase2ADiag.Ts();
                bool facePlaneOk = TryFacePlane(f, out var n, out double res, out double area);
                Phase2ADiag.Sub("ends.TryFacePlane(near-end faces)", tTfp);

                // SURFACE TYPE is a strong signal but NOT portable: the same Ø32 pipe is
                // Cylinder+Plane in STEP and SurfaceOfRevolution+BSplineSurface in IGES.
                // So `Planar` is admitted from EITHER a true Plane surface OR a flat fit
                // (residual below the flatness gate). The distinction still decides which
                // measurement is honest: a planar end (either proof) is solved analytically,
                // everything else is sampled from its own surface.
                long tFsp = Phase2ADiag.Ts();
                bool surfacePlane = FaceSurfacePlane(f, out var sn, out double sres, out _);
                Phase2ADiag.Sub("ends.FaceSurfacePlane(near-end faces)", tFsp);
                if (surfacePlane && Norm(sn) > 0.5) { n = sn; res = sres; }

                bool planar = surfacePlane || res <= FlatFitResidualMm;
                bool admitted = false;
                double dot = Math.Abs(n.X * axis.X + n.Y * axis.Y + n.Z * axis.Z);
                if (facePlaneOk && dot >= 0.05) // not parallel to the axis -> cut-face candidate
                {
                    double ang = Math.Acos(Math.Min(1, dot)) * 180 / Math.PI;
                    var centroid = (c.X, c.Y, c.Z);
                    // d = n.c is the plane's offset THROUGH the face's own centroid.
                    // `Planar` is the SURFACE-derived answer (or a flat fit), never the old
                    // unconditional `true`: a cope patch is a curved surface, so its end is
                    // measured from the patch surface. A fitted plane through a saddle's patches
                    // lands ~11.5 mm inside the material (P3: derived 813.587 vs real 790.569).
                    var cf = (n, ang, area, planar, res, centroid,
                              n.X * centroid.X + n.Y * centroid.Y + n.Z * centroid.Z,
                              (Shape?)f);
                    AddCutFace(nearA, nearB, t, tMin, tMax, facesA, facesB, cf);
                    admitted = true;
                }

                if (!admitted)
                {
                    // Last admission path: a face that cannot be plane-fitted (a cope's cylinder
                    // patch) but IS localised at an end. A cut face is a small feature; a body's
                    // lateral wall runs the whole part and must never be admitted here.
                    double extent = FaceAxialSpan(f, axis, out bool spanned);
                    if (spanned && extent < 0.5 * span)
                    {
                        var centroid = (c.X, c.Y, c.Z);
                        double ang = Math.Acos(Math.Min(1, dot)) * 180 / Math.PI;
                        if (!double.IsFinite(ang)) ang = 89.5;
                        // Not planar by construction. The normal is the fit's (evidence only);
                        // the profile comes from the patch SURFACE.
                        var cf = (n, Math.Min(ang, 89.999), area, false, res, centroid,
                                  n.X * centroid.X + n.Y * centroid.Y + n.Z * centroid.Z,
                                  (Shape?)f);
                        AddCutFace(nearA, nearB, t, tMin, tMax, facesA, facesB, cf);
                    }
                }
            }
        }

        Phase2ADiag.Count("ends.faces", endFaces);
        Phase2ADiag.Count("ends.nearEndFacesTried", endCandidates);
        facesA = FilterInteriorFeaturesFromEnd(solid, facesA, axis, tMin, tMax, isLeftEnd: true, referenceContour);
        facesB = FilterInteriorFeaturesFromEnd(solid, facesB, axis, tMin, tMax, isLeftEnd: false, referenceContour);
        double[]? outerRadii = ToSupportRadii(sectionOuterWidths);
        return (ClassifyEnd(solid, facesA, axis, outerRadii, tMin, isLeftEnd: true),
                ClassifyEnd(solid, facesB, axis, outerRadii, tMax, isLeftEnd: false));
    }

    private static List<((double X, double Y, double Z) Normal, double AngleDeg, double Area, bool Planar, double Residual, (double X, double Y, double Z) Centroid, double OffsetMm, Shape? Face)>
        FilterInteriorFeaturesFromEnd(
            Shape solid,
            List<((double X, double Y, double Z) Normal, double AngleDeg, double Area, bool Planar, double Residual, (double X, double Y, double Z) Centroid, double OffsetMm, Shape? Face)> faces,
            (double X, double Y, double Z) axis,
            double tMin,
            double tMax,
            bool isLeftEnd,
            SectionContour? referenceContour)
    {
        if (faces.Count <= 1)
            return faces;

        const double frontierTolMm = 0.5;
        double span = tMax - tMin;
        if (!double.IsFinite(span) || span <= frontierTolMm * 2)
            return faces;

        var intervals = new (double Min, double Max)[faces.Count];
        for (int i = 0; i < faces.Count; i++)
        {
            if (faces[i].Face is not Shape faceShape
                || !TryFaceAxialInterval(faceShape, axis, out double fMin, out double fMax))
            {
                return faces;
            }

            intervals[i] = (fMin, fMax);
        }

        var inFrontier = new bool[faces.Count];
        int frontierCount = 0;
        double frontierRawEdge = isLeftEnd ? tMin : tMax;
        double frontierLimit = isLeftEnd ? tMin + frontierTolMm : tMax - frontierTolMm;

        bool grew;
        do
        {
            grew = false;
            for (int i = 0; i < faces.Count; i++)
            {
                if (inFrontier[i])
                    continue;

                bool touches = isLeftEnd
                    ? intervals[i].Min <= frontierLimit
                    : intervals[i].Max >= frontierLimit;
                if (!touches)
                    continue;

                inFrontier[i] = true;
                frontierCount++;
                grew = true;

                if (isLeftEnd)
                {
                    if (intervals[i].Max > frontierRawEdge)
                    {
                        frontierRawEdge = intervals[i].Max;
                        frontierLimit = frontierRawEdge + frontierTolMm;
                    }
                }
                else
                {
                    if (intervals[i].Min < frontierRawEdge)
                    {
                        frontierRawEdge = intervals[i].Min;
                        frontierLimit = frontierRawEdge - frontierTolMm;
                    }
                }
            }
        }
        while (grew);

        if (frontierCount == 0 || frontierCount == faces.Count)
            return faces;

        double nearestExtraEdge = isLeftEnd ? double.PositiveInfinity : double.NegativeInfinity;
        for (int i = 0; i < faces.Count; i++)
        {
            if (inFrontier[i])
                continue;

            if (isLeftEnd)
                nearestExtraEdge = Math.Min(nearestExtraEdge, intervals[i].Min);
            else
                nearestExtraEdge = Math.Max(nearestExtraEdge, intervals[i].Max);
        }

        double gap = isLeftEnd
            ? nearestExtraEdge - frontierRawEdge
            : frontierRawEdge - nearestExtraEdge;
        if (!double.IsFinite(gap) || gap <= frontierTolMm)
            return faces;

        double probeT = isLeftEnd
            ? frontierRawEdge + Math.Min(1.0, 0.5 * gap)
            : frontierRawEdge - Math.Min(1.0, 0.5 * gap);

        if (!TryResolveReferenceSection(solid, axis, tMin, span, referenceContour, out SectionSignature refSig))
            return faces;

        if (!IsEndSectionIntact(solid, axis, probeT, refSig))
            return faces;

        var filtered = new List<((double X, double Y, double Z) Normal, double AngleDeg, double Area, bool Planar, double Residual, (double X, double Y, double Z) Centroid, double OffsetMm, Shape? Face)>(frontierCount);
        for (int i = 0; i < faces.Count; i++)
        {
            if (inFrontier[i])
                filtered.Add(faces[i]);
        }

        return filtered;
    }

    /// <summary>
    /// Measures the uninterrupted clean raw-stock span inward from each end (<c>tMin</c> and <c>tMax</c>)
    /// before any non-raw-stock feature (hole, slot, window, notch, chamfer, miter/cope face) begins.
    ///
    /// <para><b>Fail-closed contract.</b> A non-square end immediately yields <c>0</c>. Any face outside
    /// the square end planes whose surface normal has a non-zero component along the stock axis (or whose
    /// surface cannot be evaluated) is treated as a feature boundary restricting both spans. When a square
    /// end has interior features (<c>0 &lt; cleanSpan &lt; span</c>), an end-integrity cross-section cut
    /// just inside that square end guards against end notches/slits/cutouts reaching the end plane. Any
    /// unexpected measurement failure returns <c>(null, null)</c> so the part is never placed into the
    /// clamp zone.</para>
    /// </summary>
    public static (double? LeftCleanSpanMm, double? RightCleanSpanMm) MeasureEndCleanSpans(
        Shape solid,
        (double X, double Y, double Z) axis,
        double tMin,
        double tMax,
        EndObservation? endA,
        EndObservation? endB,
        SectionContour? referenceContour = null)
    {
        if (!double.IsFinite(tMin) || !double.IsFinite(tMax) || tMax <= tMin)
            return (null, null);

        double span = tMax - tMin;
        bool leftSquare = string.Equals(endA?.Kind, "SQUARE", StringComparison.Ordinal);
        bool rightSquare = string.Equals(endB?.Kind, "SQUARE", StringComparison.Ordinal);
        if (!leftSquare && !rightSquare)
            return (0.0, 0.0);

        const double endTolMm = 0.25;
        const double lateralAxisDotLimit = 0.02;

        try
        {
            double firstFeatureT = tMax;
            double lastFeatureT = tMin;
            bool anyFeature = false;

            foreach (Shape face in solid.GetFaces())
            {
                if (!TryFaceAxialInterval(face, axis, out double fMin, out double fMax))
                    return (null, null);

                // Faces lying entirely on either square end plane are the stock caps, not interior features.
                if (fMax <= tMin + endTolMm || fMin >= tMax - endTolMm)
                    continue;

                if (IsPureLateralBodyFace(face, axis, lateralAxisDotLimit))
                    continue;

                anyFeature = true;
                if (fMax > tMin + endTolMm)
                    firstFeatureT = Math.Min(firstFeatureT, Math.Max(tMin, fMin));
                if (fMin < tMax - endTolMm)
                    lastFeatureT = Math.Max(lastFeatureT, Math.Min(tMax, fMax));
            }

            double leftClean = leftSquare
                ? Math.Clamp(firstFeatureT - tMin, 0.0, span)
                : 0.0;
            double rightClean = rightSquare
                ? Math.Clamp(tMax - lastFeatureT, 0.0, span)
                : 0.0;

            if (anyFeature && (leftClean > endTolMm || rightClean > endTolMm))
            {
                if (!TryResolveReferenceSection(solid, axis, tMin, span, referenceContour, out SectionSignature refSig))
                    return (null, null);

                if (leftClean > endTolMm)
                {
                    double probeT = tMin + Math.Min(1.0, 0.25 * leftClean);
                    if (!IsEndSectionIntact(solid, axis, probeT, refSig))
                        leftClean = 0.0;
                }

                if (rightClean > endTolMm)
                {
                    double probeT = tMax - Math.Min(1.0, 0.25 * rightClean);
                    if (!IsEndSectionIntact(solid, axis, probeT, refSig))
                        rightClean = 0.0;
                }
            }

            return (Math.Round(leftClean, 3), Math.Round(rightClean, 3));
        }
        catch (NativeEnvironmentException)
        {
            throw;
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    private static bool TryFaceAxialInterval(
        Shape face,
        (double X, double Y, double Z) axis,
        out double fMin,
        out double fMax)
    {
        fMin = double.PositiveInfinity;
        fMax = double.NegativeInfinity;

        foreach (Shape vertex in face.GetSubShapes(ShapeKind.Vertex))
        {
            var p = VertexPoint(vertex);
            double t = p.X * axis.X + p.Y * axis.Y + p.Z * axis.Z;
            if (!double.IsFinite(t)) continue;
            if (t < fMin) fMin = t;
            if (t > fMax) fMax = t;
        }

        var pts = new List<(double X, double Y, double Z)>(36);
        foreach (Shape edge in face.GetSubShapes(ShapeKind.Edge))
        {
            pts.Clear();
            EdgeSamples(edge, 32, pts);
            foreach (var p in pts)
            {
                double t = p.X * axis.X + p.Y * axis.Y + p.Z * axis.Z;
                if (!double.IsFinite(t)) continue;
                if (t < fMin) fMin = t;
                if (t > fMax) fMax = t;
            }
        }

        return double.IsFinite(fMin) && double.IsFinite(fMax) && fMax >= fMin;
    }

    private static bool IsPureLateralBodyFace(
        Shape face,
        (double X, double Y, double Z) axis,
        double lateralAxisDotLimit)
    {
        try
        {
            FaceSurfaceSnapshot snap = face.GetFaceSurfaceSnapshot();
            double u0 = snap.FirstUParameter, u1 = snap.LastUParameter;
            double v0 = snap.FirstVParameter, v1 = snap.LastVParameter;
            if (double.IsFinite(u0) && double.IsFinite(u1) && double.IsFinite(v0) && double.IsFinite(v1))
            {
                int evaluated = 0;
                for (int i = 0; i < 3; i++)
                {
                    double u = u0 + (u1 - u0) * (0.15 + 0.35 * i);
                    for (int j = 0; j < 3; j++)
                    {
                        double v = v0 + (v1 - v0) * (0.15 + 0.35 * j);
                        SurfaceEvaluation eval = face.EvaluateFace(u, v);
                        var n = (eval.Normal.X, eval.Normal.Y, eval.Normal.Z);
                        double len = Norm(n);
                        if (!double.IsFinite(len) || len < 1e-9)
                            continue;
                        evaluated++;
                        double dot = Math.Abs((n.Item1 * axis.X + n.Item2 * axis.Y + n.Item3 * axis.Z) / len);
                        if (dot > lateralAxisDotLimit)
                            return false;
                    }
                }

                if (evaluated > 0)
                    return true;
            }
        }
        catch (NativeEnvironmentException)
        {
            throw;
        }
        catch (Exception)
        {
            // Fall through to planar face check below.
        }

        return TryFacePlane(face, out var planeNormal, out double residual, out _)
               && residual <= FlatFitResidualMm
               && Math.Abs(planeNormal.X * axis.X + planeNormal.Y * axis.Y + planeNormal.Z * axis.Z) <= lateralAxisDotLimit;
    }

    private readonly record struct SectionSignature(
        int Loops,
        double NetAreaMm2,
        double TotalPerimeterMm,
        double SpanUMm,
        double SpanVMm);

    private static bool TryResolveReferenceSection(
        Shape solid,
        (double X, double Y, double Z) axis,
        double tMin,
        double span,
        SectionContour? referenceContour,
        out SectionSignature signature)
    {
        if (referenceContour is not null && TryBuildSectionSignature(referenceContour, out signature))
            return true;

        return TryMeasureReferenceSection(solid, axis, tMin, span, out signature);
    }

    private static bool TryMeasureReferenceSection(
        Shape solid,
        (double X, double Y, double Z) axis,
        double tMin,
        double span,
        out SectionSignature signature)
    {
        signature = default;
        bool found = false;

        foreach (double frac in new[] { 0.5, 0.4, 0.6, 0.3, 0.7 })
        {
            if (!ContourSectionReader.TryRead(solid, axis, tMin + frac * span, out SectionContour? contour, out _)
                || contour is null
                || !TryBuildSectionSignature(contour, out SectionSignature candidate))
            {
                continue;
            }

            if (!found || candidate.NetAreaMm2 > signature.NetAreaMm2)
            {
                found = true;
                signature = candidate;
            }
        }

        return found;
    }

    private static bool IsEndSectionIntact(
        Shape solid,
        (double X, double Y, double Z) axis,
        double probeT,
        in SectionSignature reference)
    {
        if (!ContourSectionReader.TryRead(solid, axis, probeT, out SectionContour? probe, out _)
            || probe is null
            || !TryBuildSectionSignature(probe, out SectionSignature probeSig))
        {
            return false;
        }

        if (probeSig.Loops != reference.Loops)
            return false;

        double areaTol = Math.Max(0.5, reference.NetAreaMm2 * 0.005);
        if (Math.Abs(probeSig.NetAreaMm2 - reference.NetAreaMm2) > areaTol)
            return false;

        // Narrow longitudinal slits/notches on open profiles can remove <1% area while adding
        // perimeter or trimming outer U/V extents.
        double perimTol = Math.Max(0.5, reference.TotalPerimeterMm * 0.005);
        if (Math.Abs(probeSig.TotalPerimeterMm - reference.TotalPerimeterMm) > perimTol)
            return false;

        if (Math.Abs(probeSig.SpanUMm - reference.SpanUMm) > 0.3
            || Math.Abs(probeSig.SpanVMm - reference.SpanVMm) > 0.3)
        {
            return false;
        }

        return true;
    }

    private static bool TryBuildSectionSignature(SectionContour contour, out SectionSignature signature)
    {
        signature = default;
        if (contour.Loops.IsDefaultOrEmpty)
            return false;

        double area = 0;
        double perimeter = 0;
        double minU = double.PositiveInfinity, maxU = double.NegativeInfinity;
        double minV = double.PositiveInfinity, maxV = double.NegativeInfinity;

        foreach (ContourLoop loop in contour.Loops)
        {
            if (loop.Points.IsDefaultOrEmpty || loop.Points.Length < 3)
                return false;

            double a = Math.Abs(SectionContourMath.SignedArea(loop));
            area += loop.IsOuter ? a : -a;

            ImmutableArray<(double U, double V)> pts = loop.Points;
            for (int i = 0; i < pts.Length; i++)
            {
                var p = pts[i];
                var q = pts[(i + 1) % pts.Length];
                double du = q.U - p.U;
                double dv = q.V - p.V;
                perimeter += Math.Sqrt(du * du + dv * dv);

                if (p.U < minU) minU = p.U;
                if (p.U > maxU) maxU = p.U;
                if (p.V < minV) minV = p.V;
                if (p.V > maxV) maxV = p.V;
            }
        }

        if (!double.IsFinite(area) || area <= 0
            || !double.IsFinite(perimeter) || perimeter <= 0
            || !double.IsFinite(minU) || !double.IsFinite(maxU)
            || !double.IsFinite(minV) || !double.IsFinite(maxV))
        {
            return false;
        }

        signature = new SectionSignature(
            contour.Loops.Length,
            area,
            perimeter,
            maxU - minU,
            maxV - minV);
        return true;
    }

    /// <summary>
    /// The section scan stores support WIDTHS - <c>w(theta) = rho(theta) + rho(theta+180)</c>, a
    /// 32 tube measures 32 (see <c>ParametricSection.BuildProfile</c> / <c>ScanSection</c>). The
    /// cut-plane solve needs the support RADIUS rho(theta), and for a centrally symmetric
    /// tube/pipe section (round, square, rect - every family this measurement accepts) w = 2rho,
    /// so the conversion is one halving, done here and nowhere else.
    /// <para>Returns null (no profile, classification unchanged) when the array cannot be trusted:
    /// absence is evidence, not something to patch with a guessed contour.</para>
    /// </summary>
    private static double[]? ToSupportRadii(IReadOnlyList<double>? sectionOuterWidths)
    {
        if (sectionOuterWidths is null || sectionOuterWidths.Count != EndProfileBuilder.Samples)
            return null;

        var radii = new double[sectionOuterWidths.Count];
        for (int i = 0; i < radii.Length; i++)
        {
            double width = sectionOuterWidths[i];
            if (!double.IsFinite(width) || width <= 0) return null;
            radii[i] = width / 2;
        }

        return radii;
    }

    /// <summary>
    /// Planarity threshold for the end-face admission (mm). A face whose points lie within this
    /// of a fitted plane is treated as planar for the PROFILE-SOLVING path.
    ///
    /// <para><b>Why a residual, not the surface enum.</b> The surface type is not portable across
    /// formats: the same Ø32 pipe is <c>Cylinder</c>+<c>Plane</c> as STEP and
    /// <c>SurfaceOfRevolution</c>+<c>BSplineSurface</c> as IGES, so an enum-only rule classified
    /// every IGES end as curved and pushed a plain miter into the boundary sampler. A genuine
    /// cope is far from flat (P3's saddle patches sit 11.5 mm off), so a tight residual cleanly
    /// separates a saw cut from a saddle in both formats.</para>
    /// </summary>
    internal const double FlatFitResidualMm = 0.05;

    /// <summary>Routes an admitted cut face to the end it belongs to (shared by the planar and
    /// the curved admission paths, so both obey one rule).</summary>
    private static void AddCutFace<T>(
        bool nearA, bool nearB, double t, double tMin, double tMax,
        List<T> facesA, List<T> facesB, T candidate)
    {
        if (nearA && !nearB) facesA.Add(candidate);
        else if (nearB && !nearA) facesB.Add(candidate);
        else if (t - tMin <= tMax - t) facesA.Add(candidate);
        else facesB.Add(candidate);
    }

    /// <summary>
    /// Axial span of one face's own boundary. Used to tell a LOCALISED cut face (a small feature
    /// at one end) from a body face (a lateral wall running the whole part). <paramref name="spanned"/>
    /// is false when the face's edges cannot be sampled at all.
    /// </summary>
    private static double FaceAxialSpan(Shape face, (double X, double Y, double Z) axis, out bool spanned)
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (Shape edge in face.GetSubShapes(ShapeKind.Edge))
        {
            var pts = new List<(double X, double Y, double Z)>();
            EdgeSamples(edge, 8, pts);
            foreach (var p in pts)
            {
                double t = p.X * axis.X + p.Y * axis.Y + p.Z * axis.Z;
                if (t < lo) lo = t;
                if (t > hi) hi = t;
            }
        }

        spanned = double.IsFinite(lo) && double.IsFinite(hi);
        return spanned ? hi - lo : double.PositiveInfinity;
    }

    /// <summary>
    /// Measures the axial material boundary of a CURVED cut end (a cope/saddle) by sampling the
    /// cut patches' own surfaces, binned by θ.
    ///
    /// <para><b>Why a plane fit is wrong here.</b> A cope is not a plane: P3's end is stitched
    /// from <c>Cylinder</c> patches (proven by the face probe), and the best-fit plane through
    /// their centroids crosses the axis ~11.5 mm INSIDE the material. Solving a profile against
    /// that plane produced <c>A min=-11.509</c>, i.e. 23 mm of phantom material across both ends
    /// (derived extent 813.587 vs the measured 790.569), and the nester then reserved clearance
    /// that could not be paid. Sampling the patch surfaces directly reproduces the true extent
    /// to 0.0007 mm on the same part.</para>
    ///
    /// <para><b>Datum.</b> The samples are material offsets relative to the end datum, exactly
    /// like a planar profile: a left end takes the MINIMUM station per θ bin, a right end the
    /// MAXIMUM. The face is known to be an end (it was admitted as a near-end cut candidate), so
    /// the extreme over the bin is the material boundary.</para>
    ///
    /// <para><b>Empty bins fail closed.</b> A θ bin that no patch covers has no measured
    /// boundary; the caller then leaves the profile UNMEASURED rather than filling a guess.</para>
    /// </summary>
    private static bool TryBuildBoundaryProfile(
        Shape solid,
        List<((double X, double Y, double Z) Normal, double AngleDeg, double Area, bool Planar, double Residual, (double X, double Y, double Z) Centroid, double OffsetMm, Shape? Face)> faces,
        (double X, double Y, double Z) axis,
        double datumMm,
        bool isLeftEnd,
        out double[]? samples,
        out string? failure)
    {
        samples = null;
        failure = null;

        int count = EndProfileBuilder.Samples;
        var lo = new double[count];
        var hi = new double[count];
        for (int i = 0; i < count; i++)
        {
            lo[i] = double.PositiveInfinity;
            hi[i] = double.NegativeInfinity;
        }

        var (u, v) = SectionBasis(axis);
        var (uMin, uMax) = Stations(solid, u);
        var (vMin, vMax) = Stations(solid, v);
        double centerU = 0.5 * (uMin + uMax);
        double centerV = 0.5 * (vMin + vMax);

        const int EdgeSampleCount = 360;
        int patches = 0, evaluated = 0;

        void RecordPoint(double px, double py, double pz)
        {
            double x = (px * u.X + py * u.Y + pz * u.Z) - centerU;
            double y = (px * v.X + py * v.Y + pz * v.Z) - centerV;
            if ((x * x + y * y) < 1e-6)
                return;

            double t = px * axis.X + py * axis.Y + pz * axis.Z;
            if (!double.IsFinite(t))
                return;

            int bin = (int)Math.Round(Math.Atan2(y, x) / (2 * Math.PI) * count);
            bin = ((bin % count) + count) % count;

            if (t < lo[bin]) lo[bin] = t;
            if (t > hi[bin]) hi[bin] = t;
            evaluated++;
        }

        // Sample ONLY the trimmed cut faces (dense boundary curves + trimmed triangulation
        // vertices). Evaluating the untrimmed UV bounding box via EvaluateFace(u, v) visits
        // phantom points inside the hollow bore and outside the outer wall, flattening curved
        // saddle profiles into near-constant disks.
        var edgePts = new List<(double X, double Y, double Z)>(EdgeSampleCount + 8);
        foreach (var face in faces)
        {
            if (face.Face is not Shape shape) continue;

            int before = evaluated;
            foreach (Shape vertex in shape.GetSubShapes(ShapeKind.Vertex))
            {
                var p = VertexPoint(vertex);
                RecordPoint(p.X, p.Y, p.Z);
            }

            foreach (Shape edge in shape.GetSubShapes(ShapeKind.Edge))
            {
                edgePts.Clear();
                EdgeSamples(edge, EdgeSampleCount, edgePts);
                foreach (var p in edgePts)
                    RecordPoint(p.X, p.Y, p.Z);
            }

            try
            {
                MeshSnapshot mesh = shape.CreateMesh(0.25, 0.2);
                foreach (MeshVertex mv in mesh.Vertices)
                    RecordPoint(mv.X, mv.Y, mv.Z);
            }
            catch (Exception ex) when (ex is not NativeEnvironmentException)
            {
                // Boundary edge samples above remain valid if meshing declines a sliver face.
            }

            if (evaluated > before)
                patches++;
        }

        if (patches == 0 || evaluated < count)
        {
            failure = $"curved cut end: {patches} patch(es) sampled, {evaluated} surface point(s) — " +
                      "too little boundary evidence (profile UNMEASURED)";
            return false;
        }

        var result = new double[count];
        var hasBin = new bool[count];
        int holes = 0;
        for (int i = 0; i < count; i++)
        {
            bool l = double.IsFinite(lo[i]), h = double.IsFinite(hi[i]);
            if (!l && !h)
            {
                holes++;
                continue;
            }

            hasBin[i] = true;
            // Left end: material boundary is the nearest material to the start datum (min station).
            // Right end: the furthest material (max station). Both relative to their own datum.
            if (isLeftEnd)
                result[i] = (l ? lo[i] : hi[i]) - datumMm;
            else
                result[i] = (h ? hi[i] : lo[i]) - datumMm;
        }

        // Fill interior gaps from the nearest measured neighbours only if they are few; a large
        // uncovered arc means the patch set does not describe the end and must fail closed.
        if (holes > 0)
        {
            if (holes > count / 10)
            {
                failure = $"curved cut end: {holes} of {count} θ bins have no measured boundary " +
                          "(profile UNMEASURED — not filled by interpolation)";
                return false;
            }

            for (int i = 0; i < count; i++)
            {
                if (hasBin[i]) continue;
                int a = i, b = i;
                while (!hasBin[((a - 1) + count) % count] && (a > i - count)) a--;
                while (!hasBin[(b + 1) % count] && (b < i + count)) b++;
                double va = result[((a - 1) + count) % count];
                double vb = result[(b + 1) % count];
                result[i] = 0.5 * (va + vb);
            }
        }

        samples = result;
        return true;
    }

    private static EndObservation ClassifyEnd(
        Shape solid,
        List<((double X, double Y, double Z) Normal, double AngleDeg, double Area, bool Planar, double Residual, (double X, double Y, double Z) Centroid, double OffsetMm, Shape? Face)> faces,
        (double X, double Y, double Z) axis,
        double[]? outerRadii,
        double datumMm,
        bool isLeftEnd)
    {
        if (faces.Count == 0)
            return new EndObservation("REVIEW_REQUIRED", null, ImmutableArray<CutFaceRegion>.Empty, "no cut face found");

        // A cut end is either ONE true plane (a miter) or a set of patches whose surfaces are
        // NOT planes (a cope: the saddle is stitched from cylinder patches). The distinction is
        // the SURFACE TYPE, never a plane fit: fitting a plane through a saddle's patch centroids
        // puts the plane ~11.5 mm inside the material on P3 (measured 813.587 derived vs 790.569
        // real). `FittedPlane` keeps the fit only as candidate evidence.
        List<((double X, double Y, double Z) Normal, double AngleDeg, double Area, bool Planar, double Residual, (double X, double Y, double Z) Centroid, double OffsetMm, Shape? Face)> allCutFaces = faces;
        var truePlanes = faces.Where(f => f.Planar).ToList();
        bool allTruePlanes = truePlanes.Count == faces.Count;

        if (!allTruePlanes)
        {
            var boundaryRegions = faces
                .Select(f => new CutFaceRegion(Math.Min(Math.Max(f.AngleDeg, 0.0), 89.999), f.Area > 0 ? f.Area : 1))
                .OrderBy(r => r.NormalAngleDeg)
                .ToImmutableArray();
            if (boundaryRegions.Length < 2)
            {
                boundaryRegions = boundaryRegions.Add(new CutFaceRegion(0, 1));
            }

            // CURVED/BOUNDARY end: measure the end's material boundary from the patch surfaces.
            // The whole END is sampled (every admitted cut face), not one cluster: the cope's
            // saddle is split into two normal clusters, and a single patch covers only half the
            // circumference (1089 points = one face), which failed closed at 1 patch.
            if (TryBuildBoundaryProfile(solid, allCutFaces, axis, datumMm, isLeftEnd,
                                        out double[]? boundarySamples, out string? boundaryFailure))
            {
                return new EndObservation("COMPLEX", null, boundaryRegions,
                    $"{faces.Count} non-planar cut patch(es), boundary-measured across {EndProfileBuilder.Samples} θ bins",
                    ProfileMm: ImmutableArray.CreateRange(boundarySamples!), ProfileKind: "BOUNDARY");
            }

            // A curved/coped end whose 360° boundary cannot be resolved is never approximated by a plane;
            // keep its measured cut-face regions so it remains a valid COMPLEX end with a conservative
            // UNMEASURED (constant-datum) profile rather than failing protocol validation with 0 regions.
            return new EndObservation("COMPLEX", null, boundaryRegions,
                boundaryFailure ?? "curved cut end with no measurable boundary",
                ProfileKind: "UNMEASURED");
        }

        // Every face is a true surface plane from here on.
        var planar = truePlanes;
        if (planar.Count == 0)
        {
            return new EndObservation("REVIEW_REQUIRED", null, ImmutableArray<CutFaceRegion>.Empty,
                "no planar cut face; residuals: " + string.Join("/", faces.Select(f => f.Residual.ToString("E2"))));
        }

        // cluster planar faces by BOTH normal direction (0.5 degrees) AND signed plane offset (0.5 mm)
        // so parallel stepped/notched end planes never collapse into a single SQUARE or MITER cluster.
        const double planeOffsetTolMm = 0.5;
        double cosHalfDeg = Math.Cos(0.5 * Math.PI / 180);
        var clusters = new List<(double X, double Y, double Z)>();
        var clusterAreas = new List<double>();
        // The plane of each cluster is carried separately from its angle key. The angle keeps
        // using the cluster's FIRST normal (so every existing classification stays bit-identical);
        // the plane is the LARGEST-AREA face's fit, which is what the profile is solved against.
        // Both the world-referenced offset (n.centroid, for the wire/export frame) and the face
        // centroid are kept: the profile needs the plane's AXIAL station (centroid.axis), not the
        // global offset - see EndProfileBuilder on why d alone is not enough.
        var clusterPlanes = new List<((double X, double Y, double Z) Normal, double OffsetMm, (double X, double Y, double Z) Centroid)>();
        var clusterLargestArea = new List<double>();
        foreach (var f in planar)
        {
            int best = -1;
            double bestDot = 0;
            for (int i = 0; i < clusters.Count; i++)
            {
                var cp = clusterPlanes[i];
                double signedDot = f.Normal.X * cp.Normal.X + f.Normal.Y * cp.Normal.Y + f.Normal.Z * cp.Normal.Z;
                double d = Math.Abs(signedDot);
                if (d < cosHalfDeg)
                    continue;

                double alignedOffset = signedDot >= 0 ? f.OffsetMm : -f.OffsetMm;
                if (Math.Abs(alignedOffset - cp.OffsetMm) > planeOffsetTolMm)
                    continue;

                if (d > bestDot) { bestDot = d; best = i; }
            }

            if (best < 0)
            {
                clusters.Add(f.Normal);
                clusterAreas.Add(f.Area);
                clusterPlanes.Add((f.Normal, f.OffsetMm, f.Centroid));
                clusterLargestArea.Add(f.Area);
            }
            else
            {
                clusterAreas[best] += f.Area;
                if (f.Area > clusterLargestArea[best])
                {
                    clusterLargestArea[best] = f.Area;
                    clusterPlanes[best] = (f.Normal, f.OffsetMm, f.Centroid);
                }
            }
        }

        // angles vs the stock axis (normal-vs-axis convention)
        var angles = clusters
            .Select(n => Math.Acos(Math.Min(1, Math.Abs(n.X * axis.X + n.Y * axis.Y + n.Z * axis.Z))) * 180 / Math.PI)
            .ToList();

        if (clusters.Count == 1)
        {
            double a = angles[0];
            var plane = clusterPlanes[0];
            double planeStationMm = plane.Centroid.X * axis.X + plane.Centroid.Y * axis.Y + plane.Centroid.Z * axis.Z;
            if (a < 0.5)
            {
                // Square end: the plane is the datum plane. The profile is CONSTANT (the samples
                // are all 0 by definition), so no 360-sample array is carried.
                return new EndObservation("SQUARE", null, ImmutableArray<CutFaceRegion>.Empty, string.Empty,
                    plane.Normal.X, plane.Normal.Y, plane.Normal.Z, plane.OffsetMm,
                    ProfileKind: "CONSTANT");
            }

            if (TryBuildProfile(plane.Normal, planeStationMm, outerRadii, axis, datumMm,
                                out BuiltEndProfile profile, out string? profileFailure))
            {
                return new EndObservation("MITER", a, ImmutableArray<CutFaceRegion>.Empty, string.Empty,
                    plane.Normal.X, plane.Normal.Y, plane.Normal.Z, plane.OffsetMm,
                    ImmutableArray.CreateRange(profile.Samples), "PLANAR");
            }

            // A single plane whose profile cannot be solved is NOT a miter we may approximate:
            // the kind stays MITER (that is what the faces prove) and the profile fails closed.
            return new EndObservation("MITER", a, ImmutableArray<CutFaceRegion>.Empty,
                profileFailure!,
                plane.Normal.X, plane.Normal.Y, plane.Normal.Z, plane.OffsetMm,
                ProfileKind: "UNMEASURED");
        }

        var regions = clusters
            .Select((n, idx) => (Angle: angles[idx], Area: clusterAreas[idx]))
            .OrderBy(r => r.Angle)
            .Select(r => new CutFaceRegion(r.Angle, r.Area))
            .ToImmutableArray();
        // Several TRUE plane orientations with no curved patch = a complex end built from planar
        // regions (the P6 fixture: 54.14° + 35.86°). Its profile stays UNMEASURED rather than
        // faked from one of the planes, which the domain maps to a conservative constant profile:
        // material is assumed exactly at the datum, so it can over-reserve but never claims
        // material outside the measured span.
        return new EndObservation("COMPLEX", null, regions,
            $"{clusters.Count} distinct plane orientations ({planar.Count} planar faces)",
            ProfileKind: "UNMEASURED");
    }

    /// <summary>
    /// Solves the end's 360-sample axial profile from its cut plane and the measured section
    /// contour. Failure never changes the end's KIND - it only withholds the profile, with the
    /// reason as evidence (never a substituted bbox, nominal angle or invented contour).
    /// </summary>
    private static bool TryBuildProfile(
        (double X, double Y, double Z) planeNormal,
        double planeStationMm,
        double[]? outerRadii,
        (double X, double Y, double Z) axis,
        double datumMm,
        out BuiltEndProfile profile,
        out string? failure)
    {
        profile = default;
        if (outerRadii is null)
        {
            failure = "no measured 360-sample section contour was supplied - end profile UNMEASURED";
            return false;
        }

        try
        {
            profile = EndProfileBuilder.Build(planeNormal, planeStationMm, outerRadii, axis, datumMm);
            failure = null;
            return true;
        }
        catch (ArgumentException ex)
        {
            failure = "end profile not solvable (" + ex.Message + ") - UNMEASURED";
            return false;
        }
    }

    private static List<double> RayTransitions(PointClassifier cls, GpPoint ctr,
        double dx, double dy, double dz, double rMax, out int totalTransitions)
    {
        // Measurement semantics unchanged: the LIST still carries only the first two
        // boundary distances (the single-interval width model). The COUNT walks the whole
        // ray (cap CountCap) so multi-interval/no-hit sections are detectable as evidence.
        var list = new List<double>();
        double prevR = 0;
        bool prevState = InMaterial(cls, ctr, dx, dy, dz, 0, ClsKind.OriginState);
        int count = 0;
        const double step = 1.0;
        for (double r = step; r <= rMax; r += step)
        {
            bool st = InMaterial(cls, ctr, dx, dy, dz, r, ClsKind.March);
            if (st != prevState)
            {
                // Bisect only the FIRST two boundaries (the measured width model); later
                // transitions count at step resolution - the histogram only needs interval
                // counts, and per-transition bisection doubled the scan cost on
                // multi-interval sections (sigma IGES exceeded the worker budget).
                if (list.Count < 2)
                    list.Add(LocateCrossing(cls, ctr, dx, dy, dz, prevR, r, prevState));

                count++;
                prevState = st;
                if (count >= SectionScan.CountCap)
                    break;
            }

            prevR = r;
        }

        totalTransitions = count;
        return list;
    }

    /// <summary>Fine-resolution re-scan (0.2 mm march) for rays the coarse march left with
    /// fewer than two boundaries: catches thin wall slivers at near-tangent angles. Same
    /// measurement semantics (first two boundary distances), same CountCap.</summary>
    private static List<double> RayTransitionsFine(PointClassifier cls, GpPoint ctr,
        double dx, double dy, double dz, double rMax, out int totalTransitions)
    {
        var list = new List<double>();
        double prevR = 0;
        bool prevState = InMaterial(cls, ctr, dx, dy, dz, 0, ClsKind.FineOriginState);
        int count = 0;
        const double step = 0.2;
        for (double r = step; r <= rMax; r += step)
        {
            bool st = InMaterial(cls, ctr, dx, dy, dz, r, ClsKind.FineMarch);
            if (st != prevState)
            {
                double crossing = LocateCrossing(cls, ctr, dx, dy, dz, prevR, r, prevState, fine: true);
                count++;
                if (list.Count < 2)
                    list.Add(crossing);
                prevState = st;
                if (count >= SectionScan.CountCap)
                    break;
            }

            prevR = r;
        }

        totalTransitions = count;
        return list;
    }

    /// <summary>
    /// Locate the first state flip inside a march bracket, then bisect it.
    /// A grazing ray can carry SEVERAL surface flips within one march step (corner fillets
    /// of the tube profiles), which makes a naive bisection land on an arbitrary one of
    /// them: the same part measured with a 1.0 mm and a 0.25 mm march drifted by up to
    /// 1.15 mm in the corner zones, which is the whole observed P1-P2 "corner difference".
    /// </summary>
    private static double LocateCrossing(PointClassifier cls, GpPoint o,
        double dx, double dy, double dz, double a, double b, bool before, bool fine = false)
    {
        const int Sub = 4;
        double sub = (b - a) / Sub;
        for (int k = 0; k < Sub; k++)
        {
            double test = a + sub * (k + 1);
            if (InMaterial(cls, o, dx, dy, dz, test, fine ? ClsKind.FineLocateSub : ClsKind.LocateSub) != before)
            {
                b = test;
                a = test - sub;
                break;
            }
        }

        for (int it = 0; it < 40; it++)
        {
            double mid = (a + b) / 2;
            if (InMaterial(cls, o, dx, dy, dz, mid, fine ? ClsKind.FineLocateBisect : ClsKind.LocateBisect) == before) a = mid; else b = mid;
        }

        return (a + b) / 2;
    }

    /// <summary>
    /// Offset from the given origin to the section's own centre, estimated on a cheap
    /// 36-ray pass. The support-width profile is exact only about the section centre in
    /// practice: measuring the SAME part from the COM line and from the section centre
    /// moved the corner-zone widths by 0.35-1.15 mm, while both parts measured from their
    /// own centres agreed to 0.036 mm - the COM line sits ~1 mm off the centre on mitered
    /// parts, and that offset is what produced the apparent P1-P2 corner difference.
    /// </summary>
    public static (double X, double Y, double Z) CentreOffset(Shape solid, GpPoint origin,
        (double X, double Y, double Z) axis, int rays = 16)
    {
        var u = Orthonormal(axis);
        var v = Cross(axis, u);
        long tCls = Phase2ADiag.Ts();
        var cls = new PointClassifier(solid);
        Phase2ADiag.BeginClassifier("CentreOffset", tCls);
        double cu = 0, cv = 0;
        int used = 0;
        try
        {
            for (int i = 0; i < rays; i++)
            {
                double th = i * 2 * Math.PI / rays;
                double dx = Math.Cos(th) * u.X + Math.Sin(th) * v.X;
                double dy = Math.Cos(th) * u.Y + Math.Sin(th) * v.Y;
                double dz = Math.Cos(th) * u.Z + Math.Sin(th) * v.Z;
                var tr = RayTransitions(cls, origin, dx, dy, dz, 60.0, out _);
                if (tr.Count < 2 || tr[1] >= 59.0) continue;
                // opposite ray: sample the same line backwards
                var trOpp = RayTransitions(cls, origin, -dx, -dy, -dz, 60.0, out _);
                if (trOpp.Count < 2 || trOpp[1] >= 59.0) continue;
                double off = (tr[1] - trOpp[1]) / 2;   // chord midpoint displacement
                double px = off * dx, py = off * dy, pz = off * dz;
                cu += px * u.X + py * u.Y + pz * u.Z;
                cv += px * v.X + py * v.Y + pz * v.Z;
                used++;
            }
        }
        finally
        {
            Phase2ADiag.EndClassifier();
            cls.Dispose();
        }

        Phase2ADiag.Count("centre.rays", rays);
        Phase2ADiag.Count("centre.raysUsed", used);
        if (used == 0) return (0, 0, 0);
        cu /= used;
        cv /= used;
        // Each ray gives the chord-midpoint displacement projected on its own direction
        // (d.dir); averaging over a uniform fan yields d/2 because <dir (x) dir> = I/2 in the
        // section plane - the factor 2 reconstructs the full offset.
        return (2 * (u.X * cu + v.X * cv), 2 * (u.Y * cu + v.Y * cv), 2 * (u.Z * cu + v.Z * cv));
    }

    private static bool InMaterial(PointClassifier cls, GpPoint ctr,
        double dx, double dy, double dz, double r, ClsKind kind = ClsKind.March)
    {
        if (!Phase2ADiag.Enabled)
        {
            var p = new GpPoint(ctr.X + dx * r, ctr.Y + dy * r, ctr.Z + dz * r);
            return cls.IsInside(p);
        }

        // Phase 2A diagnosis path: identical query sequence (GpPoint -> Classify -> state),
        // with four clock reads that split managed point construction, the native
        // classification and the state read. Never taken unless ARGENT_PHASE2A_DIAG=1.
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var pd = new GpPoint(ctr.X + dx * r, ctr.Y + dy * r, ctr.Z + dz * r);
        long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        var hits = cls.Classify(pd);
        long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
        bool inside = PointClassifier.AnyInside(hits);
        long t3 = System.Diagnostics.Stopwatch.GetTimestamp();
        Phase2ADiag.ClsCall(kind, t0, t1, t2, t3);
        return inside;
    }

    /// <summary>Sample points along an edge's curve (bounded). Curve interiors matter:
    /// a trimmed/Bezier end face can carry too few or collinear topological vertices -
    /// the STEP 32x2 pipe miter face has 8 COLLINEAR vertices, which made every
    /// vertex-only plane fit fail (classification "no cut face found").</summary>
    private static int EdgeSamples(Shape edge, int perEdge, List<(double X, double Y, double Z)> into)
    {
        int added = 0;
        try
        {
            EdgeCurveSnapshot snap = edge.GetEdgeCurveSnapshot();
            double t0 = snap.FirstParameter, t1 = snap.LastParameter;
            if (double.IsFinite(t0) && double.IsFinite(t1) && Math.Abs(t1 - t0) > 1e-12)
            {
                for (int i = 0; i <= perEdge; i++)
                {
                    GpPoint p = edge.EvaluateEdge(t0 + (t1 - t0) * i / perEdge).Point;
                    into.Add((p.X, p.Y, p.Z));
                    added++;
                }
            }
        }
        catch (Exception)
        {
            // exotic/unsupported edge curve: bounded evidence gathering must not abort the
            // whole measurement - the caller still has the vertices and other edges
        }

        return added;
    }

    /// <summary>Points on a face: its distinct vertices plus its boundary-curve samples.</summary>
    private static List<(double X, double Y, double Z)> FacePoints(Shape face, int perEdge)
    {
        var pts = new List<(double X, double Y, double Z)>();
        foreach (Shape vertex in face.GetSubShapes(ShapeKind.Vertex))
            pts.Add(VertexPoint(vertex));

        foreach (Shape edge in face.GetSubShapes(ShapeKind.Edge))
            EdgeSamples(edge, perEdge, pts);

        return pts;
    }

    /// <summary>
    /// Least-squares (PCA) plane through a point set: smallest-eigenvector of the
    /// covariance matrix, residual = max |point-plane|. Robust where a 3-point cross fit
    /// is not (collinear or clustered vertex sets).
    /// </summary>
    private static bool TryPlaneFit(List<(double X, double Y, double Z)> pts, out (double X, double Y, double Z) normal, out double residual)
    {
        normal = default;
        residual = double.MaxValue;
        if (pts.Count < 3) return false;
        double cx = 0, cy = 0, cz = 0;
        foreach (var p in pts) { cx += p.X; cy += p.Y; cz += p.Z; }
        cx /= pts.Count; cy /= pts.Count; cz /= pts.Count;
        double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        foreach (var p in pts)
        {
            double a = p.X - cx, b = p.Y - cy, c = p.Z - cz;
            xx += a * a; xy += a * b; xz += a * c; yy += b * b; yz += b * c; zz += c * c;
        }

        double tr = xx + yy + zz;
        var v = (X: 1.0, Y: 1.0, Z: 1.0);
        for (int it = 0; it < 100; it++)
        {
            // power iteration on (tr*I - C): converges to the SMALLEST eigenvector of C
            double wx = tr * v.X - (xx * v.X + xy * v.Y + xz * v.Z);
            double wy = tr * v.Y - (xy * v.X + yy * v.Y + yz * v.Z);
            double wz = tr * v.Z - (xz * v.X + yz * v.Y + zz * v.Z);
            double len = Math.Sqrt(wx * wx + wy * wy + wz * wz);
            if (len < 1e-12) return false;
            v = (wx / len, wy / len, wz / len);
        }

        normal = v;
        double worst = 0;
        foreach (var p in pts)
            worst = Math.Max(worst, Math.Abs((p.X - cx) * v.X + (p.Y - cy) * v.Y + (p.Z - cz) * v.Z));
        residual = worst;
        return true;
    }

    /// <summary>
    /// Principal direction of the vertex cloud (largest covariance eigenvector): the stock
    /// axis candidate for arbitrarily rotated stock. The world-axis bounding-box fallback
    /// failed on rotated copies (measured 27-35 degrees axis error, span garbage).
    /// </summary>
    private static (double X, double Y, double Z) PrincipalDirection(Shape solid)
    {
        var pts = new List<(double X, double Y, double Z)>();
        foreach (Shape vertex in solid.GetSubShapes(ShapeKind.Vertex))
            pts.Add(VertexPoint(vertex));

        if (pts.Count < 3) return (0, 0, 1);
        double cx = 0, cy = 0, cz = 0;
        foreach (var p in pts) { cx += p.X; cy += p.Y; cz += p.Z; }
        cx /= pts.Count; cy /= pts.Count; cz /= pts.Count;
        double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        foreach (var p in pts)
        {
            double a = p.X - cx, b = p.Y - cy, c = p.Z - cz;
            xx += a * a; xy += a * b; xz += a * c; yy += b * b; yz += b * c; zz += c * c;
        }

        var v = (X: 1.0, Y: 0.3, Z: 0.2);
        double len0 = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        v = (v.X / len0, v.Y / len0, v.Z / len0);
        for (int it = 0; it < 100; it++)
        {
            double wx = xx * v.X + xy * v.Y + xz * v.Z;
            double wy = xy * v.X + yy * v.Y + yz * v.Z;
            double wz = xz * v.X + yz * v.Y + zz * v.Z;
            double len = Math.Sqrt(wx * wx + wy * wy + wz * wz);
            if (len < 1e-12) break;
            v = (wx / len, wy / len, wz / len);
        }

        // Canonical sign matching DetectAxis and ParametricSectionReader so Recognition and Export
        // always agree on the stock +X direction for round pipes and arbitrarily oriented parts.
        if (v.X < -1e-9 || (Math.Abs(v.X) <= 1e-9 && (v.Y < -1e-9 || (Math.Abs(v.Y) <= 1e-9 && v.Z < 0))))
            v = (-v.X, -v.Y, -v.Z);

        return v;
    }

    /// <summary>Vertex-based plane fit (historical evidence): exact for cut faces whose
    /// trimmed corners lie on the cut plane (e.g. the square-tube miters measured 45.000
    /// degrees this way); returns false when the vertex set is degenerate (fewer than three
    /// distinct points, or collinear - the STEP pipe miter carries 8 collinear vertices).</summary>
    private static bool TryVertexPlane(Shape face, out (double X, double Y, double Z) normal,
        out double residual)
    {
        normal = (0, 0, 0);
        residual = double.MaxValue;
        var pts = new List<(double X, double Y, double Z)>();
        foreach (Shape vertex in face.GetSubShapes(ShapeKind.Vertex))
            pts.Add(VertexPoint(vertex));

        pts = pts.GroupBy(p => (Math.Round(p.X, 6), Math.Round(p.Y, 6), Math.Round(p.Z, 6)))
                 .Select(g => g.First()).ToList();
        if (pts.Count < 3) return false;

        var p0 = pts[0];
        (double X, double Y, double Z) e1 = default;
        int i1 = -1;
        for (int i = 1; i < pts.Count; i++)
        {
            e1 = (pts[i].X - p0.X, pts[i].Y - p0.Y, pts[i].Z - p0.Z);
            if (Norm(e1) > 1e-9) { i1 = i; break; }
        }

        if (i1 < 0) return false;
        (double X, double Y, double Z) e2 = default;
        int i2 = -1;
        for (int i = i1 + 1; i < pts.Count; i++)
        {
            var v = (pts[i].X - p0.X, pts[i].Y - p0.Y, pts[i].Z - p0.Z);
            if (Norm(Cross(e1, v)) > 1e-9 * Norm(e1)) { e2 = v; i2 = i; break; }
        }

        if (i2 < 0) return false;
        var n = Cross(e1, e2);
        double nlen = Norm(n);
        if (nlen < 1e-12) return false;
        normal = (n.X / nlen, n.Y / nlen, n.Z / nlen);
        double worst = 0;
        foreach (var p in pts)
            worst = Math.Max(worst, Math.Abs((p.X - p0.X) * normal.X + (p.Y - p0.Y) * normal.Y + (p.Z - p0.Z) * normal.Z));
        residual = worst;
        return true;
    }

    private static bool TryFacePlane(Shape face, out (double X, double Y, double Z) normal,
        out double residual, out double area)
    {
        normal = (0, 0, 0);
        residual = double.MaxValue;
        long tSp = Phase2ADiag.Ts();
        area = FaceArea(face);
        Phase2ADiag.Sub("facePlane.InspectProperties(Area)", FaceCtx, tSp);

        // Vertex-based fit FIRST (historical evidence; exact for the square-tube miters),
        // boundary-curve samples as the fallback when the vertex set is degenerate. The
        // boundary fit alone tilted the square-tube miter normals by ~0.12 degrees because the
        // exported cut-face patch deviates slightly from its ideal plane - a defect the
        // sparse vertex set does not see. Planarity gate (residual < 1e-3 / surface check
        // in the caller) is unchanged either way.
        if (TryVertexPlane(face, out normal, out residual)) return true;
        var pts = FacePoints(face, 12);
        return pts.Count >= 3 && TryPlaneFit(pts, out normal, out residual);
    }

    /// <summary>
    /// Is the face's underlying surface a true plane? The surface TYPE is the planarity
    /// proof; the normal comes from <c>EvaluateFace</c> (a plane's normal is constant), which
    /// replaces 7.9's unusable <c>Geom_Plane.Position</c>. Never fails silently on the
    /// surface question itself.
    /// </summary>
    private static bool FaceSurfacePlane(Shape face,
        out (double X, double Y, double Z) normal, out double vertexResidual, out string surfType)
    {
        normal = default;
        vertexResidual = 0;
        surfType = "?";
        try
        {
            FaceSurfaceSnapshot snap = face.GetFaceSurfaceSnapshot();
            surfType = snap.SurfaceType.ToString();
            if (snap.SurfaceType != SurfaceGeometryType.Plane)
                return false;

            double u = 0.5 * (snap.FirstUParameter + snap.LastUParameter);
            double v = 0.5 * (snap.FirstVParameter + snap.LastVParameter);
            SurfaceEvaluation eval = face.EvaluateFace(u, v);
            var n = (eval.Normal.X, eval.Normal.Y, eval.Normal.Z);
            double len = Norm(n);
            if (!double.IsFinite(len) || len < 1e-12) return false;

            normal = (n.Item1 / len, n.Item2 / len, n.Item3 / len);
            var loc = (eval.Point.X, eval.Point.Y, eval.Point.Z);
            double worst = 0;
            foreach (Shape vertex in face.GetSubShapes(ShapeKind.Vertex))
            {
                var p = VertexPoint(vertex);
                double dev = Math.Abs((p.X - loc.X) * normal.X + (p.Y - loc.Y) * normal.Y + (p.Z - loc.Z) * normal.Z);
                worst = Math.Max(worst, dev);
            }

            vertexResidual = worst;
            return true;
        }
        catch (Exception ex) when (ex is not NativeEnvironmentException)
        {
            return false;
        }
    }

    /// <summary>Face area (mm2). <c>InspectProperties(Area)</c> accepts faces and shells only.</summary>
    private static double FaceArea(Shape face)
    {
        try
        {
            return face.InspectProperties(InspectionPropertyKind.Area).Mass;
        }
        catch (InvalidCastException)
        {
            return 0;
        }
        catch (Exception ex) when (ex is not NativeEnvironmentException)
        {
            return 0;
        }
    }

    /// <summary>
    /// A vertex's position. OcctSharp exposes no vertex-point accessor, so the vertex's
    /// (degenerate) bounding box is the coordinate - the same route the P0 probe used, which
    /// reproduced P1's vertex-only 650.000 exactly.
    /// </summary>
    private static (double X, double Y, double Z) VertexPoint(Shape vertex)
    {
        BoundingBox3d box = vertex.GetBoundingBox();
        return (0.5 * (box.Minimum.X + box.Maximum.X),
                0.5 * (box.Minimum.Y + box.Maximum.Y),
                0.5 * (box.Minimum.Z + box.Maximum.Z));
    }

    internal static (double X, double Y, double Z) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b)
        => (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    internal static double Norm((double X, double Y, double Z) v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private static (double X, double Y, double Z) Orthonormal((double X, double Y, double Z) a)
    {
        var tmp = Math.Abs(a.X) < 0.9 ? (1, 0, 0) : (0, 1, 0);
        var c = Cross(a, tmp);
        double len = Math.Sqrt(c.X * c.X + c.Y * c.Y + c.Z * c.Z);
        return (c.X / len, c.Y / len, c.Z / len);
    }

    /// <summary>
    /// The section-plane basis used by <see cref="ScanSection"/>: u is the deterministic
    /// orthonormal of the axis, v = axis x u. Profile angles are measured in this basis.
    /// </summary>
    public static ((double X, double Y, double Z) U, (double X, double Y, double Z) V) SectionBasis(
        (double X, double Y, double Z) axis)
    {
        var u = Orthonormal(axis);
        return (u, Cross(axis, u));
    }

    /// <summary>
    /// Point-in-solid test over ONE <c>VolumeConstructionPlan</c> per solid (P0-verified
    /// classifier: ~0.02 ms/call vs 5 ms-1.7 s per ray on 7.9). Plan construction dominates
    /// the cost, so it is built once and reused for every ray of a scan.
    /// </summary>
    private sealed class PointClassifier : IDisposable
    {
        private readonly VolumeConstructionPlan _plan;
        private readonly VolumeConstructionResult _volume;
        private int _disposed;

        public PointClassifier(Shape solid)
        {
            _plan = VolumeConstructionPlan.Create(new[] { solid });
            _volume = _plan.Build();
        }

        public IReadOnlyList<VolumePointHit> Classify(GpPoint point) => _volume.ClassifyPoint(point, 1e-7);

        public static bool AnyInside(IReadOnlyList<VolumePointHit> hits)
        {
            for (int i = 0; i < hits.Count; i++)
                if (hits[i].State == VolumePointState.Inside) return true;
            return false;
        }

        public bool IsInside(GpPoint point) => AnyInside(Classify(point));

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                _volume.Dispose();
            }
            finally
            {
                _plan.Dispose();
            }
        }
    }
}
