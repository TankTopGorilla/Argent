using System.Collections.Immutable;

namespace Argent.Domain.Toolpath;

/// <summary>Result of <see cref="BeforeExportValidator.Validate"/>.</summary>
public sealed record ToolpathValidationResult(
    ImmutableArray<string> Errors,
    ImmutableArray<string> Warnings)
{
    public bool IsValid => Errors.IsEmpty;
}

/// <summary>
/// Stage 5 of the pure-domain laser toolpath pipeline:
/// fail-closed pre-export safety verification checking numerical finiteness, non-empty contours,
/// stock X bounds, right-clamp deadzone clearance, 5-axis bevel limits, rotary continuity,
/// and strict laser state integrity.
/// </summary>
public static class BeforeExportValidator
{
    public const double StockXBoundsToleranceMm = 1.5;
    public const double ClampDeadzoneToleranceMm = 0.5;
    public const double MaxRotaryStepDeg = 180.05;
    public const double BevelToleranceDeg = 1e-6;
    public const double NeighbourGougeToleranceMm = 1e-6;

    public static ToolpathValidationResult Validate(StockToolpath toolpath) =>
        Validate(toolpath, sourceInput: null);

    public static ToolpathValidationResult Validate(StockToolpath toolpath, StockContourInput? sourceInput)
    {
        ArgumentNullException.ThrowIfNull(toolpath);

        var errors = ImmutableArray.CreateBuilder<string>();
        var warnings = ImmutableArray.CreateBuilder<string>();

        if (!toolpath.Warnings.IsDefaultOrEmpty)
        {
            warnings.AddRange(toolpath.Warnings);
        }

        // 1. Validate export options.
        if (toolpath.Options is null)
        {
            errors.Add("Toolpath options are missing.");
            return new ToolpathValidationResult(errors.ToImmutable(), warnings.ToImmutable());
        }

        var optionErrors = toolpath.Options.Validate();
        if (!optionErrors.IsEmpty)
        {
            errors.AddRange(optionErrors);
        }

        // 2. Stock-level scalars and frame convention.
        if (!double.IsFinite(toolpath.StockLengthMm) || toolpath.StockLengthMm <= 0.0)
            errors.Add(FormattableString.Invariant($"Stock length must be finite and positive (got {toolpath.StockLengthMm})."));
        if (!double.IsFinite(toolpath.SectionWidthMm) || toolpath.SectionWidthMm < 0.0)
            errors.Add(FormattableString.Invariant($"Section width must be finite and non-negative (got {toolpath.SectionWidthMm})."));
        if (!double.IsFinite(toolpath.SectionHeightMm) || toolpath.SectionHeightMm < 0.0)
            errors.Add(FormattableString.Invariant($"Section height must be finite and non-negative (got {toolpath.SectionHeightMm})."));
        if (!double.IsFinite(toolpath.KerfMm) || toolpath.KerfMm < 0.0)
            errors.Add(FormattableString.Invariant($"Kerf must be finite and non-negative (got {toolpath.KerfMm})."));
        if (!double.IsFinite(toolpath.HeadTrimMm) || toolpath.HeadTrimMm < 0.0)
            errors.Add(FormattableString.Invariant($"Head trim must be finite and non-negative (got {toolpath.HeadTrimMm})."));
        if (!double.IsFinite(toolpath.RightClampDeadzoneMm) || toolpath.RightClampDeadzoneMm < 0.0)
            errors.Add(FormattableString.Invariant($"Right clamp deadzone must be finite and non-negative (got {toolpath.RightClampDeadzoneMm})."));

        if (!IsKnownFrameConvention(toolpath.FrameConvention))
        {
            errors.Add($"Unknown frame convention '{toolpath.FrameConvention}'.");
        }

        // 3. Statistics finiteness.
        if (toolpath.Statistics is null)
        {
            errors.Add("Toolpath statistics are missing.");
        }
        else
        {
            var stats = toolpath.Statistics;
            if (!double.IsFinite(stats.CutLengthMm) || stats.CutLengthMm < 0.0)
                errors.Add(FormattableString.Invariant($"Statistics CutLengthMm must be finite and non-negative (got {stats.CutLengthMm})."));
            if (!double.IsFinite(stats.RapidLengthMm) || stats.RapidLengthMm < 0.0)
                errors.Add(FormattableString.Invariant($"Statistics RapidLengthMm must be finite and non-negative (got {stats.RapidLengthMm})."));
            if (!double.IsFinite(stats.EstimatedTimeSec) || stats.EstimatedTimeSec < 0.0)
                errors.Add(FormattableString.Invariant($"Statistics EstimatedTimeSec must be finite and non-negative (got {stats.EstimatedTimeSec})."));
            if (!double.IsFinite(stats.MaxBevelAngleDeg) || stats.MaxBevelAngleDeg < 0.0)
                errors.Add(FormattableString.Invariant($"Statistics MaxBevelAngleDeg must be finite and non-negative (got {stats.MaxBevelAngleDeg})."));
            if (stats.ContourCount < 0 || stats.PierceCount < 0 || stats.CommonCutSavedCount < 0)
                errors.Add("Statistics counts must be non-negative.");
        }

        // 4. Non-empty contours check.
        if (toolpath.OrderedContours.IsDefaultOrEmpty)
        {
            errors.Add("Toolpath has no contours to export.");
            return new ToolpathValidationResult(errors.ToImmutable(), warnings.ToImmutable());
        }

        double stockMinX = -StockXBoundsToleranceMm;
        double stockMaxX = toolpath.StockLengthMm + StockXBoundsToleranceMm;
        bool checkDeadzone = double.IsFinite(toolpath.StockLengthMm)
            && double.IsFinite(toolpath.RightClampDeadzoneMm)
            && toolpath.RightClampDeadzoneMm > 0.0;
        double deadzoneLimitX = toolpath.StockLengthMm - toolpath.RightClampDeadzoneMm + ClampDeadzoneToleranceMm;
        bool isFiveAxis = toolpath.Options.Kinematics == LaserKinematicsMode.FiveAxisBevel;
        double maxBevelLimit = toolpath.Options.MaxBevelAngleDeg + BevelToleranceDeg;

        int totalCuttingContours = 0;
        var partsWithOuterCut = new HashSet<string>(StringComparer.Ordinal);
        NeighbourBoundaryMap neighbourBoundaries = BuildNeighbourBoundaries(toolpath, sourceInput);

        for (int cIdx = 0; cIdx < toolpath.OrderedContours.Length; cIdx++)
        {
            ToolpathContour contour = toolpath.OrderedContours[cIdx];
            string label = $"Contour #{cIdx + 1} ('{contour.ContourId}', part '{contour.PartInstanceId}')";

            // TubesT KeepCutoffBOrder / TSeqCheckEmptyCut invariant: inner features on a part
            // must be cut strictly before any outer/end cutoff on that same part.
            if (!string.IsNullOrEmpty(contour.PartInstanceId))
            {
                if (ToolpathSequencer.IsInnerKind(contour.Kind))
                {
                    if (partsWithOuterCut.Contains(contour.PartInstanceId))
                    {
                        errors.Add($"{label}: inner contour scheduled after an outer/end cut on part '{contour.PartInstanceId}' (inner-before-outer violation).");
                    }
                }
                else
                {
                    partsWithOuterCut.Add(contour.PartInstanceId);
                }
            }

            if (!double.IsFinite(contour.CutLengthMm) || contour.CutLengthMm < 0.0)
                errors.Add(FormattableString.Invariant($"{label}: CutLengthMm must be finite and non-negative (got {contour.CutLengthMm})."));
            if (!double.IsFinite(contour.MaxBevelAngleDeg) || contour.MaxBevelAngleDeg < 0.0)
                errors.Add(FormattableString.Invariant($"{label}: MaxBevelAngleDeg must be finite and non-negative (got {contour.MaxBevelAngleDeg})."));
            if (contour.PierceDelayMs < 0)
                errors.Add(FormattableString.Invariant($"{label}: PierceDelayMs must be non-negative (got {contour.PierceDelayMs})."));

            if (contour.PiercePoint is null)
            {
                errors.Add($"{label}: PiercePoint is null.");
            }
            else
            {
                ValidateMachinePoint(
                    contour.PiercePoint,
                    $"{label} pierce point",
                    stockMinX,
                    stockMaxX,
                    checkDeadzone,
                    deadzoneLimitX,
                    isFiveAxis,
                    maxBevelLimit,
                    errors);
            }

            if (contour.Moves.IsDefaultOrEmpty)
            {
                errors.Add($"{label}: contour contains no moves.");
                continue;
            }

            // First move MUST be Rapid with LaserOn == false and agree with PiercePoint.
            ToolpathMove firstMove = contour.Moves[0];
            if (firstMove.Kind != ToolpathMoveKind.Rapid || firstMove.LaserOn)
            {
                errors.Add($"{label}: first move must be Rapid with LaserOn=false (got Kind={firstMove.Kind}, LaserOn={firstMove.LaserOn}).");
            }
            else if (contour.PiercePoint is not null && firstMove.Target is not null
                     && IsAllFinite(contour.PiercePoint) && IsAllFinite(firstMove.Target))
            {
                double dx = contour.PiercePoint.XMm - firstMove.Target.XMm;
                double dy = contour.PiercePoint.YMm - firstMove.Target.YMm;
                double dz = contour.PiercePoint.ZMm - firstMove.Target.ZMm;
                if (((dx * dx) + (dy * dy) + (dz * dz)) > 1e-2)
                {
                    errors.Add($"{label}: PiercePoint does not match first Rapid move target.");
                }
            }

            int contourCutMoves = 0;

            for (int mIdx = 0; mIdx < contour.Moves.Length; mIdx++)
            {
                ToolpathMove move = contour.Moves[mIdx];
                string moveLabel = $"{label} move #{mIdx}";

                if (!double.IsFinite(move.FeedRateMmPerMin) || move.FeedRateMmPerMin <= 0.0)
                    errors.Add(FormattableString.Invariant($"{moveLabel}: feed rate must be finite and positive (got {move.FeedRateMmPerMin})."));
                if (!double.IsFinite(move.SegmentLengthMm) || move.SegmentLengthMm < 0.0)
                    errors.Add(FormattableString.Invariant($"{moveLabel}: segment length must be finite and non-negative (got {move.SegmentLengthMm})."));

                // Laser state integrity.
                if (move.Kind == ToolpathMoveKind.Rapid)
                {
                    if (move.LaserOn)
                        errors.Add($"{moveLabel}: Rapid move must have LaserOn=false.");
                }
                else
                {
                    if (!move.LaserOn)
                        errors.Add($"{moveLabel}: cutting move ({move.Kind}) must have LaserOn=true.");
                    if (move.Kind == ToolpathMoveKind.Cut)
                        contourCutMoves++;
                }

                if (move.Target is null)
                {
                    errors.Add($"{moveLabel}: target machine point is null.");
                    continue;
                }

                ValidateMachinePoint(
                    move.Target,
                    moveLabel,
                    stockMinX,
                    stockMaxX,
                    checkDeadzone,
                    deadzoneLimitX,
                    isFiveAxis,
                    maxBevelLimit,
                    errors);

                // Rotary continuity across cutting segments.
                if (mIdx > 0 && move.LaserOn)
                {
                    MachinePoint? prevTarget = contour.Moves[mIdx - 1].Target;
                    if (prevTarget is not null
                        && double.IsFinite(prevTarget.RotaryDeg)
                        && double.IsFinite(move.Target.RotaryDeg))
                    {
                        double deltaRot = Math.Abs(move.Target.RotaryDeg - prevTarget.RotaryDeg);
                        if (deltaRot > MaxRotaryStepDeg)
                        {
                            errors.Add(FormattableString.Invariant(
                                $"{moveLabel}: rotary discontinuity {deltaRot:F2} deg exceeds {MaxRotaryStepDeg:F2} deg limit."));
                        }
                    }
                }
            }

            if (contourCutMoves == 0)
            {
                errors.Add($"{label}: contour contains no Cut moves.");
            }
            else
            {
                totalCuttingContours++;
            }

            // Fail-closed NEIGHBOUR-GOUGE gate: no LeadIn/LeadOut/Overcut/Cut point (or pierce point)
            // of part k may lie strictly inside an adjacent part's material at its azimuth (> 1e-6 mm).
            ValidateNeighbourGouge(contour, label, neighbourBoundaries, errors);
        }

        if (totalCuttingContours == 0)
        {
            errors.Add("Toolpath contains no contours with cutting moves.");
        }

        return new ToolpathValidationResult(errors.ToImmutable(), warnings.ToImmutable());
    }

