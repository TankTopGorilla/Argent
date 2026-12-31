using System.Collections.Immutable;

namespace Argent.Domain.Toolpath;

/// <summary>One world-space motion waypoint emitted before machine kinematics solving.</summary>
public sealed record WorldMoveWaypoint(
    ToolpathMoveKind Kind,
    Vec3D PositionMm,
    Vec3D SurfaceNormal,
    Vec3D CutFaceNormal,
    double BevelAngleDeg);

/// <summary>One sequenced contour augmented with pierce point, lead-in, cutting loop, optional overcut, and lead-out.</summary>
public sealed record LeadEquippedContour(
    SequencedContour Source,
    WorldMoveWaypoint PiercePoint,
    ImmutableArray<WorldMoveWaypoint> Waypoints);

/// <summary>Output of <see cref="LeadInOutGenerator.Generate"/>.</summary>
public sealed record LeadGenerationResult(
    ImmutableArray<LeadEquippedContour> Contours,
    ImmutableArray<string> Warnings);

/// <summary>
/// Stage 3 of the pure-domain laser toolpath pipeline:
/// generates scrap-side lead-in (linear or smooth quarter-arc), closed-loop closure,
/// optional overcut, and lead-out waypoints while clamping small-hole lead-ins safely inside the slug.
/// </summary>
public static class LeadInOutGenerator
{
    private const double SmallHoleLeadSpanRatio = 0.45;
    private const int ArcLeadSegments = 6;
    private const double MinOuterXMarginMm = -1.25;
    private const double MaxOuterXOverrunMm = 1.25;
    private const double DeadzoneLeadMarginMm = 0.25;

    /// <summary>Extra safety margin (beyond kerf/2) kept between any lead/overcut and a neighbour part's material.</summary>
    public const double NeighbourClearanceMarginMm = 0.1;

    /// <summary>Shortest lead worth emitting; below this the lead is suppressed and the pierce lands on the contour.</summary>
    public const double MinUsefulLeadMm = 0.3;

    private const double ClearanceSampleStepMm = 0.1;
    private const int ClearanceBisectionIterations = 32;

    public static LeadGenerationResult Generate(
        ImmutableArray<SequencedContour> contours,
        StockContourInput input,
        LaserExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);

        var outContours = ImmutableArray.CreateBuilder<LeadEquippedContour>(contours.Length);
        var warnings = ImmutableArray.CreateBuilder<string>();

        // Pre-sort parts along +X so non-shared outer end-cut lead-in/out can be clamped
        // cleanly away from neighboring parts (never gouging an adjacent finished part).
        var orderedParts = OrderParts(input);

        // Per-azimuth end-cut material boundaries of every placed part, built from its REAL 3D
        // end-cut contours (not its axial bounding box), so interlocked / tucked non-common-cut ends
        // (ears entering the neighbour's troughs, axial spans overlapping) are protected exactly.
        var (leftBoundaries, rightBoundaries) = BuildPartEndBoundaries(orderedParts);
        double requiredClearance = ComputeRequiredNeighbourClearanceMm(input, options);

        foreach (var contour in contours)
        {
            outContours.Add(BuildContourWaypoints(
                contour,
                orderedParts,
                leftBoundaries,
                rightBoundaries,
                requiredClearance,
                input,
                options,
                warnings));
        }

