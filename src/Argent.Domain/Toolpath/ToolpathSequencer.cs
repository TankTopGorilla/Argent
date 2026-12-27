using System.Collections.Immutable;

namespace Argent.Domain.Toolpath;

/// <summary>One contour ordered for execution with its optimal starting vertex selected.</summary>
public sealed record SequencedContour(
    int SequenceOrder,
    string PartInstanceId,
    int PartOrderIndex,
    string ContourId,
    ContourKind Kind,
    bool IsClosed,
    bool IsOuterContour,
    bool IsSharedCommonCut,
    string? CommonCutPartnerId,
    ImmutableArray<ContourSamplePoint> Points);

/// <summary>
/// Stage 2 of the pure-domain laser toolpath pipeline:
/// sequences head-trim first, then part-by-part head-to-tail along the bar,
/// cutting all inner features (nearest-neighbor by X and rotary delta) strictly before
/// outer/end cuts (EndCutLeft before EndCutRight/Cutoff), and rotating closed contour
/// start vertices to minimize linear + rotary travel while preferring smooth mid-points.
/// </summary>
public static class ToolpathSequencer
{
    private const double RotaryWeightMmPerDeg = 0.5;
    private const double CostTieTolerance = 1e-3;

    public static ImmutableArray<SequencedContour> Sequence(DeduplicationResult deduplicated)
    {
        ArgumentNullException.ThrowIfNull(deduplicated);

        var result = ImmutableArray.CreateBuilder<SequencedContour>();
        double curX = 0.0;
        double curThetaDeg = 0.0;
        int sequenceOrder = 1;

        // (a) Head-trim cutoff(s) strictly first if present.
        foreach (var trim in deduplicated.EffectiveHeadTrimContours)
        {
            SequencedContour scheduled = ScheduleContour(
                trim,
                sequenceOrder++,
                ref curX,
                ref curThetaDeg);
            result.Add(scheduled);
        }

        // (b) Part-by-part ordered head-to-tail along bar (already sorted by StartMm ascending).
        foreach (var part in deduplicated.Parts)
        {
            if (part.Contours.IsDefaultOrEmpty)
                continue;

            var innerPool = new List<DeduplicatedContour>();
            var outerLeftPool = new List<DeduplicatedContour>();
            var outerRightPool = new List<DeduplicatedContour>();
            var outerCutoffPool = new List<DeduplicatedContour>();

            foreach (var dc in part.Contours)
            {
                if (IsInnerKind(dc.Contour.Kind))
                {
                    innerPool.Add(dc);
                }
                else
                {
                    switch (dc.Contour.Kind)
                    {
                        case ContourKind.EndCutLeft:
                            outerLeftPool.Add(dc);
                            break;
                        case ContourKind.EndCutRight:
                            outerRightPool.Add(dc);
                            break;
                        default:
                            outerCutoffPool.Add(dc);
                            break;
                    }
                }
            }

            // (c) & (d) All inner contours strictly before outer/end contours, greedy nearest-neighbor.
            ScheduleNearestNeighborPool(innerPool, result, ref sequenceOrder, ref curX, ref curThetaDeg);

            // (f) Outer/end cuts: EndCutLeft before EndCutRight before Cutoff.
            ScheduleNearestNeighborPool(outerLeftPool, result, ref sequenceOrder, ref curX, ref curThetaDeg);
            ScheduleNearestNeighborPool(outerRightPool, result, ref sequenceOrder, ref curX, ref curThetaDeg);
            ScheduleNearestNeighborPool(outerCutoffPool, result, ref sequenceOrder, ref curX, ref curThetaDeg);
        }

        return result.ToImmutable();
    }

    public static bool IsInnerKind(ContourKind kind) =>
        kind is ContourKind.InnerHole or ContourKind.InnerSlot or ContourKind.InnerCutout;