    internal static bool IsKnownFrameConvention(string? frameConvention) =>
        string.Equals(frameConvention, TubeKinematicsSolver.FramePlusXStart, StringComparison.Ordinal)
        || string.Equals(frameConvention, TubeKinematicsSolver.FramePlusXEnd, StringComparison.Ordinal)
        || string.Equals(frameConvention, TubeKinematicsSolver.FramePlusZStart, StringComparison.Ordinal);

    private static void ValidateMachinePoint(
        MachinePoint pt,
        string label,
        double stockMinX,
        double stockMaxX,
        bool checkDeadzone,
        double deadzoneLimitX,
        bool isFiveAxis,
        double maxBevelLimit,
        ImmutableArray<string>.Builder errors)
    {
        if (!IsAllFinite(pt))
        {
            errors.Add($"{label}: contains non-finite (NaN/Infinity) coordinate, angle, or normal.");
            return;
        }

        if (double.IsFinite(stockMaxX) && (pt.WorldXMm < stockMinX || pt.WorldXMm > stockMaxX))
        {
            errors.Add(FormattableString.Invariant(
                $"{label}: WorldX={pt.WorldXMm:F3} mm is outside stock bounds [{stockMinX:F2}, {stockMaxX:F2}] mm."));
        }

        if (checkDeadzone && pt.WorldXMm > deadzoneLimitX)
        {
            errors.Add(FormattableString.Invariant(
                $"{label}: WorldX={pt.WorldXMm:F3} mm penetrates right clamp deadzone (limit {deadzoneLimitX:F3} mm)."));
        }

        if (isFiveAxis)
        {
            if (Math.Abs(pt.BevelDeg) > maxBevelLimit)
            {
                errors.Add(FormattableString.Invariant(
                    $"{label}: bevel angle {pt.BevelDeg:F2} deg exceeds MaxBevelAngleDeg ({maxBevelLimit - BevelToleranceDeg:F2} deg)."));
            }
        }
        else if (Math.Abs(pt.BevelDeg) > BevelToleranceDeg)
        {
            errors.Add(FormattableString.Invariant(
                $"{label}: non-zero bevel angle {pt.BevelDeg:F2} deg emitted in 4-axis mode."));
        }
    }