        return new LeadGenerationResult(outContours.MoveToImmutable(), warnings.ToImmutable());
    }

    /// <summary>Required lead/overcut clearance from neighbour material: kerf/2 + <see cref="NeighbourClearanceMarginMm"/>.</summary>
    public static double ComputeRequiredNeighbourClearanceMm(StockContourInput input, LaserExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        double kerf = double.IsFinite(input.KerfMm) && input.KerfMm > 0.0
            ? input.KerfMm
            : (double.IsFinite(options.KerfMm) && options.KerfMm > 0.0 ? options.KerfMm : 0.0);
        return (0.5 * kerf) + NeighbourClearanceMarginMm;
    }

    internal static ExtractedPartContours[] OrderParts(StockContourInput input) =>
        input.Parts.IsDefaultOrEmpty
            ? Array.Empty<ExtractedPartContours>()
            : input.Parts
                .Select((part, idx) => (part, idx))
                .OrderBy(x => x.part.StartMm)
                .ThenBy(x => x.idx)
                .Select(x => x.part)
                .ToArray();

    internal static (EndCutMaterialBoundary?[] Left, EndCutMaterialBoundary?[] Right) BuildPartEndBoundaries(
        ExtractedPartContours[] orderedParts)
    {
        var left = new EndCutMaterialBoundary?[orderedParts.Length];
        var right = new EndCutMaterialBoundary?[orderedParts.Length];
        for (int i = 0; i < orderedParts.Length; i++)
        {
            ExtractedPartContours part = orderedParts[i];
            if (part.Contours.IsDefaultOrEmpty)
                continue;

            double startX = part.StartMm;
            double endX = part.StartMm + part.LengthMm;

            left[i] = EndCutMaterialBoundary.Create(
                part.InstanceId,
                materialBelow: false,
                part.Contours
                    .Where(c => c.Kind == ContourKind.EndCutLeft && !c.Points.IsDefaultOrEmpty)
                    .Select(c => ((IReadOnlyList<Vec3D>)c.Points.Select(p => p.PositionMm).ToArray(), c.IsClosed)),
                fallbackBoundaryX: startX,
                farLimitX: endX);

            right[i] = EndCutMaterialBoundary.Create(
                part.InstanceId,
                materialBelow: true,
                part.Contours
                    .Where(c => (c.Kind == ContourKind.EndCutRight || c.Kind == ContourKind.Cutoff) && !c.Points.IsDefaultOrEmpty)
                    .Select(c => ((IReadOnlyList<Vec3D>)c.Points.Select(p => p.PositionMm).ToArray(), c.IsClosed)),
                fallbackBoundaryX: endX,
                farLimitX: startX);
        }

        return (left, right);
    }

    private static LeadEquippedContour BuildContourWaypoints(
        SequencedContour contour,
        ExtractedPartContours[] orderedParts,
        EndCutMaterialBoundary?[] leftBoundaries,
        EndCutMaterialBoundary?[] rightBoundaries,
        double requiredClearance,
        StockContourInput input,
        LaserExportOptions options,
        ImmutableArray<string>.Builder warnings)
    {
        var pts = contour.Points;
        if (pts.IsDefaultOrEmpty)
        {
            var emptyPierce = new WorldMoveWaypoint(
                ToolpathMoveKind.Rapid,
                Vec3D.Zero,
                Vec3D.UnitZ,
                Vec3D.UnitX,
                0.0);
            return new LeadEquippedContour(contour, emptyPierce, ImmutableArray<WorldMoveWaypoint>.Empty);
        }

        ContourSamplePoint entry = pts[0];
        bool isInner = ToolpathSequencer.IsInnerKind(contour.Kind);

        // Neighbour material guard on the scrap side (outer, non-shared cuts only; inner holes stay inside
        // their slug). EndCutLeft approaches from -X -> guarded by part k-1's RIGHT end-cut boundary;
        // EndCutRight/Cutoff approaches from +X -> guarded by part k+1's LEFT end-cut boundary.
        bool outerScrapIsMinusX = contour.Kind == ContourKind.EndCutLeft
            || string.Equals(contour.PartInstanceId, CommonCutDeduplicator.HeadTrimPartInstanceId, StringComparison.Ordinal);

        EndCutMaterialBoundary? prevRightGuard = null;
        EndCutMaterialBoundary? nextLeftGuard = null;
        if (!isInner && !contour.IsSharedCommonCut)
        {
            int k = contour.PartOrderIndex;
            if (k - 1 >= 0 && k - 1 < rightBoundaries.Length)
                prevRightGuard = rightBoundaries[k - 1];
            if (k + 1 >= 0 && k + 1 < leftBoundaries.Length)
                nextLeftGuard = leftBoundaries[k + 1];
        }

        EndCutMaterialBoundary? scrapSideGuard = outerScrapIsMinusX ? prevRightGuard : nextLeftGuard;
        EndCutMaterialBoundary[] guards = scrapSideGuard is not null
            ? [scrapSideGuard]
            : Array.Empty<EndCutMaterialBoundary>();
        Vec3D entryNormal = NormalizeOrDefault(entry.SurfaceNormal, Vec3D.UnitZ);
        Vec3D centroid = ComputeCentroid(pts);

        // Determine forward contour tangent at entry projected onto surface tangent plane.
        Vec3D forwardTangent = pts.Length > 1
            ? ProjectTangent(pts[1].PositionMm - entry.PositionMm, entryNormal)
            : ProjectTangent(Vec3D.UnitX, entryNormal);

        // Compute inward / scrap-side lead direction tangent to surface at entry.
        Vec3D baseScrapDir;
        Vec3D leadInDir;
        double effectiveLeadIn = options.LeadInLengthMm;
        double minSpan = double.PositiveInfinity;
        double outerMinAllowedX = double.NegativeInfinity;
        double outerMaxAllowedX = double.PositiveInfinity;

        if (isInner)
        {
            baseScrapDir = ProjectTangent(centroid - entry.PositionMm, entryNormal);
            if (baseScrapDir.Length < 1e-6)
            {
                Vec3D perp = Vec3D.Cross(entryNormal, forwardTangent).Normalized();
                baseScrapDir = Vec3D.Dot(perp, centroid - entry.PositionMm) >= 0.0 ? perp : -perp;
                if (baseScrapDir.Length < 1e-6)
                    baseScrapDir = ProjectTangent(Vec3D.UnitX, entryNormal);
            }

            leadInDir = options.LeadInShape == LeadShape.Linear
                ? ComputeAngledLinearLeadDir(baseScrapDir, forwardTangent, entryNormal, options.LeadInAngleDeg)
                : baseScrapDir;

            minSpan = ComputeMinSurfaceSpan(pts, centroid, entry.PositionMm, entryNormal, baseScrapDir);
            double maxSafeLead = SmallHoleLeadSpanRatio * minSpan;

            if (options.LeadInShape == LeadShape.Linear)
            {
                // Ensure an angled linear lead-in (e.g. shallow 10° entry on a small hole) never
                // shoots past the opposite side of the circular/slotted slug boundary.
                Vec3D toCentroid = centroid - entry.PositionMm;
                double inwardProj = Vec3D.Dot(toCentroid, leadInDir);
                if (inwardProj <= 1e-6)
                {
                    leadInDir = baseScrapDir;
                    inwardProj = Vec3D.Dot(toCentroid, leadInDir);
                }

                if (inwardProj > 1e-6)
                {
                    double maxChordSafe = 0.85 * (2.0 * inwardProj);
                    maxSafeLead = Math.Min(maxSafeLead, maxChordSafe);
                }
            }

            if (effectiveLeadIn > 0.0 && maxSafeLead < effectiveLeadIn - 1e-9)
            {
                double clamped = Math.Max(0.0, maxSafeLead);
                warnings.Add(FormattableString.Invariant(
                    $"Contour '{contour.ContourId}' on part '{contour.PartInstanceId}': lead-in length clamped from {effectiveLeadIn:F2} mm to {clamped:F2} mm (0.45 * min contour span {minSpan:F2} mm)."));
                effectiveLeadIn = clamped;
            }
        }
        else if (contour.IsSharedCommonCut)
        {
            // Shared common cut separates two finished parts by a single kerf: neither +X nor -X
            // is scrap, so axial lead-in/out MUST be suppressed to prevent gouging the partner part.
            baseScrapDir = new Vec3D(1.0, 0.0, 0.0);
            leadInDir = baseScrapDir;
            if (effectiveLeadIn > 1e-6)
            {
                effectiveLeadIn = 0.0;
            }
        }
        else
        {
            // Head-trim cutoff scrap is strictly on the -X side (raw bar leading waste);
            // EndCutLeft scrap is -X; EndCutRight / trailing Cutoff scrap is +X.
            bool scrapIsMinusX = contour.Kind == ContourKind.EndCutLeft
                || string.Equals(contour.PartInstanceId, CommonCutDeduplicator.HeadTrimPartInstanceId, StringComparison.Ordinal);

            Vec3D scrapAxis = scrapIsMinusX
                ? new Vec3D(-1.0, 0.0, 0.0)
                : new Vec3D(1.0, 0.0, 0.0);

            baseScrapDir = ProjectTangent(scrapAxis, entryNormal);
            if (baseScrapDir.Length < 1e-6)
                baseScrapDir = scrapAxis;

            (outerMinAllowedX, outerMaxAllowedX) = ComputeOuterAllowedXBounds(
                entry.PositionMm.X,
                scrapIsMinusX,
                orderedParts,
                input,
                contour,
                hasPrevBoundary: prevRightGuard is not null,
                hasNextBoundary: nextLeftGuard is not null);

            leadInDir = options.LeadInShape == LeadShape.Linear
                ? ComputeAngledLinearLeadDir(baseScrapDir, forwardTangent, entryNormal, options.LeadInAngleDeg)
                : baseScrapDir;

            // Keep outer linear lead-in strictly on the scrap X half-space (never dipping into finished part).
            if ((scrapIsMinusX && leadInDir.X >= -1e-6) || (!scrapIsMinusX && leadInDir.X <= 1e-6))
            {
                leadInDir = baseScrapDir;
            }

            effectiveLeadIn = ClampOuterLeadLengthForBounds(
                entry.PositionMm.X,
                leadInDir.X,
                effectiveLeadIn,
                outerMinAllowedX,
                outerMaxAllowedX,
                contour,
                isLeadIn: true,
                warnings);
        }

        var waypoints = ImmutableArray.CreateBuilder<WorldMoveWaypoint>(pts.Length + 12);

        // Build pierce point and lead-in polyline.
        WorldMoveWaypoint pierceWp;
        List<Vec3D>? leadInPositions = null;
        if (effectiveLeadIn > 1e-6)
        {
            List<Vec3D> BuildLeadIn(double lengthMm, ImmutableArray<string>.Builder sink) => BuildLeadInPositions(
                entry.PositionMm,
                leadInDir,
                baseScrapDir,
                forwardTangent,
                entryNormal,
                centroid,
                lengthMm,
                options.LeadInShape,
                isInner,
                outerMinAllowedX,
                outerMaxAllowedX,
                contour,
                sink);

            leadInPositions = guards.Length > 0
                ? FitLeadToNeighbourClearance(
                    BuildLeadIn,
                    effectiveLeadIn,
                    guards,
                    requiredClearance,
                    entry.PositionMm,
                    contour,
                    "lead-in",
                    warnings)
                : BuildLeadIn(effectiveLeadIn, warnings);
        }

        if (leadInPositions is not null && leadInPositions.Count >= 2)
        {
            pierceWp = new WorldMoveWaypoint(
                ToolpathMoveKind.Rapid,
                leadInPositions[0],
                entry.SurfaceNormal,
                entry.CutFaceNormal,
                entry.BevelAngleDeg);
            waypoints.Add(pierceWp);

            for (int i = 1; i < leadInPositions.Count; i++)
            {
                waypoints.Add(new WorldMoveWaypoint(
                    ToolpathMoveKind.LeadIn,
                    leadInPositions[i],
                    entry.SurfaceNormal,
                    entry.CutFaceNormal,
                    entry.BevelAngleDeg));
            }
        }
        else
        {
            pierceWp = new WorldMoveWaypoint(
                ToolpathMoveKind.Rapid,
                entry.PositionMm,
                entry.SurfaceNormal,
                entry.CutFaceNormal,
                entry.BevelAngleDeg);
            waypoints.Add(pierceWp);
        }

        // Main cutting contour pass.
        if (pts.Length == 1)
        {
            waypoints.Add(ToWaypoint(ToolpathMoveKind.Cut, pts[0]));
        }
        else
        {
            for (int i = 1; i < pts.Length; i++)
            {
                waypoints.Add(ToWaypoint(ToolpathMoveKind.Cut, pts[i]));
            }

            if (contour.IsClosed)
            {
                waypoints.Add(ToWaypoint(ToolpathMoveKind.Cut, pts[0]));
            }
        }

        // Optional overcut along the start of a closed loop past closure.
        if (contour.IsClosed && options.OvercutLengthMm > 1e-6 && pts.Length >= 2)
        {
            int overcutStart = waypoints.Count;
            AppendOvercut(waypoints, pts, options.OvercutLengthMm);
            if (guards.Length > 0)
                TruncateOvercutForNeighbourClearance(waypoints, overcutStart, guards, requiredClearance, contour, warnings);
        }

        // Optional lead-out moving into scrap / interior away from the cut boundary.
        // Suppressed on shared common cuts so the laser never exits into the adjacent partner part.
        if (options.LeadOutLengthMm > 1e-6 && waypoints.Count > 1 && !contour.IsSharedCommonCut)
        {
            WorldMoveWaypoint exitWp = waypoints[^1];
            Vec3D exitNormal = NormalizeOrDefault(exitWp.SurfaceNormal, entryNormal);
            Vec3D leadOutDir;
            double effectiveLeadOut = options.LeadOutLengthMm;

            if (isInner)
            {
                leadOutDir = ProjectTangent(centroid - exitWp.PositionMm, exitNormal);
                if (leadOutDir.Length < 1e-6)
                    leadOutDir = leadInDir;

                double maxSafeOut = SmallHoleLeadSpanRatio * minSpan;
                if (maxSafeOut < effectiveLeadOut)
                    effectiveLeadOut = Math.Max(0.0, maxSafeOut);
            }
            else
            {
                bool scrapIsMinusX = contour.Kind == ContourKind.EndCutLeft
                    || string.Equals(contour.PartInstanceId, CommonCutDeduplicator.HeadTrimPartInstanceId, StringComparison.Ordinal);

                Vec3D scrapAxis = scrapIsMinusX
                    ? new Vec3D(-1.0, 0.0, 0.0)
                    : new Vec3D(1.0, 0.0, 0.0);

                leadOutDir = ProjectTangent(scrapAxis, exitNormal);
                if (leadOutDir.Length < 1e-6)
                    leadOutDir = scrapAxis;

                var (outMinX, outMaxX) = ComputeOuterAllowedXBounds(
                    exitWp.PositionMm.X,
                    scrapIsMinusX,
                    orderedParts,
                    input,
                    contour,
                    hasPrevBoundary: prevRightGuard is not null,
                    hasNextBoundary: nextLeftGuard is not null);

                effectiveLeadOut = ClampOuterLeadLengthForBounds(
                    exitWp.PositionMm.X,
                    leadOutDir.X,
                    effectiveLeadOut,
                    outMinX,
                    outMaxX,
                    contour,
                    isLeadIn: false,
                    warnings);
            }

            Vec3D leadOutTarget = exitWp.PositionMm + (leadOutDir * effectiveLeadOut);
            if (effectiveLeadOut > 1e-6 && guards.Length > 0)
            {
                Vec3D exitPos = exitWp.PositionMm;
                Vec3D outDir = leadOutDir;
                List<Vec3D>? fitted = FitLeadToNeighbourClearance(
                    (len, _) => [exitPos, exitPos + (outDir * len)],
                    effectiveLeadOut,
                    guards,
                    requiredClearance,
                    exitPos,
                    contour,
                    "lead-out",
                    warnings);

                if (fitted is null || fitted.Count < 2)
                {
                    effectiveLeadOut = 0.0;
                }
                else
                {
                    leadOutTarget = fitted[^1];
                    effectiveLeadOut = exitPos.DistanceTo(leadOutTarget);
                }
            }

            if (effectiveLeadOut > 1e-6)
            {
                waypoints.Add(new WorldMoveWaypoint(
                    ToolpathMoveKind.LeadOut,
                    leadOutTarget,
                    exitWp.SurfaceNormal,
                    exitWp.CutFaceNormal,
                    exitWp.BevelAngleDeg));
            }
        }

        return new LeadEquippedContour(contour, pierceWp, waypoints.ToImmutable());
    }

    /// <summary>
    /// Fits a lead polyline (built by <paramref name="build"/> for a given length) so that EVERY point
    /// along it (densely sampled) keeps at least <paramref name="requiredClearance"/> from every neighbour
    /// material boundary at its own azimuth. Returns the full lead when already safe, the longest safe
    /// shortened lead (bisection) with an advisory warning, or <c>null</c> (lead suppressed, pierce on
    /// contour) when the longest safe lead is below <see cref="MinUsefulLeadMm"/>.
    /// </summary>
    private static List<Vec3D>? FitLeadToNeighbourClearance(
        Func<double, ImmutableArray<string>.Builder, List<Vec3D>> build,
        double requestedLength,
        EndCutMaterialBoundary[] guards,
        double requiredClearance,
        Vec3D anchor,
        SequencedContour contour,
        string kindLabel,
        ImmutableArray<string>.Builder warnings)
    {
        var scratch = ImmutableArray.CreateBuilder<string>();
        bool IsSafe(double len)
        {
            scratch.Clear();
            List<Vec3D> candidate = build(len, scratch);
            return MinNeighbourClearance(candidate, guards, out _) >= requiredClearance - 1e-9;
        }

        if (IsSafe(requestedLength))
            return build(requestedLength, warnings);

        double lo = 0.0;
        double hi = requestedLength;
        for (int iter = 0; iter < ClearanceBisectionIterations; iter++)
        {
            double mid = 0.5 * (lo + hi);
            if (IsSafe(mid))
                lo = mid;
            else
                hi = mid;
        }

        double anchorClearance = MinNeighbourClearance([anchor], guards, out string? limitingPart);
        string neighbourLabel = limitingPart ?? "?";
        double reportedClearance = Math.Min(anchorClearance, 1e6);

        if (lo < MinUsefulLeadMm || !IsSafe(lo))
        {
            warnings.Add(FormattableString.Invariant(
                $"Contour '{contour.ContourId}' on part '{contour.PartInstanceId}': outer {kindLabel} SUPPRESSED (pierce/exit on contour) - longest lead keeping >= {requiredClearance:F2} mm (kerf/2 + {NeighbourClearanceMarginMm:F2}) clearance from neighbour part '{neighbourLabel}' material is {lo:F2} mm < minimal useful lead {MinUsefulLeadMm:F2} mm (contour-to-neighbour clearance at anchor {reportedClearance:F2} mm). Advisory: verify pierce quality on this interlocked boundary."));
            return null;
        }

        List<Vec3D> fitted = build(lo, warnings);
        warnings.Add(FormattableString.Invariant(
            $"Contour '{contour.ContourId}' on part '{contour.PartInstanceId}': outer {kindLabel} shortened from {requestedLength:F2} mm to {lo:F2} mm to keep >= {requiredClearance:F2} mm (kerf/2 + {NeighbourClearanceMarginMm:F2}) clearance from neighbour part '{neighbourLabel}' material (per-azimuth end-cut boundary; contour-to-neighbour clearance at anchor {reportedClearance:F2} mm)."));
        return fitted;
    }

    private static void TruncateOvercutForNeighbourClearance(
        ImmutableArray<WorldMoveWaypoint>.Builder waypoints,
        int overcutStart,
        EndCutMaterialBoundary[] guards,
        double requiredClearance,
        SequencedContour contour,
        ImmutableArray<string>.Builder warnings)
    {
        for (int i = Math.Max(1, overcutStart); i < waypoints.Count; i++)
        {
            if (waypoints[i].Kind != ToolpathMoveKind.Overcut)
                continue;

            List<Vec3D> seg = [waypoints[i - 1].PositionMm, waypoints[i].PositionMm];
            if (MinNeighbourClearance(seg, guards, out string? limitingPart) >= requiredClearance - 1e-9)
                continue;

            int removed = waypoints.Count - i;
            for (int r = waypoints.Count - 1; r >= i; r--)
                waypoints.RemoveAt(r);

            warnings.Add(FormattableString.Invariant(
                $"Contour '{contour.ContourId}' on part '{contour.PartInstanceId}': overcut truncated ({removed} waypoint(s) dropped) to keep >= {requiredClearance:F2} mm clearance from neighbour part '{limitingPart ?? "?"}' material."));
            return;
        }
    }

    /// <summary>
    /// Minimum signed X clearance (mm) from neighbour material over a densely sampled polyline
    /// (positive = outside material). Returns a large finite value when no guard applies.
    /// </summary>
    internal static double MinNeighbourClearance(
        IReadOnlyList<Vec3D> polyline,
        EndCutMaterialBoundary[] guards,
        out string? limitingPartId)
    {
        limitingPartId = null;
        double minClearance = EndCutMaterialBoundary.FarClearanceMm;
        if (polyline.Count == 0 || guards.Length == 0)
            return minClearance;

        void Evaluate(Vec3D p, ref double best, ref string? who)
        {
            foreach (var g in guards)
            {
                double c = g.ClearanceAt(p, out _);
                if (c < best)
                {
                    best = c;
                    who = g.PartInstanceId;
                }
            }
        }

        Evaluate(polyline[0], ref minClearance, ref limitingPartId);
        for (int i = 1; i < polyline.Count; i++)
        {
            Vec3D a = polyline[i - 1];
            Vec3D b = polyline[i];
            double len = a.DistanceTo(b);
            int n = double.IsFinite(len) ? Math.Max(1, (int)Math.Ceiling(len / ClearanceSampleStepMm)) : 1;
            n = Math.Min(n, 10_000);
            for (int s = 1; s <= n; s++)
            {
                double t = (double)s / n;
                Evaluate(a + ((b - a) * t), ref minClearance, ref limitingPartId);
            }
        }

        return minClearance;
    }

    private static Vec3D ComputeAngledLinearLeadDir(
        Vec3D baseScrapDir,
        Vec3D forwardTangent,
        Vec3D surfaceNormal,
        double leadInAngleDeg)
    {
        if (!double.IsFinite(leadInAngleDeg) || leadInAngleDeg <= 0.0 || leadInAngleDeg >= 180.0)
            return baseScrapDir;

        if (forwardTangent.Length <= 0.5)
            return baseScrapDir;

        Vec3D inwardPerp = ProjectTangent(Vec3D.Cross(surfaceNormal, forwardTangent), surfaceNormal);
        if (inwardPerp.Length <= 0.5)
            return baseScrapDir;

        if (Vec3D.Dot(inwardPerp, baseScrapDir) < 0.0)
            inwardPerp = -inwardPerp;

        if (Vec3D.Dot(inwardPerp, baseScrapDir) <= 0.25)
            return baseScrapDir;

        double rad = leadInAngleDeg * (Math.PI / 180.0);
        // Lead-in travel vector (entry - pierce) meets forwardTangent at angle leadInAngleDeg,
        // so (pierce - entry) = sin(theta) * inwardPerp - cos(theta) * forwardTangent.
        Vec3D angled = ((inwardPerp * Math.Sin(rad)) - (forwardTangent * Math.Cos(rad))).Normalized();
        return angled.Length > 0.5 ? angled : baseScrapDir;
    }

    private static List<Vec3D> BuildLeadInPositions(
        Vec3D entryPos,
        Vec3D leadInDir,
        Vec3D baseScrapDir,
        Vec3D forwardTangent,
        Vec3D surfaceNormal,
        Vec3D centroid,
        double lengthMm,
        LeadShape shape,
        bool isInner,
        double outerMinAllowedX,
        double outerMaxAllowedX,
        SequencedContour contour,
        ImmutableArray<string>.Builder warnings)
    {
        if (shape == LeadShape.Arc && forwardTangent.Length > 0.5)
        {
            // Construct a quarter-circle arc of radius R <= lengthMm that arrives tangentially
            // into entryPos along forwardTangent from the scrap/inward side.
            Vec3D inwardPerp = Vec3D.Cross(surfaceNormal, forwardTangent).Normalized();
            if (Vec3D.Dot(inwardPerp, baseScrapDir) < 0.0)
                inwardPerp = -inwardPerp;

            if (inwardPerp.Length > 0.5 && Vec3D.Dot(inwardPerp, baseScrapDir) > 0.25)
            {
                double r = lengthMm;

                if (!isInner)
                {
                    // Compute exact maximum safe quarter-arc radius so EVERY waypoint (including
                    // analytical curve extrema on [0, pi/2]) stays strictly inside [outerMinAllowedX, outerMaxAllowedX].
                    r = ClampArcRadiusForOuterBounds(
                        entryPos.X,
                        inwardPerp.X,
                        -forwardTangent.X,
                        lengthMm,
                        outerMinAllowedX,
                        outerMaxAllowedX);
                }

                if (r > 1e-3 && (isInner || r >= 0.05 * lengthMm))
                {
                    Vec3D arcCenter = entryPos + (inwardPerp * r);
                    Vec3D candidatePierce = arcCenter - (forwardTangent * r);

                    bool safe = isInner
                        ? candidatePierce.DistanceTo(centroid) < entryPos.DistanceTo(centroid) - 1e-6
                        : IsOuterXWithinBounds(candidatePierce.X, outerMinAllowedX, outerMaxAllowedX);

                    if (safe)
                    {
                        var arcPoints = new List<Vec3D>(ArcLeadSegments + 1);
                        for (int s = 0; s <= ArcLeadSegments; s++)
                        {
                            double phi = (Math.PI * 0.5) * (1.0 - ((double)s / ArcLeadSegments));
                            Vec3D p = arcCenter
                                - (inwardPerp * (r * Math.Cos(phi)))
                                - (forwardTangent * (r * Math.Sin(phi)));
                            arcPoints.Add(p);
                        }

                        arcPoints[^1] = entryPos;

                        if (isInner || AllOuterPointsWithinBounds(arcPoints, outerMinAllowedX, outerMaxAllowedX))
                        {
                            if (!isInner && r < lengthMm - 1e-6)
                            {
                                warnings.Add(FormattableString.Invariant(
                                    $"Contour '{contour.ContourId}' on part '{contour.PartInstanceId}': arc lead-in radius clamped from {lengthMm:F2} mm to {r:F2} mm to stay within stock/clamp/neighbor bounds."));
                            }

                            return arcPoints;
                        }
                    }
                }

                // Fallback smooth quadratic Bezier curve starting strictly along baseScrapDir
                // when a sharp corner or tight neighbor gap prevents a full quarter-arc.
                Vec3D lateral = Vec3D.Dot(forwardTangent, baseScrapDir) >= 0.0
                    ? forwardTangent
                    : -forwardTangent;
                double rCurve = lengthMm;

                if (!isInner)
                {
                    // Convex hull of quadratic Bezier is {entryPos, control, pierce}: bounding both
                    // pierce.X and control.X strictly inside [outerMinAllowedX, outerMaxAllowedX]
                    // guarantees every Bezier waypoint lies inside bounds.
                    double pierceCoeffX = baseScrapDir.X;
                    double controlCoeffX = (0.5 * baseScrapDir.X) + (0.15 * lateral.X);
                    rCurve = ClampRadiusForLinearCoeffs(
                        entryPos.X,
                        rCurve,
                        outerMinAllowedX,
                        outerMaxAllowedX,
                        pierceCoeffX,
                        controlCoeffX);
                }

                if (rCurve > 1e-3 && (isInner || rCurve >= 0.05 * lengthMm))
                {
                    Vec3D pierce = entryPos + (baseScrapDir * rCurve);
                    Vec3D control = entryPos + (baseScrapDir * (0.5 * rCurve)) + (lateral * (0.15 * rCurve));
                    var curvePoints = new List<Vec3D>(ArcLeadSegments + 1);
                    for (int s = 0; s <= ArcLeadSegments; s++)
                    {
                        double u = (double)s / ArcLeadSegments;
                        double om = 1.0 - u;
                        Vec3D p = (pierce * (om * om)) + (control * (2.0 * om * u)) + (entryPos * (u * u));
                        curvePoints.Add(p);
                    }

                    curvePoints[0] = pierce;
                    curvePoints[^1] = entryPos;

                    if (isInner || AllOuterPointsWithinBounds(curvePoints, outerMinAllowedX, outerMaxAllowedX))
                    {
                        if (!isInner && rCurve < lengthMm - 1e-6)
                        {
                            warnings.Add(FormattableString.Invariant(
                                $"Contour '{contour.ContourId}' on part '{contour.PartInstanceId}': arc lead-in fallback curve clamped from {lengthMm:F2} mm to {rCurve:F2} mm to stay within stock/clamp/neighbor bounds."));
                        }

                        return curvePoints;
                    }
                }
            }
        }

        // Bounded linear lead-in along leadInDir from pierce point to entry point.
        double linearLen = lengthMm;
        if (!isInner)
        {
            linearLen = ClampRadiusForLinearCoeffs(
                entryPos.X,
                lengthMm,
                outerMinAllowedX,
                outerMaxAllowedX,
                leadInDir.X);
        }

        return
        [
            entryPos + (leadInDir * linearLen),
            entryPos,
        ];
    }

    private static double ClampArcRadiusForOuterBounds(
        double entryX,
        double a,
        double b,
        double requestedRadius,
        double minAllowedX,
        double maxAllowedX)
    {
        // Arc X displacement from entryX is r * f(phi), f(phi) = a * (1 - cos(phi)) + b * sin(phi), phi in [0, pi/2].
        double minF = 0.0;
        double maxF = 0.0;

        void SampleF(double phi)
        {
            double f = (a * (1.0 - Math.Cos(phi))) + (b * Math.Sin(phi));
            if (f < minF) minF = f;
            if (f > maxF) maxF = f;
        }

        for (int s = 0; s <= ArcLeadSegments; s++)
        {
            SampleF((Math.PI * 0.5) * (1.0 - ((double)s / ArcLeadSegments)));
        }

        // Exact analytical extremum where f'(phi) = a*sin(phi) + b*cos(phi) = 0 => tan(phi) = -b / a.
        if (Math.Abs(a) > 1e-9 || Math.Abs(b) > 1e-9)
        {
            double phiStar = Math.Atan2(-b, a);
            if (phiStar > 0.0 && phiStar < Math.PI * 0.5)
                SampleF(phiStar);
            double phiStar2 = phiStar + Math.PI;
            if (phiStar2 > 0.0 && phiStar2 < Math.PI * 0.5)
                SampleF(phiStar2);
        }

        return ClampRadiusForLinearCoeffs(entryX, requestedRadius, minAllowedX, maxAllowedX, minF, maxF);
    }

    private static double ClampRadiusForLinearCoeffs(
        double entryX,
        double requestedRadius,
        double minAllowedX,
        double maxAllowedX,
        params double[] xCoeffs)
    {
        double rMax = Math.Max(0.0, requestedRadius);
        foreach (double c in xCoeffs)
        {
            if (c > 1e-9 && double.IsFinite(maxAllowedX))
            {
                double allowed = (maxAllowedX - entryX) / c;
                rMax = Math.Min(rMax, Math.Max(0.0, allowed));
            }
            else if (c < -1e-9 && double.IsFinite(minAllowedX))
            {
                double allowed = (entryX - minAllowedX) / (-c);
                rMax = Math.Min(rMax, Math.Max(0.0, allowed));
            }
        }

        return Math.Max(0.0, rMax);
    }

    private static bool IsOuterXWithinBounds(double x, double minAllowedX, double maxAllowedX) =>
        double.IsFinite(x)
        && x >= minAllowedX - 1e-6
        && x <= maxAllowedX + 1e-6;

    private static bool AllOuterPointsWithinBounds(List<Vec3D> points, double minAllowedX, double maxAllowedX)
    {
        for (int i = 0; i < points.Count; i++)
        {
            if (!IsOuterXWithinBounds(points[i].X, minAllowedX, maxAllowedX))
                return false;
        }

        return true;
    }

    private static (double MinAllowedX, double MaxAllowedX) ComputeOuterAllowedXBounds(
        double baseX,
        bool scrapIsMinusX,
        ExtractedPartContours[] orderedParts,
        StockContourInput input,
        SequencedContour contour,
        bool hasPrevBoundary,
        bool hasNextBoundary)
    {
        double minAllowedX = MinOuterXMarginMm;
        double maxAllowedX = input.StockLengthMm + MaxOuterXOverrunMm;

        if (input.RightClampDeadzoneMm > 0.0)
        {
            double clampLimit = input.StockLengthMm - input.RightClampDeadzoneMm + DeadzoneLeadMarginMm;
            // Only clamp the lead-in/out when the contour anchor itself is safely outside the deadzone;
            // genuine deadzone violations of the contour must still fail BeforeExportValidator.
            if (baseX <= clampLimit)
            {
                maxAllowedX = Math.Min(maxAllowedX, clampLimit);
            }
        }

        // Keep outer lead-in/out strictly on the scrap half-space so curved arcs never dip
        // backwards across baseX into this contour's own finished part body.
        if (scrapIsMinusX)
        {
            if (baseX >= minAllowedX)
                maxAllowedX = Math.Min(maxAllowedX, baseX);
        }
        else
        {
            if (baseX <= maxAllowedX)
                minAllowedX = Math.Max(minAllowedX, baseX);
        }

        // Clamp HeadTrim away from the first placed part so it never enters Part 1.
        if (string.Equals(contour.PartInstanceId, CommonCutDeduplicator.HeadTrimPartInstanceId, StringComparison.Ordinal)
            && orderedParts.Length > 0)
        {
            double firstStartX = orderedParts[0].StartMm;
            if (baseX <= firstStartX + 1e-6)
                maxAllowedX = Math.Min(maxAllowedX, firstStartX);
        }

        // Clamp EndCutLeft away from any preceding non-shared part on the bar so we never gouge it.
        // Axial bounding-box fallback ONLY when the neighbour has no real end-cut contour: otherwise the
        // exact per-azimuth EndCutMaterialBoundary guard (kerf/2 + margin) governs, which is both safe
        // and correct for interlocked/tucked ends whose axial spans overlap.
        if (!hasPrevBoundary && contour.PartOrderIndex > 0 && contour.PartOrderIndex < orderedParts.Length)
        {
            ExtractedPartContours prevPart = orderedParts[contour.PartOrderIndex - 1];
            double prevEndX = prevPart.StartMm + prevPart.LengthMm;
            if (baseX >= prevEndX - 1e-6)
                minAllowedX = Math.Max(minAllowedX, prevEndX);
        }

        // Clamp EndCutRight away from any following part on the bar so we never gouge it.
        if (!hasNextBoundary && contour.PartOrderIndex >= 0 && contour.PartOrderIndex + 1 < orderedParts.Length)
        {
            ExtractedPartContours nextPart = orderedParts[contour.PartOrderIndex + 1];
            if (baseX <= nextPart.StartMm + 1e-6)
                maxAllowedX = Math.Min(maxAllowedX, nextPart.StartMm);
        }

        return (minAllowedX, maxAllowedX);
    }

    private static double ClampOuterLeadLengthForBounds(
        double baseX,
        double dirX,
        double requestedLength,
        double minAllowedX,
        double maxAllowedX,
        SequencedContour contour,
        bool isLeadIn,
        ImmutableArray<string>.Builder warnings)
    {
        if (requestedLength <= 0.0 || Math.Abs(dirX) < 1e-9)
            return requestedLength;

        double targetX = baseX + (dirX * requestedLength);
        double clampedLength = requestedLength;

        if (dirX < 0.0 && targetX < minAllowedX && baseX >= minAllowedX - 1e-6)
        {
            clampedLength = Math.Max(0.0, (baseX - minAllowedX) / Math.Abs(dirX));
        }
        else if (dirX > 0.0 && targetX > maxAllowedX && baseX <= maxAllowedX + 1e-6)
        {
            clampedLength = Math.Max(0.0, (maxAllowedX - baseX) / dirX);
        }

        if (clampedLength < requestedLength - 1e-6)
        {
            string kindLabel = isLeadIn ? "lead-in" : "lead-out";
            warnings.Add(FormattableString.Invariant(
                $"Contour '{contour.ContourId}' on part '{contour.PartInstanceId}': outer {kindLabel} length clamped from {requestedLength:F2} mm to {clampedLength:F2} mm to stay within stock/clamp/neighbor bounds."));
        }

        return clampedLength;
    }

    private static void AppendOvercut(
        ImmutableArray<WorldMoveWaypoint>.Builder waypoints,
        ImmutableArray<ContourSamplePoint> closedPoints,
        double overcutLengthMm)
    {
        int n = closedPoints.Length;
        double remaining = overcutLengthMm;

        for (int i = 0; i < n && remaining > 1e-6; i++)
        {
            ContourSamplePoint a = closedPoints[i];
            ContourSamplePoint b = closedPoints[(i + 1) % n];
            double segLen = a.PositionMm.DistanceTo(b.PositionMm);
            if (segLen <= 1e-9)
                continue;

            if (segLen <= remaining + 1e-9)
            {
                waypoints.Add(ToWaypoint(ToolpathMoveKind.Overcut, b));
                remaining -= segLen;
            }
            else
            {
                double t = remaining / segLen;
                Vec3D pos = a.PositionMm + ((b.PositionMm - a.PositionMm) * t);
                Vec3D surfN = NormalizeOrDefault(
                    a.SurfaceNormal + ((b.SurfaceNormal - a.SurfaceNormal) * t),
                    a.SurfaceNormal);
                Vec3D cutN = NormalizeOrDefault(
                    a.CutFaceNormal + ((b.CutFaceNormal - a.CutFaceNormal) * t),
                    a.CutFaceNormal);
                double bevel = a.BevelAngleDeg + ((b.BevelAngleDeg - a.BevelAngleDeg) * t);

                waypoints.Add(new WorldMoveWaypoint(
                    ToolpathMoveKind.Overcut,
                    pos,
                    surfN,
                    cutN,
                    bevel));
                break;
            }
        }
    }

    private static double ComputeMinSurfaceSpan(
        ImmutableArray<ContourSamplePoint> points,
        Vec3D centroid,
        Vec3D entryPos,
        Vec3D entryNormal,
        Vec3D leadInDir)
    {
        if (points.Length < 2)
            return 0.0;

        Vec3D avgN = Vec3D.Zero;
        foreach (var pt in points)
            avgN += pt.SurfaceNormal;

        Vec3D planeNormal = avgN.Length > 1e-6 ? avgN.Normalized() : entryNormal;
        Vec3D u = ProjectTangent(Vec3D.UnitX, planeNormal);
        if (u.Length < 1e-6)
            u = ProjectTangent(Vec3D.UnitY, planeNormal);
        Vec3D v = Vec3D.Cross(planeNormal, u).Normalized();

        double minU = double.PositiveInfinity, maxU = double.NegativeInfinity;
        double minV = double.PositiveInfinity, maxV = double.NegativeInfinity;
        double minLead = double.PositiveInfinity, maxLead = double.NegativeInfinity;

        foreach (var pt in points)
        {
            Vec3D relC = pt.PositionMm - centroid;
            double pu = Vec3D.Dot(relC, u);
            double pv = Vec3D.Dot(relC, v);
            if (pu < minU) minU = pu;
            if (pu > maxU) maxU = pu;
            if (pv < minV) minV = pv;
            if (pv > maxV) maxV = pv;

            double pl = Vec3D.Dot(pt.PositionMm - entryPos, leadInDir);
            if (pl < minLead) minLead = pl;
            if (pl > maxLead) maxLead = pl;
        }

        double uSpan = maxU - minU;
        double vSpan = maxV - minV;
        double leadSpan = maxLead - minLead;

        double minSpan = Math.Min(uSpan, vSpan);
        if (leadSpan > 1e-6)
            minSpan = Math.Min(minSpan, leadSpan);

        return Math.Max(0.0, minSpan);
    }

    private static Vec3D ComputeCentroid(ImmutableArray<ContourSamplePoint> points)
    {
        if (points.IsDefaultOrEmpty)
            return Vec3D.Zero;

        double sx = 0.0, sy = 0.0, sz = 0.0;
        foreach (var pt in points)
        {
            sx += pt.PositionMm.X;
            sy += pt.PositionMm.Y;
            sz += pt.PositionMm.Z;
        }

        double inv = 1.0 / points.Length;
        return new Vec3D(sx * inv, sy * inv, sz * inv);
    }

    private static Vec3D ProjectTangent(Vec3D vector, Vec3D unitNormal)
    {
        Vec3D projected = vector - (unitNormal * Vec3D.Dot(vector, unitNormal));
        return projected.Normalized();
    }

    private static Vec3D NormalizeOrDefault(Vec3D vector, Vec3D fallback)
    {
        Vec3D n = vector.Normalized();
        return n.Length > 1e-6 ? n : fallback;
    }

    private static WorldMoveWaypoint ToWaypoint(ToolpathMoveKind kind, ContourSamplePoint pt) =>
        new(kind, pt.PositionMm, pt.SurfaceNormal, pt.CutFaceNormal, pt.BevelAngleDeg);
}

