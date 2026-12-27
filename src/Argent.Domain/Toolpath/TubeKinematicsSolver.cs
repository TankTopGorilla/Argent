using System.Collections.Immutable;

namespace Argent.Domain.Toolpath;

/// <summary>
/// Stage 4 of the pure-domain laser toolpath pipeline:
/// transforms canonical 3D world-space tube waypoints into continuous 4-axis or 5-axis
/// machine-space coordinates (X, Y, Z, continuous unwrapped rotary C/A, optional B bevel),
/// computes safe retract height, path lengths, pierce counts, and cycle time estimates.
/// </summary>
public static class TubeKinematicsSolver
{
    public const string FramePlusXStart = "plus-x-start";
    public const string FramePlusXEnd = "plus-x-end";
    public const string FramePlusZStart = "plus-z-start";

    private const double RadialNormalEpsilon = 1e-6;
    private const double FourAxisBevelWarningThresholdDeg = 1.0;

    public static StockToolpath Solve(
        ImmutableArray<LeadEquippedContour> contours,
        DeduplicationResult deduplicated,
        StockContourInput input,
        LaserExportOptions options,
        IEnumerable<string>? upstreamWarnings = null)
    {
        ArgumentNullException.ThrowIfNull(deduplicated);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);

        var warnings = ImmutableArray.CreateBuilder<string>();
        if (upstreamWarnings is not null)
        {
            foreach (var w in upstreamWarnings)
            {
                if (!string.IsNullOrWhiteSpace(w))
                    warnings.Add(w);
            }
        }

        string frameConvention = string.IsNullOrWhiteSpace(input.FrameConvention)
            ? FramePlusXStart
            : input.FrameConvention.Trim();

        double xShift = 0.0;
        if (string.Equals(frameConvention, FramePlusXEnd, StringComparison.Ordinal))
        {
            xShift = -input.StockLengthMm;
        }
        else if (string.Equals(frameConvention, FramePlusZStart, StringComparison.Ordinal))
        {
            xShift = 0.0;
            warnings.Add(
                "Frame convention 'plus-z-start' requested; tube laser G-code maps the bar axis onto machine axis X (axial coordinates preserved along +X).");
        }

        ExtractedPartContours? firstPart = deduplicated.Parts.Length > 0
            ? deduplicated.Parts[0].SourcePart
            : null;
        string profileFamily = firstPart?.ProfileFamily ?? "Unknown";
        double sectionWidthMm = firstPart?.SectionWidthMm ?? 0.0;
        double sectionHeightMm = firstPart?.SectionHeightMm ?? 0.0;

        double maxSectionRadius = ComputeMaxSectionRadius(deduplicated.Parts, contours);

        var solvedContours = ImmutableArray.CreateBuilder<ToolpathContour>(contours.Length);
        var contoursByPart = new Dictionary<string, List<ToolpathContour>>(StringComparer.Ordinal);
        var contourPierceMachines = new List<MachinePoint>(contours.Length);

        double prevRotaryDeg = 0.0;
        double totalCutLengthMm = 0.0;
        double globalMaxBevelDeg = 0.0;
        long totalPierceDelayMs = 0;
        double maxMoveZ = double.NegativeInfinity;