    private static void ScheduleNearestNeighborPool(
        List<DeduplicatedContour> pool,
        ImmutableArray<SequencedContour>.Builder output,
        ref int sequenceOrder,
        ref double curX,
        ref double curThetaDeg)
    {
        while (pool.Count > 0)
        {
            int bestIdx = 0;
            double bestCost = double.PositiveInfinity;
            double bestSmoothness = double.NegativeInfinity;

            for (int i = 0; i < pool.Count; i++)
            {
                var candidate = pool[i];
                var normalized = NormalizePoints(candidate.Contour.Points, candidate.Contour.IsClosed);
                var (_, cost, smoothness) = FindBestEntryVertex(
                    normalized,
                    candidate.Contour.IsClosed,
                    curX,
                    curThetaDeg);

                if (cost < bestCost - CostTieTolerance
                    || (Math.Abs(cost - bestCost) <= CostTieTolerance && smoothness > bestSmoothness + 1e-6))
                {
                    bestCost = cost;
                    bestSmoothness = smoothness;
                    bestIdx = i;
                }
            }

            DeduplicatedContour chosen = pool[bestIdx];
            pool.RemoveAt(bestIdx);
            output.Add(ScheduleContour(chosen, sequenceOrder++, ref curX, ref curThetaDeg));
        }
    }

    private static SequencedContour ScheduleContour(
        DeduplicatedContour item,
        int sequenceOrder,
        ref double curX,
        ref double curThetaDeg)
    {
        var normalized = NormalizePoints(item.Contour.Points, item.Contour.IsClosed);
        ImmutableArray<ContourSamplePoint> orderedPoints = normalized;

        if (item.Contour.IsClosed && normalized.Length > 1)
        {
            var (bestStartIdx, _, _) = FindBestEntryVertex(normalized, isClosed: true, curX, curThetaDeg);
            if (bestStartIdx > 0)
            {
                orderedPoints = Rotate(normalized, bestStartIdx);
            }
        }

        if (orderedPoints.Length > 0)
        {
            // Closed contour exits back at its starting vertex; open contour exits at its last vertex.
            ContourSamplePoint exitPt = item.Contour.IsClosed ? orderedPoints[0] : orderedPoints[^1];
            curX = exitPt.PositionMm.X;
            curThetaDeg = ComputeRotaryAngleDeg(exitPt.SurfaceNormal, curThetaDeg);
        }

        return new SequencedContour(
            SequenceOrder: sequenceOrder,
            PartInstanceId: item.PartInstanceId,
            PartOrderIndex: item.PartOrderIndex,
            ContourId: item.Contour.ContourId,
            Kind: item.Contour.Kind,
            IsClosed: item.Contour.IsClosed,
            IsOuterContour: item.Contour.IsOuterContour,
            IsSharedCommonCut: item.IsSharedCommonCut,
            CommonCutPartnerId: item.CommonCutPartnerId,
            Points: orderedPoints);
    }

    private static (int Index, double Cost, double Smoothness) FindBestEntryVertex(
        ImmutableArray<ContourSamplePoint> points,
        bool isClosed,
        double curX,
        double curThetaDeg)
    {
        if (points.IsDefaultOrEmpty)
            return (0, 0.0, 0.0);

        if (!isClosed || points.Length == 1)
        {
            double cost0 = TravelCost(points[0], curX, curThetaDeg);
            return (0, cost0, 0.0);
        }

        int bestIdx = 0;
        double bestCost = double.PositiveInfinity;
        double bestSmoothness = double.NegativeInfinity;

        for (int i = 0; i < points.Length; i++)
        {
            double cost = TravelCost(points[i], curX, curThetaDeg);
            double smoothness = ComputeVertexSmoothness(points, i);

            if (cost < bestCost - CostTieTolerance
                || (Math.Abs(cost - bestCost) <= CostTieTolerance && smoothness > bestSmoothness + 1e-6))
            {
                bestCost = cost;
                bestSmoothness = smoothness;
                bestIdx = i;
            }
        }

        return (bestIdx, bestCost, bestSmoothness);
    }