/// <summary>
/// Exact per-azimuth end-cut material boundary of one placed part, built from its REAL 3D end-cut
/// contour polylines (closed tube loops or open-profile passes). For a query point the boundary X is
/// interpolated on the closest boundary segment in the (Y, Z) section plane, which equals "the
/// boundary at the same azimuth" on round/rectangular tubes and "nearest boundary in the section
/// plane" on open profiles. Ties (axial boundary edges with zero section length) resolve to the most
/// conservative X (deepest material extent). Used by <see cref="LeadInOutGenerator"/> to keep leads
/// clear of neighbour parts and by <see cref="BeforeExportValidator"/>'s fail-closed NEIGHBOUR-GOUGE gate.
/// </summary>
internal sealed class EndCutMaterialBoundary
{
    /// <summary>Finite sentinel clearance for points that cannot touch this part's material.</summary>
    public const double FarClearanceMm = 1e9;

    private const double TieToleranceMm = 1e-3;
    private const double MinProjectionDistanceMm = 3.0;
    private const double ProjectionExtentRatio = 0.35;

    private readonly Vec3D[] segA;
    private readonly Vec3D[] segB;
    private readonly double maxProjectionDistanceMm;

    private EndCutMaterialBoundary(
        string partInstanceId,
        bool materialBelow,
        Vec3D[] segA,
        Vec3D[] segB,
        double fallbackBoundaryX,
        double farLimitX,
        double maxProjectionDistanceMm)
    {
        PartInstanceId = partInstanceId;
        MaterialBelow = materialBelow;
        this.segA = segA;
        this.segB = segB;
        FallbackBoundaryX = fallbackBoundaryX;
        FarLimitX = farLimitX;
        this.maxProjectionDistanceMm = maxProjectionDistanceMm;
    }