    internal static bool IsAllFinite(MachinePoint pt) =>
        double.IsFinite(pt.XMm)
        && double.IsFinite(pt.YMm)
        && double.IsFinite(pt.ZMm)
        && double.IsFinite(pt.RotaryDeg)
        && double.IsFinite(pt.BevelDeg)
        && double.IsFinite(pt.WorldXMm)
        && double.IsFinite(pt.WorldYMm)
        && double.IsFinite(pt.WorldZMm)
        && double.IsFinite(pt.NormalX)
        && double.IsFinite(pt.NormalY)
        && double.IsFinite(pt.NormalZ);

    private readonly record struct NeighbourBoundaryMap(
        Dictionary<string, int> PartIndexByInstanceId,
        EndCutMaterialBoundary?[] LeftBoundaries,
        EndCutMaterialBoundary?[] RightBoundaries)
    {
        public bool IsEmpty => PartIndexByInstanceId.Count == 0;
    }

    private static NeighbourBoundaryMap BuildNeighbourBoundaries(
        StockToolpath toolpath,
        StockContourInput? sourceInput)
    {
        if (sourceInput is not null && !sourceInput.Parts.IsDefaultOrEmpty)
        {
            ExtractedPartContours[] ordered = LeadInOutGenerator.OrderParts(sourceInput);
            var (left, right) = LeadInOutGenerator.BuildPartEndBoundaries(ordered);
            var indexMap = new Dictionary<string, int>(ordered.Length, StringComparer.Ordinal);
            for (int i = 0; i < ordered.Length; i++)
            {
                if (!string.IsNullOrEmpty(ordered[i].InstanceId))
                    indexMap[ordered[i].InstanceId] = i;

                double startX = ordered[i].StartMm;
                double endX = ordered[i].StartMm + ordered[i].LengthMm;
                if (left[i] is null && double.IsFinite(startX) && double.IsFinite(ordered[i].LengthMm) && ordered[i].LengthMm > 0.0)
                    left[i] = EndCutMaterialBoundary.CreatePlanar(ordered[i].InstanceId, materialBelow: false, startX, endX);
                if (right[i] is null && double.IsFinite(endX) && double.IsFinite(ordered[i].LengthMm) && ordered[i].LengthMm > 0.0)
                    right[i] = EndCutMaterialBoundary.CreatePlanar(ordered[i].InstanceId, materialBelow: true, endX, startX);
            }

            return new NeighbourBoundaryMap(indexMap, left, right);
        }

        if (toolpath.Parts.IsDefaultOrEmpty)
            return new NeighbourBoundaryMap(new Dictionary<string, int>(StringComparer.Ordinal), Array.Empty<EndCutMaterialBoundary?>(), Array.Empty<EndCutMaterialBoundary?>());

        PartToolpath[] orderedParts = toolpath.Parts
            .Select((part, idx) => (part, idx))
            .OrderBy(x => x.part.StartMm)
            .ThenBy(x => x.idx)
            .Select(x => x.part)
            .ToArray();

        var leftArr = new EndCutMaterialBoundary?[orderedParts.Length];
        var rightArr = new EndCutMaterialBoundary?[orderedParts.Length];
        var partIdxMap = new Dictionary<string, int>(orderedParts.Length, StringComparer.Ordinal);

        for (int i = 0; i < orderedParts.Length; i++)
        {
            PartToolpath part = orderedParts[i];
            if (!string.IsNullOrEmpty(part.InstanceId))
                partIdxMap[part.InstanceId] = i;

            IEnumerable<ToolpathContour> partContours = !part.Contours.IsDefaultOrEmpty
                ? part.Contours
                : (toolpath.OrderedContours.IsDefaultOrEmpty
                    ? Array.Empty<ToolpathContour>()
                    : toolpath.OrderedContours.Where(c => string.Equals(c.PartInstanceId, part.InstanceId, StringComparison.Ordinal)));

            var leftPolys = new List<(IReadOnlyList<Vec3D> Points, bool IsClosed)>();
            var rightPolys = new List<(IReadOnlyList<Vec3D> Points, bool IsClosed)>();

            foreach (var c in partContours)
            {
                if (c.Kind == ContourKind.EndCutLeft)
                {
                    var pts = ExtractCutWorldPolyline(c);
                    if (pts.Count > 0)
                        leftPolys.Add((pts, c.IsClosed));
                }
                else if (c.Kind is ContourKind.EndCutRight or ContourKind.Cutoff)
                {
                    var pts = ExtractCutWorldPolyline(c);
                    if (pts.Count > 0)
                        rightPolys.Add((pts, c.IsClosed));
                }
            }

            // When this part's EndCutLeft was deduplicated into the previous part's shared
            // common cut, reconstruct the true 3D slanted miter/cope boundary from the previous
            // part's shared cut contour(s) instead of falling back to a flat planar StartMm box.
            if (leftPolys.Count == 0 && i > 0 && !string.IsNullOrEmpty(part.InstanceId))
            {
                PartToolpath prevPart = orderedParts[i - 1];
                IEnumerable<ToolpathContour> prevContours = !prevPart.Contours.IsDefaultOrEmpty
                    ? prevPart.Contours
                    : (toolpath.OrderedContours.IsDefaultOrEmpty
                        ? Array.Empty<ToolpathContour>()
                        : toolpath.OrderedContours.Where(c => string.Equals(c.PartInstanceId, prevPart.InstanceId, StringComparison.Ordinal)));

                foreach (var c in prevContours)
                {
                    if (c.IsSharedCommonCut
                        && string.Equals(c.CommonCutPartnerId, part.InstanceId, StringComparison.Ordinal))
                    {
                        var pts = ExtractCutWorldPolyline(c);
                        if (pts.Count > 0)
                            leftPolys.Add((pts, c.IsClosed));
                    }
                }
            }

            double startX = part.StartMm;
            double endX = part.StartMm + part.LengthMm;

            leftArr[i] = leftPolys.Count > 0
                ? EndCutMaterialBoundary.Create(part.InstanceId, materialBelow: false, leftPolys, startX, endX)
                : (double.IsFinite(startX) && double.IsFinite(part.LengthMm) && part.LengthMm > 0.0
                    ? EndCutMaterialBoundary.CreatePlanar(part.InstanceId, materialBelow: false, startX, endX)
                    : null);

            rightArr[i] = rightPolys.Count > 0
                ? EndCutMaterialBoundary.Create(part.InstanceId, materialBelow: true, rightPolys, endX, startX)
                : (double.IsFinite(endX) && double.IsFinite(part.LengthMm) && part.LengthMm > 0.0
                    ? EndCutMaterialBoundary.CreatePlanar(part.InstanceId, materialBelow: true, endX, startX)
                    : null);
        }

        return new NeighbourBoundaryMap(partIdxMap, leftArr, rightArr);
    }