    private static double TravelCost(ContourSamplePoint pt, double curX, double curThetaDeg)
    {
        double candTheta = ComputeRotaryAngleDeg(pt.SurfaceNormal, curThetaDeg);
        double dX = Math.Abs(pt.PositionMm.X - curX);
        double dTheta = ShortestAngularDeltaDeg(candTheta, curThetaDeg);
        return dX + (RotaryWeightMmPerDeg * dTheta);
    }

    private static double ComputeVertexSmoothness(ImmutableArray<ContourSamplePoint> closedPoints, int index)
    {
        int n = closedPoints.Length;
        if (n < 3)
            return 0.0;

        ContourSamplePoint prev = closedPoints[(index - 1 + n) % n];
        ContourSamplePoint curr = closedPoints[index];
        ContourSamplePoint next = closedPoints[(index + 1) % n];

        Vec3D inDir = (curr.PositionMm - prev.PositionMm).Normalized();
        Vec3D outDir = (next.PositionMm - curr.PositionMm).Normalized();
        double tangentDot = (inDir.Length > 0.5 && outDir.Length > 0.5)
            ? Vec3D.Dot(inDir, outDir)
            : 0.0;

        Vec3D prevN = prev.SurfaceNormal.Normalized();
        Vec3D nextN = next.SurfaceNormal.Normalized();
        double normalDot = (prevN.Length > 0.5 && nextN.Length > 0.5)
            ? Vec3D.Dot(prevN, nextN)
            : 0.0;

        return tangentDot + normalDot;
    }

    internal static ImmutableArray<ContourSamplePoint> NormalizePoints(
        ImmutableArray<ContourSamplePoint> points,
        bool isClosed)
    {
        if (points.IsDefaultOrEmpty)
            return ImmutableArray<ContourSamplePoint>.Empty;

        var filtered = ImmutableArray.CreateBuilder<ContourSamplePoint>(points.Length);
        for (int i = 0; i < points.Length; i++)
        {
            ContourSamplePoint pt = points[i];
            if (filtered.Count > 0 && IsNearIdentical(filtered[^1], pt))
                continue;
            filtered.Add(pt);
        }

        if (isClosed && filtered.Count > 1 && IsNearIdentical(filtered[0], filtered[^1]))
        {
            filtered.RemoveAt(filtered.Count - 1);
        }

        return filtered.ToImmutable();
    }

    private static bool IsNearIdentical(ContourSamplePoint a, ContourSamplePoint b) =>
        a.PositionMm.DistanceTo(b.PositionMm) <= 1e-4
        && a.SurfaceNormal.DistanceTo(b.SurfaceNormal) <= 1e-3
        && Math.Abs(a.BevelAngleDeg - b.BevelAngleDeg) <= 1e-3;

    private static ImmutableArray<ContourSamplePoint> Rotate(
        ImmutableArray<ContourSamplePoint> points,
        int startIndex)
    {
        int n = points.Length;
        var builder = ImmutableArray.CreateBuilder<ContourSamplePoint>(n);
        for (int i = 0; i < n; i++)
        {
            builder.Add(points[(startIndex + i) % n]);
        }

        return builder.MoveToImmutable();
    }

    internal static double ComputeRotaryAngleDeg(Vec3D surfaceNormal, double fallbackAngleDeg)
    {
        double radial = Math.Sqrt((surfaceNormal.Y * surfaceNormal.Y) + (surfaceNormal.Z * surfaceNormal.Z));
        if (!double.IsFinite(radial) || radial < 1e-6)
            return fallbackAngleDeg;

        return Math.Atan2(surfaceNormal.Y, surfaceNormal.Z) * (180.0 / Math.PI);
    }

    internal static double ShortestAngularDeltaDeg(double targetDeg, double referenceDeg)
    {
        double delta = (targetDeg - referenceDeg) % 360.0;
        if (delta > 180.0)
            delta -= 360.0;
        else if (delta < -180.0)
            delta += 360.0;
        return Math.Abs(delta);
    }
}