    /// <summary>Owning part instance id.</summary>
    public string PartInstanceId { get; }

    /// <summary>
    /// <c>true</c>: the part's material lies at X &lt;= boundary (this is the part's RIGHT end, guarding the
    /// following part); <c>false</c>: material lies at X &gt;= boundary (LEFT end, guarding the preceding part).
    /// </summary>
    public bool MaterialBelow { get; }

    /// <summary>Axial bounding-box boundary used when a query point is far from every boundary segment.</summary>
    public double FallbackBoundaryX { get; }

    /// <summary>Opposite (far) end of the part: points beyond it cannot be inside this part's material.</summary>
    public double FarLimitX { get; }

    public int SegmentCount => segA.Length;

    public static EndCutMaterialBoundary? Create(
        string partInstanceId,
        bool materialBelow,
        IEnumerable<(IReadOnlyList<Vec3D> Points, bool IsClosed)> polylines,
        double fallbackBoundaryX,
        double farLimitX)
    {
        var a = new List<Vec3D>();
        var b = new List<Vec3D>();
        double minY = double.MaxValue, maxY = double.MinValue;
        double minZ = double.MaxValue, maxZ = double.MinValue;
        double minX = double.MaxValue, maxX = double.MinValue;

        foreach (var (points, isClosed) in polylines)
        {
            if (points is null || points.Count == 0)
                continue;

            var finite = new List<Vec3D>(points.Count);
            foreach (var p in points)
            {
                if (!p.IsFinite)
                    continue;
                finite.Add(p);
                minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
                minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
                minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
            }

            if (finite.Count == 0)
                continue;

            if (finite.Count == 1)
            {
                a.Add(finite[0]);
                b.Add(finite[0]);
                continue;
            }

            for (int i = 0; i + 1 < finite.Count; i++)
            {
                a.Add(finite[i]);
                b.Add(finite[i + 1]);
            }

            if (isClosed && finite.Count > 2)
            {
                a.Add(finite[^1]);
                b.Add(finite[0]);
            }
        }

        if (a.Count == 0)
            return null;

        double extent = Math.Max(maxY - minY, maxZ - minZ);
        double maxProj = Math.Max(MinProjectionDistanceMm, ProjectionExtentRatio * (double.IsFinite(extent) ? extent : 0.0));

        double fallback = double.IsFinite(fallbackBoundaryX)
            ? fallbackBoundaryX
            : (materialBelow ? maxX : minX);
        double far = double.IsFinite(farLimitX)
            ? farLimitX
            : (materialBelow ? double.MinValue : double.MaxValue);

        // A bounding box fallback must never be less conservative than the real contour extent.
        fallback = materialBelow ? Math.Max(fallback, maxX) : Math.Min(fallback, minX);

        return new EndCutMaterialBoundary(partInstanceId, materialBelow, a.ToArray(), b.ToArray(), fallback, far, maxProj);
    }

