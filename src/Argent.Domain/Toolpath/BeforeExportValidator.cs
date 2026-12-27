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

    public static ToolpathValidationResult Validate(StockToolpath toolpath)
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
}