        foreach (var leadContour in contours)
        {
            var src = leadContour.Source;
            double contourCutLengthMm = 0.0;
            double contourMaxMachineBevelDeg = 0.0;
            double contourMaxRawBevelDeg = 0.0;

            var movesBuilder = ImmutableArray.CreateBuilder<ToolpathMove>(leadContour.Waypoints.Length);

            MachinePoint pierceMachine = SolvePoint(
                leadContour.PiercePoint,
                xShift,
                options,
                ref prevRotaryDeg,
                out double pierceRawBevel);
            if (double.IsFinite(pierceRawBevel))
                contourMaxRawBevelDeg = Math.Max(contourMaxRawBevelDeg, Math.Abs(pierceRawBevel));
            if (double.IsFinite(pierceMachine.ZMm) && pierceMachine.ZMm > maxMoveZ)
                maxMoveZ = pierceMachine.ZMm;

            Vec3D prevWorldPos = leadContour.PiercePoint.PositionMm;

            for (int i = 0; i < leadContour.Waypoints.Length; i++)
            {
                WorldMoveWaypoint wp = leadContour.Waypoints[i];
                MachinePoint target;

                if (i == 0)
                {
                    target = pierceMachine;
                    // SegmentLengthMm for the initial rapid move is populated once unified zSafe is known.
                    movesBuilder.Add(new ToolpathMove(
                        Kind: wp.Kind,
                        Target: target,
                        FeedRateMmPerMin: options.RapidRateMmPerMin,
                        LaserOn: false,
                        SegmentLengthMm: 0.0));
                }
                else
                {
                    target = SolvePoint(wp, xShift, options, ref prevRotaryDeg, out double rawBevel);
                    if (double.IsFinite(rawBevel))
                        contourMaxRawBevelDeg = Math.Max(contourMaxRawBevelDeg, Math.Abs(rawBevel));
                    if (double.IsFinite(target.ZMm) && target.ZMm > maxMoveZ)
                        maxMoveZ = target.ZMm;

                    bool laserOn = wp.Kind != ToolpathMoveKind.Rapid;
                    double feed = laserOn ? options.FeedRateMmPerMin : options.RapidRateMmPerMin;
                    double segLen = prevWorldPos.DistanceTo(wp.PositionMm);

                    if (laserOn)
                        contourCutLengthMm += segLen;

                    movesBuilder.Add(new ToolpathMove(
                        Kind: wp.Kind,
                        Target: target,
                        FeedRateMmPerMin: feed,
                        LaserOn: laserOn,
                        SegmentLengthMm: segLen));
                }

                if (double.IsFinite(target.BevelDeg))
                    contourMaxMachineBevelDeg = Math.Max(contourMaxMachineBevelDeg, Math.Abs(target.BevelDeg));

                prevWorldPos = wp.PositionMm;
            }

            if (options.Kinematics == LaserKinematicsMode.FourAxis
                && contourMaxRawBevelDeg > FourAxisBevelWarningThresholdDeg)
            {
                warnings.Add(FormattableString.Invariant(
                    $"Contour '{src.ContourId}' on part '{src.PartInstanceId}' contains bevel up to {contourMaxRawBevelDeg:F1} deg (> 1.0 deg), flattened to 0 deg in 4-axis mode; enable 5-axis kinematics to cut bevels."));
            }

            totalCutLengthMm += contourCutLengthMm;
            globalMaxBevelDeg = Math.Max(globalMaxBevelDeg, contourMaxMachineBevelDeg);
            totalPierceDelayMs += options.PierceDelayMs;

            var solvedContour = new ToolpathContour(
                SequenceOrder: src.SequenceOrder,
                ContourId: src.ContourId,
                PartInstanceId: src.PartInstanceId,
                Kind: src.Kind,
                IsClosed: src.IsClosed,
                IsSharedCommonCut: src.IsSharedCommonCut,
                CommonCutPartnerId: src.CommonCutPartnerId,
                PiercePoint: pierceMachine,
                Moves: movesBuilder.MoveToImmutable(),
                CutLengthMm: contourCutLengthMm,
                MaxBevelAngleDeg: contourMaxMachineBevelDeg,
                PierceDelayMs: options.PierceDelayMs);

            solvedContours.Add(solvedContour);
            contourPierceMachines.Add(pierceMachine);
        }

        // Compute safe retract Z using the exact shared helper also used by ComputeZSafeMm()
        // so Statistics.RapidLengthMm / EstimatedTimeSec match emitted G00 Z heights identically.
        double zSafe = ComputeSafeRetractZMm(maxSectionRadius, maxMoveZ, options);

        double headX = 0.0;
        double headY = 0.0;
        double headZ = zSafe;
        double totalRapidLengthMm = 0.0;

        for (int idx = 0; idx < solvedContours.Count; idx++)
        {
            ToolpathContour solvedContour = solvedContours[idx];
            MachinePoint pierceMachine = contourPierceMachines[idx];

            double retractToSafe = Math.Abs(zSafe - headZ);
            double xyRapid = Math.Sqrt(
                ((pierceMachine.XMm - headX) * (pierceMachine.XMm - headX))
                + ((pierceMachine.YMm - headY) * (pierceMachine.YMm - headY)));
            double plungeToPierce = Math.Abs(zSafe - pierceMachine.ZMm);
            double rapidSegmentMm = retractToSafe + xyRapid + plungeToPierce;
            totalRapidLengthMm += rapidSegmentMm;

            if (!solvedContour.Moves.IsDefaultOrEmpty)
            {
                ToolpathMove updatedFirst = solvedContour.Moves[0] with { SegmentLengthMm = rapidSegmentMm };
                solvedContour = solvedContour with { Moves = solvedContour.Moves.SetItem(0, updatedFirst) };
                solvedContours[idx] = solvedContour;

                for (int mIdx = 1; mIdx < solvedContour.Moves.Length; mIdx++)
                {
                    if (!solvedContour.Moves[mIdx].LaserOn)
                        totalRapidLengthMm += solvedContour.Moves[mIdx].SegmentLengthMm;
                }

                MachinePoint lastTarget = solvedContour.Moves[^1].Target;
                headX = lastTarget.XMm;
                headY = lastTarget.YMm;
                headZ = lastTarget.ZMm;
            }
            else
            {
                headX = pierceMachine.XMm;
                headY = pierceMachine.YMm;
                headZ = pierceMachine.ZMm;
            }

            if (!contoursByPart.TryGetValue(solvedContour.PartInstanceId, out var partList))
            {
                partList = new List<ToolpathContour>();
                contoursByPart[solvedContour.PartInstanceId] = partList;
            }

            partList.Add(solvedContour);
        }