    /// <summary>Creates a planar axial fallback boundary when a part has no explicit end-cut contour.</summary>
    public static EndCutMaterialBoundary? CreatePlanar(
        string partInstanceId,
        bool materialBelow,
        double boundaryX,
        double farLimitX)
    {
        if (!double.IsFinite(boundaryX))
            return null;

        double far = double.IsFinite(farLimitX)
            ? farLimitX
            : (materialBelow ? double.MinValue : double.MaxValue);

        return new EndCutMaterialBoundary(
            partInstanceId,
            materialBelow,
            Array.Empty<Vec3D>(),
            Array.Empty<Vec3D>(),
            boundaryX,
            far,
            maxProjectionDistanceMm: -1.0);
    }

    /// <summary>Boundary X of this part's material at the azimuth / section position of <paramref name="p"/>.</summary>
    public double BoundaryXAt(Vec3D p)
    {
        if (segA.Length == 0)
            return FallbackBoundaryX;

        double best = double.MaxValue;
        for (int i = 0; i < segA.Length; i++)
        {
            double d = SectionDistance(i, p, out _);
            if (d < best)
                best = d;
        }

        if (!(best <= maxProjectionDistanceMm))
            return FallbackBoundaryX;

        double bx = MaterialBelow ? double.MinValue : double.MaxValue;
        for (int i = 0; i < segA.Length; i++)
        {
            double d = SectionDistance(i, p, out double x);
            if (d > best + TieToleranceMm)
                continue;
            bx = MaterialBelow ? Math.Max(bx, x) : Math.Min(bx, x);
        }

        return double.IsFinite(bx) && bx > double.MinValue && bx < double.MaxValue ? bx : FallbackBoundaryX;
    }