    private static List<Vec3D> ExtractCutWorldPolyline(ToolpathContour contour)
    {
        var pts = new List<Vec3D>();
        if (contour.Moves.IsDefaultOrEmpty)
            return pts;

        int firstCutIdx = -1;
        for (int i = 0; i < contour.Moves.Length; i++)
        {
            if (contour.Moves[i].Kind == ToolpathMoveKind.Cut)
            {
                firstCutIdx = i;
                break;
            }
        }

        if (firstCutIdx < 0)
            return pts;

        // Open contours begin at the point preceding the first Cut move (end of LeadIn or PiercePoint).
        if (!contour.IsClosed && firstCutIdx > 0 && contour.Moves[firstCutIdx - 1].Target is { } startTarget && IsAllFinite(startTarget))
        {
            pts.Add(new Vec3D(startTarget.WorldXMm, startTarget.WorldYMm, startTarget.WorldZMm));
        }

        for (int i = firstCutIdx; i < contour.Moves.Length; i++)
        {
            ToolpathMove move = contour.Moves[i];
            if (move.Kind != ToolpathMoveKind.Cut || move.Target is null || !IsAllFinite(move.Target))
                continue;

            pts.Add(new Vec3D(move.Target.WorldXMm, move.Target.WorldYMm, move.Target.WorldZMm));
        }

        return pts;
    }