        // Final safe retract after the last contour.
        if (solvedContours.Count > 0)
        {
            totalRapidLengthMm += Math.Abs(zSafe - headZ);
        }

        // Build per-part groupings matching sorted bar order.
        var partsBuilder = ImmutableArray.CreateBuilder<PartToolpath>(deduplicated.Parts.Length);
        foreach (var part in deduplicated.Parts)
        {
            var srcPart = part.SourcePart;
            ImmutableArray<ToolpathContour> partContours = contoursByPart.TryGetValue(srcPart.InstanceId, out var list)
                ? list.ToImmutableArray()
                : ImmutableArray<ToolpathContour>.Empty;

            partsBuilder.Add(new PartToolpath(
                InstanceId: srcPart.InstanceId,
                ProfileFamily: srcPart.ProfileFamily,
                StartMm: srcPart.StartMm,
                LengthMm: srcPart.LengthMm,
                IsReversed: srcPart.IsReversed,
                RollDegrees: srcPart.RollDegrees,
                IsTailPiece: srcPart.IsTailPiece,
                Contours: partContours));
        }

        double cutTimeSec = (totalCutLengthMm / options.FeedRateMmPerMin) * 60.0;
        double rapidTimeSec = (totalRapidLengthMm / options.RapidRateMmPerMin) * 60.0;
        double pierceTimeSec = totalPierceDelayMs / 1000.0;
        double estimatedTimeSec = cutTimeSec + rapidTimeSec + pierceTimeSec;

        var statistics = new ToolpathStatistics(
            ContourCount: solvedContours.Count,
            PierceCount: solvedContours.Count,
            CutLengthMm: totalCutLengthMm,
            RapidLengthMm: totalRapidLengthMm,
            EstimatedTimeSec: estimatedTimeSec,
            CommonCutSavedCount: deduplicated.CommonCutSavedCount,
            MaxBevelAngleDeg: globalMaxBevelDeg);

        double effectiveKerfMm = input.KerfMm > 0.0 ? input.KerfMm : options.KerfMm;