    /// <summary>
    /// Signed axial clearance of <paramref name="p"/> from this part's material (positive = outside by
    /// that many mm; negative = penetration depth). Always finite.
    /// </summary>
    public double ClearanceAt(Vec3D p, out double boundaryX)
    {
        boundaryX = FallbackBoundaryX;
        if (!p.IsFinite)
            return -FarClearanceMm;

        if (MaterialBelow ? p.X < FarLimitX : p.X > FarLimitX)
            return FarClearanceMm;

        boundaryX = BoundaryXAt(p);
        return MaterialBelow ? p.X - boundaryX : boundaryX - p.X;
    }

    private double SectionDistance(int i, Vec3D p, out double x)
    {
        Vec3D a = segA[i];
        Vec3D b = segB[i];
        double dy = b.Y - a.Y;
        double dz = b.Z - a.Z;
        double len2 = (dy * dy) + (dz * dz);
        if (len2 <= 1e-12)
        {
            x = MaterialBelow ? Math.Max(a.X, b.X) : Math.Min(a.X, b.X);
            double ey = p.Y - a.Y;
            double ez = p.Z - a.Z;
            return Math.Sqrt((ey * ey) + (ez * ez));
        }

        double t = (((p.Y - a.Y) * dy) + ((p.Z - a.Z) * dz)) / len2;
        t = Math.Clamp(t, 0.0, 1.0);
        double cy = a.Y + (t * dy);
        double cz = a.Z + (t * dz);
        x = a.X + (t * (b.X - a.X));
        double qy = p.Y - cy;
        double qz = p.Z - cz;
        return Math.Sqrt((qy * qy) + (qz * qz));
    }
}