    private static void ValidateNeighbourGouge(
        ToolpathContour contour,
        string contourLabel,
        NeighbourBoundaryMap boundaries,
        ImmutableArray<string>.Builder errors)
    {
        if (boundaries.IsEmpty)
            return;

        int partOrderIndex;
        if (string.Equals(contour.PartInstanceId, CommonCutDeduplicator.HeadTrimPartInstanceId, StringComparison.Ordinal))
        {
            partOrderIndex = -1;
        }
        else if (string.IsNullOrEmpty(contour.PartInstanceId)
                 || !boundaries.PartIndexByInstanceId.TryGetValue(contour.PartInstanceId, out partOrderIndex))
        {
            return;
        }

        EndCutMaterialBoundary? prevRight = partOrderIndex - 1 >= 0 && partOrderIndex - 1 < boundaries.RightBoundaries.Length
            ? boundaries.RightBoundaries[partOrderIndex - 1]
            : null;
        EndCutMaterialBoundary? nextLeft = partOrderIndex + 1 >= 0 && partOrderIndex + 1 < boundaries.LeftBoundaries.Length
            ? boundaries.LeftBoundaries[partOrderIndex + 1]
            : null;

        if (prevRight is not null)
            ValidateContourAgainstNeighbour(contour, contourLabel, prevRight, errors);
        if (nextLeft is not null)
            ValidateContourAgainstNeighbour(contour, contourLabel, nextLeft, errors);
    }