        return new StockToolpath(
            SchemaVersion: StockToolpath.CurrentSchemaVersion,
            StockIndex: input.StockIndex,
            JobId: input.JobId,
            StockLengthMm: input.StockLengthMm,
            ProfileFamily: profileFamily,
            SectionWidthMm: sectionWidthMm,
            SectionHeightMm: sectionHeightMm,
            KerfMm: effectiveKerfMm,
            HeadTrimMm: input.HeadTrimMm,
            RightClampDeadzoneMm: input.RightClampDeadzoneMm,
            FrameConvention: frameConvention,
            Options: options,
            Parts: partsBuilder.MoveToImmutable(),
            OrderedContours: solvedContours.MoveToImmutable(),
            Statistics: statistics,
            Warnings: warnings.ToImmutable());
    }

    /// <summary>
    /// Computes the continuous unwrapped rotary angle closest to <paramref name="referenceAngleDeg"/>
    /// (guaranteeing <c>|result - referenceAngleDeg| &lt;= 180.0</c>).
    /// </summary>
    public static double UnwrapAngleDeg(double targetAngleDeg, double referenceAngleDeg)
    {
        if (!double.IsFinite(targetAngleDeg) || !double.IsFinite(referenceAngleDeg))
            return double.NaN;

        double delta = (targetAngleDeg - referenceAngleDeg) % 360.0;
        if (delta > 180.0)
            delta -= 360.0;
        else if (delta < -180.0)
            delta += 360.0;
        return referenceAngleDeg + delta;
    }

    /// <summary>
    /// Computes the safe rapid retract Z height (<c>maxSectionRadius + options.ZSafeMm</c>)
    /// for a solved <see cref="StockToolpath"/>, using the exact same shared clearance floor as
    /// <see cref="Solve"/> so emitted <c>G00 Z</c> heights and statistics agree identically.
    /// </summary>
    public static double ComputeZSafeMm(StockToolpath toolpath, LaserExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(toolpath);
        ArgumentNullException.ThrowIfNull(options);

        double maxRadius = ComputeProfileRadius(
            toolpath.ProfileFamily,
            toolpath.SectionWidthMm,
            toolpath.SectionHeightMm);

        double maxMoveZ = double.NegativeInfinity;
        if (!toolpath.OrderedContours.IsDefaultOrEmpty)
        {
            foreach (var contour in toolpath.OrderedContours)
            {
                if (contour.Moves.IsDefaultOrEmpty)
                    continue;

                foreach (var move in contour.Moves)
                {
                    double wy = move.Target.WorldYMm;
                    double wz = move.Target.WorldZMm;
                    if (double.IsFinite(wy) && double.IsFinite(wz))
                    {
                        double r = Math.Sqrt((wy * wy) + (wz * wz));
                        if (r > maxRadius)
                            maxRadius = r;
                    }

                    if (double.IsFinite(move.Target.ZMm) && move.Target.ZMm > maxMoveZ)
                        maxMoveZ = move.Target.ZMm;
                }
            }
        }

        return ComputeSafeRetractZMm(maxRadius, maxMoveZ, options);
    }

    /// <summary>
    /// Computes the exact 5-axis ISO-841 B-axis tilt angle (degrees) in the machine X-Z plane
    /// so the laser head vector <c>u_head(B) = (sin B, 0, cos B)</c> lies strictly inside the cut
    /// plane (<c>n_cut_m · u_head(B) == 0</c>) after the rotary chuck rotates <paramref name="surfaceNormal"/>
    /// to machine <c>+Z</c> via <c>R_x(+alpha)</c>, <c>alpha = atan2(surfN.Y, surfN.Z)</c>.
    /// </summary>
    public static double ComputeMachineBevelDeg(Vec3D cutFaceNormal, Vec3D surfaceNormal)
    {
        if (!cutFaceNormal.IsFinite || !surfaceNormal.IsFinite)
            return double.NaN;

        double cutLen = cutFaceNormal.Length;
        if (cutLen <= 1e-6)
            return 0.0;

        double radialLen = Math.Sqrt((surfaceNormal.Y * surfaceNormal.Y) + (surfaceNormal.Z * surfaceNormal.Z));
        if (!double.IsFinite(radialLen) || radialLen <= 1e-6)
            return 0.0;

        Vec3D cutUnit = cutFaceNormal * (1.0 / cutLen);
        // Canonicalize cut-plane normal into the +X half-space (canonCut.X >= 0) so parallel
        // miter planes on left/right ends produce identical signed B-axis tilt in [-90, +90].
        Vec3D canonCut = cutUnit.X < 0.0 ? -cutUnit : cutUnit;

        double sinA = surfaceNormal.Y / radialLen;
        double cosA = surfaceNormal.Z / radialLen;
        double nXM = canonCut.X;
        double nZM = (canonCut.Y * sinA) + (canonCut.Z * cosA);

        // Guard purely longitudinal perpendicular cuts (e.g. hole/slot/cope side walls along X
        // where both n_x_m and n_z_m vanish in the machine X-Z plane).
        if (Math.Sqrt((nXM * nXM) + (nZM * nZM)) < 1e-4)
            return 0.0;

        double bevelDeg = Math.Atan2(-nZM, nXM) * (180.0 / Math.PI);
        if (!double.IsFinite(bevelDeg) || Math.Abs(bevelDeg) < 1e-6)
            return 0.0;

        return Math.Clamp(bevelDeg, -90.0, 90.0);
    }

    internal static double ComputeSafeRetractZMm(
        double maxSectionRadiusMm,
        double maxMoveZMm,
        LaserExportOptions options)
    {
        double clearanceFloorZ = maxSectionRadiusMm + options.CutHeightMm;
        if (double.IsFinite(maxMoveZMm) && maxMoveZMm > clearanceFloorZ)
            clearanceFloorZ = maxMoveZMm;

        double zSafe = maxSectionRadiusMm + options.ZSafeMm;
        if (zSafe < clearanceFloorZ + 1.0)
            zSafe = clearanceFloorZ + options.ZSafeMm;

        return zSafe;
    }

    private static MachinePoint SolvePoint(
        WorldMoveWaypoint wp,
        double xShift,
        LaserExportOptions options,
        ref double prevRotaryDeg,
        out double rawBevelDeg)
    {
        double wx = wp.PositionMm.X;
        double wy = wp.PositionMm.Y;
        double wz = wp.PositionMm.Z;
        double nx = wp.SurfaceNormal.X;
        double ny = wp.SurfaceNormal.Y;
        double nz = wp.SurfaceNormal.Z;

        double radialLen = Math.Sqrt((ny * ny) + (nz * nz));
        double alphaRad;
        double unwrappedDeg;

        if (!double.IsFinite(radialLen))
        {
            alphaRad = double.NaN;
            unwrappedDeg = double.NaN;
        }
        else if (radialLen < RadialNormalEpsilon)
        {
            // Degenerate radial normal: keep previous rotary angle cleanly.
            unwrappedDeg = prevRotaryDeg;
            alphaRad = prevRotaryDeg * (Math.PI / 180.0);
        }
        else
        {
            alphaRad = Math.Atan2(ny, nz);
            double rawAlphaDeg = alphaRad * (180.0 / Math.PI);
            unwrappedDeg = UnwrapAngleDeg(rawAlphaDeg, prevRotaryDeg);
            prevRotaryDeg = unwrappedDeg;
        }

        double cosA = Math.Cos(alphaRad);
        double sinA = Math.Sin(alphaRad);

        double xMachine = wx + xShift;
        double yMachine = (wy * cosA) - (wz * sinA);
        double zSurface = (wy * sinA) + (wz * cosA);
        double zMachine = zSurface + options.CutHeightMm;

        rawBevelDeg = ComputeRawBevelDeg(wp);
        double bevelDeg = options.Kinematics == LaserKinematicsMode.FiveAxisBevel
            ? rawBevelDeg
            : (double.IsFinite(rawBevelDeg) ? 0.0 : double.NaN);

        return new MachinePoint(
            XMm: xMachine,
            YMm: yMachine,
            ZMm: zMachine,
            RotaryDeg: unwrappedDeg,
            BevelDeg: bevelDeg,
            WorldXMm: wx,
            WorldYMm: wy,
            WorldZMm: wz,
            NormalX: nx,
            NormalY: ny,
            NormalZ: nz);
    }

    private static double ComputeRawBevelDeg(WorldMoveWaypoint wp)
    {
        if (!double.IsFinite(wp.BevelAngleDeg))
            return wp.BevelAngleDeg;

        if (Math.Abs(wp.BevelAngleDeg) > 1e-9)
            return wp.BevelAngleDeg;

        return ComputeMachineBevelDeg(wp.CutFaceNormal, wp.SurfaceNormal);
    }

    private static double ComputeMaxSectionRadius(
        ImmutableArray<DeduplicatedPart> parts,
        ImmutableArray<LeadEquippedContour> contours)
    {
        double maxRadius = 0.0;

        foreach (var part in parts)
        {
            var sp = part.SourcePart;
            double r = ComputeProfileRadius(sp.ProfileFamily, sp.SectionWidthMm, sp.SectionHeightMm);
            if (double.IsFinite(r) && r > maxRadius)
                maxRadius = r;
        }

        foreach (var contour in contours)
        {
            foreach (var wp in contour.Waypoints)
            {
                if (!wp.PositionMm.IsFinite)
                    continue;
                double r = Math.Sqrt((wp.PositionMm.Y * wp.PositionMm.Y) + (wp.PositionMm.Z * wp.PositionMm.Z));
                if (r > maxRadius)
                    maxRadius = r;
            }
        }

        return maxRadius;
    }

    private static double ComputeProfileRadius(string profileFamily, double widthMm, double heightMm)
    {
        if (!double.IsFinite(widthMm) || !double.IsFinite(heightMm) || widthMm < 0.0 || heightMm < 0.0)
            return 0.0;

        string fam = (profileFamily ?? string.Empty).Trim().ToLowerInvariant();
        if (fam.Contains("round", StringComparison.Ordinal) || fam.Contains("pipe", StringComparison.Ordinal))
        {
            return 0.5 * Math.Max(widthMm, heightMm);
        }

        return 0.5 * Math.Sqrt((widthMm * widthMm) + (heightMm * heightMm));
    }
}