    private static void ValidateContourAgainstNeighbour(
        ToolpathContour contour,
        string contourLabel,
        EndCutMaterialBoundary guard,
        ImmutableArray<string>.Builder errors)
    {
        bool isSharedWithGuard = contour.IsSharedCommonCut
            && string.Equals(contour.CommonCutPartnerId, guard.PartInstanceId, StringComparison.Ordinal);

        bool hasLeadIn = !contour.Moves.IsDefaultOrEmpty
            && contour.Moves.Any(m => m.Kind == ToolpathMoveKind.LeadIn);

        // Pierce point is where the laser fires into the tube: never allowed inside neighbour material.
        if (contour.PiercePoint is not null && IsAllFinite(contour.PiercePoint) && (!isSharedWithGuard || hasLeadIn))
        {
            Vec3D piercePos = new(contour.PiercePoint.WorldXMm, contour.PiercePoint.WorldYMm, contour.PiercePoint.WorldZMm);
            double clearance = guard.ClearanceAt(piercePos, out double boundaryX);
            if (clearance < -NeighbourGougeToleranceMm)
            {
                errors.Add(FormattableString.Invariant(
                    $"{contourLabel} pierce point: neighbour gouge into adjacent part '{guard.PartInstanceId}' by {-clearance:F6} mm at World=({piercePos.X:F3}, {piercePos.Y:F3}, {piercePos.Z:F3}) mm (neighbour boundary X={boundaryX:F3} mm)."));
            }
        }

        if (contour.Moves.IsDefaultOrEmpty)
            return;

        EndCutMaterialBoundary[] singleGuard = [guard];
        for (int mIdx = 0; mIdx < contour.Moves.Length; mIdx++)
        {
            ToolpathMove move = contour.Moves[mIdx];
            if (move.Kind is not (ToolpathMoveKind.LeadIn or ToolpathMoveKind.Cut or ToolpathMoveKind.Overcut or ToolpathMoveKind.LeadOut))
                continue;

            if (isSharedWithGuard && move.Kind is ToolpathMoveKind.Cut or ToolpathMoveKind.Overcut)
                continue;

            if (move.Target is null || !IsAllFinite(move.Target))
                continue;

            Vec3D targetPos = new(move.Target.WorldXMm, move.Target.WorldYMm, move.Target.WorldZMm);
            double targetClearance = guard.ClearanceAt(targetPos, out double boundaryX);
            if (targetClearance < -NeighbourGougeToleranceMm)
            {
                errors.Add(FormattableString.Invariant(
                    $"{contourLabel} move #{mIdx} ({move.Kind}): neighbour gouge into adjacent part '{guard.PartInstanceId}' by {-targetClearance:F6} mm at World=({targetPos.X:F3}, {targetPos.Y:F3}, {targetPos.Z:F3}) mm (neighbour boundary X={boundaryX:F3} mm)."));
                continue;
            }

            // Also sample along LeadIn/LeadOut/Overcut segments so a chord cannot clip a neighbour's ear.
            if (mIdx > 0
                && move.Kind is ToolpathMoveKind.LeadIn or ToolpathMoveKind.Overcut or ToolpathMoveKind.LeadOut
                && contour.Moves[mIdx - 1].Target is { } prevTarget
                && IsAllFinite(prevTarget))
            {
                Vec3D prevPos = new(prevTarget.WorldXMm, prevTarget.WorldYMm, prevTarget.WorldZMm);
                double segClearance = LeadInOutGenerator.MinNeighbourClearance([prevPos, targetPos], singleGuard, out _);
                if (segClearance < -NeighbourGougeToleranceMm)
                {
                    errors.Add(FormattableString.Invariant(
                        $"{contourLabel} move #{mIdx} ({move.Kind}): segment gouges adjacent part '{guard.PartInstanceId}' by {-segClearance:F6} mm between ({prevPos.X:F3}, {prevPos.Y:F3}, {prevPos.Z:F3}) and ({targetPos.X:F3}, {targetPos.Y:F3}, {targetPos.Z:F3}) mm."));
                }
            }
        }
    }
}
