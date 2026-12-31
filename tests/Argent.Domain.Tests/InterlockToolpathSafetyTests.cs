using System.Collections.Immutable;
using System.Globalization;
using Argent.Domain.Toolpath;

namespace Argent.Domain.Tests;

/// <summary>
/// Safety verification for interlocked / tucked NON-common-cut boundaries
/// (AllowedOverlapBeforeMm &gt; 0 with CommonCutPartnerId == null):
/// common-cut deduplication guard, per-azimuth neighbour-aware lead-in/out/overcut shrinking &amp;
/// suppression, fail-closed NEIGHBOUR-GOUGE validation, and 4-axis 3-dialect G-code export.
/// </summary>
public sealed class InterlockToolpathSafetyTests
{
    private const double PipeRadiusMm = 16.0; // Ø32x2 round pipe
    private const double SaddleMaxTuckOverlapMm = 16.0 * (2.0 - 1.4142135623730951); // 9.372583... mm

    // ── Synthetic Ø32x2 Saddle-Cope Helpers ──────────────────────────────────────────────────────

    /// <summary>
    /// Exact saddle-cope axial recess depth for a Ø32 round pipe coped by a Ø32 perpendicular branch:
    /// d(theta) = R * (1 - |cos(theta - rollRad)|).
    /// At roll = 0°: ears at theta = 0°, 180° (d = 0); troughs at theta = 90°, 270° (d = R = 16 mm).
    /// At roll = 90°: ears at theta = 90°, 270° (d = 0); troughs at theta = 0°, 180° (d = R = 16 mm).
    /// </summary>
    private static double SaddleDepthMm(double thetaRad, double rollDeg)
    {
        double rollRad = rollDeg * (Math.PI / 180.0);
        return PipeRadiusMm * (1.0 - Math.Abs(Math.Cos(thetaRad - rollRad)));
    }

    private static ExtractedContour BuildSaddlePipeEndCut(
        string contourId,
        ContourKind kind,
        double extremeXMm,
        double rollDeg,
        int segments = 72,
        double startAngleDeg = 0.0)
    {
        bool isLeft = kind == ContourKind.EndCutLeft;
        var cutNormal = isLeft ? new Vec3D(-1.0, 0.0, 0.0) : new Vec3D(1.0, 0.0, 0.0);

        var pts = ImmutableArray.CreateBuilder<ContourSamplePoint>(segments);
        double minX = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;

        for (int i = 0; i < segments; i++)
        {
            double angleDeg = startAngleDeg + (360.0 * i / segments);
            double theta = angleDeg * (Math.PI / 180.0);
            double ny = Math.Sin(theta);
            double nz = Math.Cos(theta);
            double depth = SaddleDepthMm(theta, rollDeg);

            // EndCutLeft extends inward (+X) into the part from StartMm; EndCutRight recedes inward (-X) from EndMm.
            double x = isLeft ? extremeXMm + depth : extremeXMm - depth;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;

            pts.Add(new ContourSamplePoint(
                PositionMm: new Vec3D(x, PipeRadiusMm * ny, PipeRadiusMm * nz),
                SurfaceNormal: new Vec3D(0.0, ny, nz),
                CutFaceNormal: cutNormal,
                BevelAngleDeg: 0.0));
        }

        var array = pts.MoveToImmutable();
        double perimeter = 0.0;
        for (int i = 0; i < array.Length; i++)
            perimeter += array[i].PositionMm.DistanceTo(array[(i + 1) % array.Length].PositionMm);

        return new ExtractedContour(
            ContourId: contourId,
            Kind: kind,
            IsClosed: true,
            Points: array,
            MinXMm: minX,
            MaxXMm: maxX,
            PerimeterMm: perimeter,
            IsOuterContour: true);
    }

    private static ExtractedContour BuildFlatPipeEndCut(
        string contourId,
        ContourKind kind,
        double xMm,
        int segments = 72)
    {
        var cutNormal = kind == ContourKind.EndCutLeft ? new Vec3D(-1.0, 0.0, 0.0) : new Vec3D(1.0, 0.0, 0.0);
        var pts = ImmutableArray.CreateBuilder<ContourSamplePoint>(segments);
        for (int i = 0; i < segments; i++)
        {
            double theta = (2.0 * Math.PI * i) / segments;
            double ny = Math.Sin(theta);
            double nz = Math.Cos(theta);
            pts.Add(new ContourSamplePoint(
                PositionMm: new Vec3D(xMm, PipeRadiusMm * ny, PipeRadiusMm * nz),
                SurfaceNormal: new Vec3D(0.0, ny, nz),
                CutFaceNormal: cutNormal,
                BevelAngleDeg: 0.0));
        }

        return new ExtractedContour(
            ContourId: contourId,
            Kind: kind,
            IsClosed: true,
            Points: pts.MoveToImmutable(),
            MinXMm: xMm,
            MaxXMm: xMm,
            PerimeterMm: 2.0 * Math.PI * PipeRadiusMm,
            IsOuterContour: true);
    }

    private static StockContourInput BuildTuckedSaddlePairInput(
        double gapMm = 3.0,
        double kerfMm = 1.0,
        double p1StartMm = 20.0,
        double lengthMm = 500.0,
        double startAngleDegP1 = 45.0,
        double startAngleDegP2 = 45.0,
        ExtractedContour? extraP2Contour = null,
        string? p2CommonCutPartnerId = null)
    {
        double p1EndMm = p1StartMm + lengthMm; // 520.0
        // Nesting places P2 at: End(P1) - AllowedOverlapBeforeMm + InterPartGap + Kerf.
        // With overlap = 9.372583, gap = 3, kerf = 1 -> Start(P2) = 520 - 5.372583 = 514.627417
        // (axial bounding boxes overlap by 5.37 mm while 3D profile clearance is >= 4.00 mm everywhere).
        double p2StartMm = p1EndMm - SaddleMaxTuckOverlapMm + gapMm + kerfMm;

        var p1Left = BuildFlatPipeEndCut("P1-left", ContourKind.EndCutLeft, p1StartMm);
        var p1Right = BuildSaddlePipeEndCut("P1-right", ContourKind.EndCutRight, p1EndMm, rollDeg: 0.0, startAngleDeg: startAngleDegP1);

        var p2Left = BuildSaddlePipeEndCut("P2-left", ContourKind.EndCutLeft, p2StartMm, rollDeg: 90.0, startAngleDeg: startAngleDegP2);
        var p2Right = BuildFlatPipeEndCut("P2-right", ContourKind.EndCutRight, p2StartMm + lengthMm);

        var p2Contours = extraP2Contour is null
            ? ImmutableArray.Create(p2Left, p2Right)
            : ImmutableArray.Create(extraP2Contour, p2Left, p2Right);

        var p1 = new ExtractedPartContours(
            InstanceId: "P1",
            SourcePath: "p3_saddle.step",
            ProfileFamily: "RoundPipe",
            StartMm: p1StartMm,
            LengthMm: lengthMm,
            SectionWidthMm: 32.0,
            SectionHeightMm: 32.0,
            WallThicknessMm: 2.0,
            IsReversed: false,
            RollDegrees: 0.0,
            AllowedOverlapBeforeMm: 0.0,
            CommonCutPartnerId: null,
            IsTailPiece: false,
            Contours: ImmutableArray.Create(p1Left, p1Right),
            Warnings: ImmutableArray<string>.Empty);

        var p2 = new ExtractedPartContours(
            InstanceId: "P2",
            SourcePath: "p3_saddle.step",
            ProfileFamily: "RoundPipe",
            StartMm: p2StartMm,
            LengthMm: lengthMm,
            SectionWidthMm: 32.0,
            SectionHeightMm: 32.0,
            WallThicknessMm: 2.0,
            IsReversed: false,
            RollDegrees: 90.0,
            AllowedOverlapBeforeMm: SaddleMaxTuckOverlapMm,
            CommonCutPartnerId: p2CommonCutPartnerId,
            IsTailPiece: false,
            Contours: p2Contours,
            Warnings: ImmutableArray<string>.Empty);

        return new StockContourInput(
            StockIndex: 1,
            JobId: "JOB-TUCK-SADDLE",
            StockLengthMm: 6000.0,
            StartGapMm: 10.0,
            HeadTrimMm: 0.0,
            KerfMm: kerfMm,
            RightClampDeadzoneMm: 120.0,
            AllowClampTailRecovery: false,
            FrameConvention: TubeKinematicsSolver.FramePlusXStart,
            Parts: ImmutableArray.Create(p1, p2));
    }

    private static double AnalyticalP1RightBoundaryX(double p1EndMm, double worldY, double worldZ)
    {
        double theta = Math.Atan2(worldY, worldZ);
        return p1EndMm - SaddleDepthMm(theta, rollDeg: 0.0);
    }

    private static double AnalyticalP2LeftBoundaryX(double p2StartMm, double worldY, double worldZ)
    {
        double theta = Math.Atan2(worldY, worldZ);
        return p2StartMm + SaddleDepthMm(theta, rollDeg: 90.0);
    }

    private static double ComputeMinAnalyticalClearance(
        ToolpathContour contour,
        Func<double, double, double> neighbourBoundaryX,
        bool neighbourIsBelow)
    {
        double minClearance = double.PositiveInfinity;

        void CheckPoint(MachinePoint pt)
        {
            double bx = neighbourBoundaryX(pt.WorldYMm, pt.WorldZMm);
            double c = neighbourIsBelow ? pt.WorldXMm - bx : bx - pt.WorldXMm;
            if (c < minClearance)
                minClearance = c;
        }

        CheckPoint(contour.PiercePoint);
        for (int i = 0; i < contour.Moves.Length; i++)
        {
            ToolpathMove move = contour.Moves[i];
            if (move.Kind == ToolpathMoveKind.Rapid)
                continue;

            CheckPoint(move.Target);

            if (i > 0 && move.Kind is ToolpathMoveKind.LeadIn or ToolpathMoveKind.LeadOut or ToolpathMoveKind.Overcut)
            {
                MachinePoint prev = contour.Moves[i - 1].Target;
                for (int s = 1; s < 20; s++)
                {
                    double t = s / 20.0;
                    double wx = prev.WorldXMm + ((move.Target.WorldXMm - prev.WorldXMm) * t);
                    double wy = prev.WorldYMm + ((move.Target.WorldYMm - prev.WorldYMm) * t);
                    double wz = prev.WorldZMm + ((move.Target.WorldZMm - prev.WorldZMm) * t);
                    double bx = neighbourBoundaryX(wy, wz);
                    double c = neighbourIsBelow ? wx - bx : bx - wx;
                    if (c < minClearance)
                        minClearance = c;
                }
            }
        }

        return minClearance;
    }

    // ── 1. CommonCutDeduplicator Safety: Non-Partner Overlap NEVER Dedups ────────────────────────

    [Fact]
    public void CommonCutDeduplicator_NonPartnerOverlap_NeverDedupsEvenWhenBoundsCoincide()
    {
        // Even with AllowedOverlapBeforeMm > 0 AND identical X bounds + anti-parallel normals,
        // CommonCutPartnerId == null MUST keep BOTH cuts and report CommonCutSavedCount == 0.
        var p1Left = BuildFlatPipeEndCut("P1-left", ContourKind.EndCutLeft, 20.0);
        var p1Right = BuildFlatPipeEndCut("P1-right", ContourKind.EndCutRight, 520.0);
        var p2Left = BuildFlatPipeEndCut("P2-left", ContourKind.EndCutLeft, 520.2);
        var p2Right = BuildFlatPipeEndCut("P2-right", ContourKind.EndCutRight, 1020.2);

        var p1 = new ExtractedPartContours("P1", "p.step", "RoundPipe", 20.0, 500.0, 32, 32, 2, false, 0, 0, null, false,
            ImmutableArray.Create(p1Left, p1Right), ImmutableArray<string>.Empty);
        var p2 = new ExtractedPartContours("P2", "p.step", "RoundPipe", 520.2, 500.0, 32, 32, 2, false, 0, 9.37, null, false,
            ImmutableArray.Create(p2Left, p2Right), ImmutableArray<string>.Empty);

        var input = new StockContourInput(1, "JOB-NONPARTNER-OVERLAP", 6000, 10, 0, 0.2, 120, false, null,
            ImmutableArray.Create(p1, p2));

        DeduplicationResult dedup = CommonCutDeduplicator.Deduplicate(input);

        Assert.Equal(0, dedup.CommonCutSavedCount);
        var allContours = dedup.Parts.SelectMany(p => p.Contours).ToList();
        Assert.Equal(4, allContours.Count);
        Assert.Contains(allContours, c => c.Contour.ContourId == "P1-right" && !c.IsSharedCommonCut);
        Assert.Contains(allContours, c => c.Contour.ContourId == "P2-left" && !c.IsSharedCommonCut);
    }

    [Fact]
    public void CommonCutDeduplicator_ExplicitPartner_StillDedupsAndMarksShared()
    {
        var p1Left = BuildFlatPipeEndCut("P1-left", ContourKind.EndCutLeft, 20.0);
        var p1Right = BuildFlatPipeEndCut("P1-right", ContourKind.EndCutRight, 520.0);
        var p2Left = BuildFlatPipeEndCut("P2-left", ContourKind.EndCutLeft, 520.2);
        var p2Right = BuildFlatPipeEndCut("P2-right", ContourKind.EndCutRight, 1020.2);

        var p1 = new ExtractedPartContours("P1", "p.step", "RoundPipe", 20.0, 500.0, 32, 32, 2, false, 0, 0, null, false,
            ImmutableArray.Create(p1Left, p1Right), ImmutableArray<string>.Empty);
        var p2 = new ExtractedPartContours("P2", "p.step", "RoundPipe", 520.2, 500.0, 32, 32, 2, false, 0, 0.0, "P1", false,
            ImmutableArray.Create(p2Left, p2Right), ImmutableArray<string>.Empty);

        var input = new StockContourInput(1, "JOB-EXPLICIT-PARTNER", 6000, 10, 0, 0.2, 120, false, null,
            ImmutableArray.Create(p1, p2));

        ToolpathGenerationResult gen = LaserToolpathPipeline.Generate(input);

        Assert.True(gen.IsSuccess, string.Join("; ", gen.Errors));
        Assert.Equal(1, gen.Toolpath!.Statistics.CommonCutSavedCount);
        Assert.Equal(3, gen.Toolpath.OrderedContours.Length);
        var shared = Assert.Single(gen.Toolpath.OrderedContours, c => c.ContourId == "P1-right");
        Assert.True(shared.IsSharedCommonCut);
        Assert.Equal("P2", shared.CommonCutPartnerId);
        Assert.DoesNotContain(gen.Toolpath.OrderedContours, c => c.ContourId == "P2-left");
    }

    // ── 2. Synthetic Ø32x2 Saddle Tuck: Per-Azimuth Lead Safety & Shortening ────────────────────

    [Theory]
    [InlineData(LeadShape.Linear, 2.0, false)]
    [InlineData(LeadShape.Linear, 12.0, true)]
    [InlineData(LeadShape.Arc, 2.0, false)]
    [InlineData(LeadShape.Arc, 6.0, true)]
    public void SaddleTuck_PerAzimuthLeadGuard_KeepsZeroGougeAndEmitsShorteningWarningWhenNeeded(
        LeadShape leadShape,
        double requestedLeadInMm,
        bool expectShorteningWarning)
    {
        const double gapMm = 3.0;
        const double kerfMm = 1.0;
        const double p1StartMm = 20.0;
        const double lengthMm = 500.0;
        double p1EndMm = p1StartMm + lengthMm;
        double p2StartMm = p1EndMm - SaddleMaxTuckOverlapMm + gapMm + kerfMm;

        // Start contours near the 45° saddle pinch point (clearance = 4.00 mm) so a 6 mm lead
        // would penetrate 2 mm into the neighbour unless shrunk by per-azimuth bounds.
        var input = BuildTuckedSaddlePairInput(
            gapMm: gapMm,
            kerfMm: kerfMm,
            p1StartMm: p1StartMm,
            lengthMm: lengthMm,
            startAngleDegP1: 45.0,
            startAngleDegP2: 45.0);

        var options = LaserExportOptions.Default with
        {
            Kinematics = LaserKinematicsMode.FourAxis,
            LeadInShape = leadShape,
            LeadInLengthMm = requestedLeadInMm,
            LeadOutLengthMm = requestedLeadInMm,
            OvercutLengthMm = 1.0,
            KerfMm = kerfMm,
        };

        ToolpathGenerationResult result = LaserToolpathPipeline.Generate(input, options);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.NotNull(result.Toolpath);
        Assert.Equal(0, result.Toolpath.Statistics.CommonCutSavedCount);
        Assert.Equal(4, result.Toolpath.OrderedContours.Length);

        ToolpathContour p1Right = Assert.Single(result.Toolpath.OrderedContours, c => c.ContourId == "P1-right");
        ToolpathContour p2Left = Assert.Single(result.Toolpath.OrderedContours, c => c.ContourId == "P2-left");
        Assert.False(p1Right.IsSharedCommonCut);
        Assert.False(p2Left.IsSharedCommonCut);

        double minClearanceP1RightToP2 = ComputeMinAnalyticalClearance(
            p1Right,
            (y, z) => AnalyticalP2LeftBoundaryX(p2StartMm, y, z),
            neighbourIsBelow: false);
        double minClearanceP2LeftToP1 = ComputeMinAnalyticalClearance(
            p2Left,
            (y, z) => AnalyticalP1RightBoundaryX(p1EndMm, y, z),
            neighbourIsBelow: true);

        // Every point on both interlocked end cuts must keep >= kerf/2 (0.50 mm) clearance -> 0.000000 mm gouge.
        Assert.True(
            minClearanceP1RightToP2 >= (0.5 * kerfMm) - 0.05,
            FormattableString.Invariant($"P1-right clearance {minClearanceP1RightToP2:F6} mm < kerf/2 ({0.5 * kerfMm:F3} mm)."));
        Assert.True(
            minClearanceP2LeftToP1 >= (0.5 * kerfMm) - 0.05,
            FormattableString.Invariant($"P2-left clearance {minClearanceP2LeftToP1:F6} mm < kerf/2 ({0.5 * kerfMm:F3} mm)."));

        if (expectShorteningWarning)
        {
            Assert.Contains(
                result.Warnings,
                w => (w.Contains("shortened", StringComparison.OrdinalIgnoreCase)
                      || w.Contains("suppressed", StringComparison.OrdinalIgnoreCase))
                     && (w.Contains("P1-right", StringComparison.Ordinal) || w.Contains("P2-left", StringComparison.Ordinal)));
        }
    }

    // ── 3. Lead Suppression Advisory Warning Path ────────────────────────────────────────────────

    [Fact]
    public void SaddleTuck_TightClearanceBelowMinUsefulLead_SuppressesLeadWithClearAdvisoryWarning()
    {
        // Gap = 0.0, Kerf = 1.0 -> at 45° saddle pinch, clearance is 1.00 mm.
        // Wait: required clearance = kerf/2 + 0.10 = 0.60 mm, leaving 0.40 mm axial.
        // Tighten to gap = -0.25 (total clearance at 45° = 0.75 mm > 0 so still physically non-gouging),
        // leaving only 0.15 mm before hitting 0.60 mm -> below MinUsefulLeadMm (0.30 mm) -> MUST suppress!
        const double gapMm = -0.25;
        const double kerfMm = 1.0;
        const double p1StartMm = 20.0;
        const double lengthMm = 500.0;
        double p1EndMm = p1StartMm + lengthMm;
        double p2StartMm = p1EndMm - SaddleMaxTuckOverlapMm + gapMm + kerfMm;

        // Place entry vertex directly at the 45° saddle pinch point by using a single-segment lead test
        // with LeadInAngleDeg = 90° (pure axial approach at the entry vertex).
        var input = BuildTuckedSaddlePairInput(
            gapMm: gapMm,
            kerfMm: kerfMm,
            p1StartMm: p1StartMm,
            lengthMm: lengthMm,
            startAngleDegP1: 45.0,
            startAngleDegP2: 45.0);

        // Add a flat square pair with 0.75 mm gap so sequencer cannot rotate entry away from the pinch
        // AND also verify on the saddle pair with 0.75 mm gap at 45° (where P1-right starts near 45°).
        var options = LaserExportOptions.Default with
        {
            LeadInShape = LeadShape.Linear,
            LeadInLengthMm = 2.0,
            LeadInAngleDeg = 90.0,
            LeadOutLengthMm = 2.0,
            KerfMm = kerfMm,
        };

        // Planar adjacent non-shared pair with 0.75 mm gap (available room = 0.75 - 0.60 = 0.15 mm < 0.30 mm).
        var sq1 = new ExtractedPartContours("SQ1", "sq.step", "RoundPipe", 20.0, 500.0, 32, 32, 2, false, 0, 0, null, false,
            ImmutableArray.Create(
                BuildFlatPipeEndCut("SQ1-left", ContourKind.EndCutLeft, 20.0),
                BuildFlatPipeEndCut("SQ1-right", ContourKind.EndCutRight, 520.0)),
            ImmutableArray<string>.Empty);
        var sq2 = new ExtractedPartContours("SQ2", "sq.step", "RoundPipe", 520.75, 500.0, 32, 32, 2, false, 0, 0, null, false,
            ImmutableArray.Create(
                BuildFlatPipeEndCut("SQ2-left", ContourKind.EndCutLeft, 520.75),
                BuildFlatPipeEndCut("SQ2-right", ContourKind.EndCutRight, 1020.75)),
            ImmutableArray<string>.Empty);

        var tightInput = new StockContourInput(1, "JOB-SUPPRESS", 6000, 10, 0, kerfMm, 120, false, null,
            ImmutableArray.Create(sq1, sq2));

        ToolpathGenerationResult tightRes = LaserToolpathPipeline.Generate(tightInput, options);

        Assert.True(tightRes.IsSuccess, string.Join("; ", tightRes.Errors));
        var sq1Right = Assert.Single(tightRes.Toolpath!.OrderedContours, c => c.ContourId == "SQ1-right");
        var sq2Left = Assert.Single(tightRes.Toolpath.OrderedContours, c => c.ContourId == "SQ2-left");

        // Lead-in and lead-out MUST be suppressed (pierce directly on contour).
        Assert.DoesNotContain(sq1Right.Moves, m => m.Kind is ToolpathMoveKind.LeadIn or ToolpathMoveKind.LeadOut);
        Assert.DoesNotContain(sq2Left.Moves, m => m.Kind is ToolpathMoveKind.LeadIn or ToolpathMoveKind.LeadOut);
        Assert.Equal(520.0, sq1Right.PiercePoint.WorldXMm, precision: 4);
        Assert.Equal(520.75, sq2Left.PiercePoint.WorldXMm, precision: 4);

        // Advisory warning must name part, contour, neighbour, and clearance.
        Assert.Contains(tightRes.Warnings, w =>
            w.Contains("SUPPRESSED", StringComparison.OrdinalIgnoreCase)
            && w.Contains("SQ1", StringComparison.Ordinal)
            && w.Contains("SQ1-right", StringComparison.Ordinal)
            && w.Contains("SQ2", StringComparison.Ordinal)
            && w.Contains("0.75", StringComparison.Ordinal));
        Assert.Contains(tightRes.Warnings, w =>
            w.Contains("SUPPRESSED", StringComparison.OrdinalIgnoreCase)
            && w.Contains("SQ2", StringComparison.Ordinal)
            && w.Contains("SQ2-left", StringComparison.Ordinal)
            && w.Contains("SQ1", StringComparison.Ordinal)
            && w.Contains("0.75", StringComparison.Ordinal));

        // Also verify the tight saddle pair itself succeeds with zero gouge!
        ToolpathGenerationResult saddleTightRes = LaserToolpathPipeline.Generate(input, options);
        Assert.True(saddleTightRes.IsSuccess, string.Join("; ", saddleTightRes.Errors));
        var sP1Right = Assert.Single(saddleTightRes.Toolpath!.OrderedContours, c => c.ContourId == "P1-right");
        var sP2Left = Assert.Single(saddleTightRes.Toolpath.OrderedContours, c => c.ContourId == "P2-left");
        Assert.True(ComputeMinAnalyticalClearance(sP1Right, (y, z) => AnalyticalP2LeftBoundaryX(p2StartMm, y, z), false) >= 0.5 * kerfMm - 0.05);
        Assert.True(ComputeMinAnalyticalClearance(sP2Left, (y, z) => AnalyticalP1RightBoundaryX(p1EndMm, y, z), true) >= 0.5 * kerfMm - 0.05);
    }

    [Fact]
    public void SaddleTuck_DirectPinchAt45Deg_ShrinksLongLeadToExactClearanceAndSuppressesBelowMinUsefulLead()
    {
        // Directly test LeadInOutGenerator on P2-left entering at theta = 45° (the exact saddle pinch),
        // without sequencer rotation away from 45°:
        // Case A: gap = 3, kerf = 1 -> pinch clearance = 4.00 mm, required = 0.60 mm -> 5.0 mm axial lead shrinks to ~3.40 mm!
        const double kerfMm = 1.0;
        const double p1StartMm = 20.0;
        const double lengthMm = 500.0;
        double p1EndMm = p1StartMm + lengthMm;

        var inputNormal = BuildTuckedSaddlePairInput(gapMm: 3.0, kerfMm: kerfMm, p1StartMm: p1StartMm, lengthMm: lengthMm, startAngleDegP1: 45.0, startAngleDegP2: 45.0);
        ExtractedContour p2LeftNormal = inputNormal.Parts[1].Contours.Single(c => c.ContourId == "P2-left");
        var seqNormal = ImmutableArray.Create(new SequencedContour(
            SequenceOrder: 1,
            PartInstanceId: "P2",
            PartOrderIndex: 1,
            ContourId: "P2-left",
            Kind: ContourKind.EndCutLeft,
            IsClosed: true,
            IsOuterContour: true,
            IsSharedCommonCut: false,
            CommonCutPartnerId: null,
            Points: p2LeftNormal.Points));

        var axialOpts = LaserExportOptions.Default with
        {
            LeadInShape = LeadShape.Linear,
            LeadInAngleDeg = 90.0,
            LeadInLengthMm = 5.0,
            LeadOutLengthMm = 5.0,
            KerfMm = kerfMm,
        };

        LeadGenerationResult resNormal = LeadInOutGenerator.Generate(seqNormal, inputNormal, axialOpts);
        LeadEquippedContour fitted = Assert.Single(resNormal.Contours);
        double leadLen = p2LeftNormal.Points[0].PositionMm.DistanceTo(fitted.PiercePoint.PositionMm);

        // Perpendicular 90° lead on the sloped 45° saddle curve drifts laterally toward P1's ear (theta < 45°),
        // so the per-azimuth guard shortens it strictly below 5.0 mm (even shorter than the 3.40 mm purely axial gap!)
        // and lands right at the kerf/2 + 0.10 = 0.60 mm clearance floor at pierce's actual shifted azimuth.
        Assert.InRange(leadLen, LeadInOutGenerator.MinUsefulLeadMm, 4.0);
        double p1BoundAtPierce = AnalyticalP1RightBoundaryX(p1EndMm, fitted.PiercePoint.PositionMm.Y, fitted.PiercePoint.PositionMm.Z);
        double clearanceAtPierce = fitted.PiercePoint.PositionMm.X - p1BoundAtPierce;
        Assert.InRange(clearanceAtPierce, (0.5 * kerfMm) + LeadInOutGenerator.NeighbourClearanceMarginMm - 0.02, 0.65);
        Assert.Contains(resNormal.Warnings, w => w.Contains("shortened", StringComparison.OrdinalIgnoreCase) && w.Contains("P2-left", StringComparison.Ordinal));

        // Case B: tighter saddle tuck with 0.80 mm clearance at 45° (available = 0.80 - 0.60 = 0.20 mm < 0.30 mm) -> SUPPRESSED!
        var inputTight = BuildTuckedSaddlePairInput(gapMm: -0.20, kerfMm: kerfMm, p1StartMm: p1StartMm, lengthMm: lengthMm, startAngleDegP1: 45.0, startAngleDegP2: 45.0);
        ExtractedContour p2LeftTight = inputTight.Parts[1].Contours.Single(c => c.ContourId == "P2-left");
        var seqTight = ImmutableArray.Create(seqNormal[0] with { Points = p2LeftTight.Points });

        LeadGenerationResult resTight = LeadInOutGenerator.Generate(seqTight, inputTight, axialOpts);
        LeadEquippedContour suppressed = Assert.Single(resTight.Contours);
        Assert.DoesNotContain(suppressed.Waypoints, w => w.Kind is ToolpathMoveKind.LeadIn or ToolpathMoveKind.LeadOut);
        Assert.Equal(p2LeftTight.Points[0].PositionMm.X, suppressed.PiercePoint.PositionMm.X, precision: 6);
        Assert.Contains(resTight.Warnings, w =>
            w.Contains("SUPPRESSED", StringComparison.OrdinalIgnoreCase)
            && w.Contains("P2", StringComparison.Ordinal)
            && w.Contains("P2-left", StringComparison.Ordinal)
            && w.Contains("P1", StringComparison.Ordinal));
    }

    // ── 4. Inner Holes Unaffected & Open-Profile Section-Plane Guard ─────────────────────────────

    [Fact]
    public void SaddleTuck_InnerHoleLeadInOutUnaffected()
    {
        // Circular Ø10 mm hole on the +Z wall of P2 at X = 700 mm.
        var holePts = ImmutableArray.CreateBuilder<ContourSamplePoint>(24);
        for (int i = 0; i < 24; i++)
        {
            double a = (2.0 * Math.PI * i) / 24;
            double hx = 700.0 + (5.0 * Math.Cos(a));
            double hy = 5.0 * Math.Sin(a);
            double hz = Math.Sqrt((PipeRadiusMm * PipeRadiusMm) - (hy * hy));
            Vec3D surfN = new Vec3D(0, hy, hz).Normalized();
            holePts.Add(new ContourSamplePoint(new Vec3D(hx, hy, hz), surfN, new Vec3D(Math.Cos(a), Math.Sin(a), 0), 0.0));
        }

        var hole = new ExtractedContour("P2-HOLE", ContourKind.InnerHole, true, holePts.MoveToImmutable(), 695.0, 705.0, 10.0 * Math.PI, false);
        var input = BuildTuckedSaddlePairInput(extraP2Contour: hole);
        var opts = LaserExportOptions.Default with { LeadInLengthMm = 2.0, LeadOutLengthMm = 1.0, KerfMm = 1.0 };

        ToolpathGenerationResult res = LaserToolpathPipeline.Generate(input, opts);

        Assert.True(res.IsSuccess, string.Join("; ", res.Errors));
        var solvedHole = Assert.Single(res.Toolpath!.OrderedContours, c => c.ContourId == "P2-HOLE");
        Assert.Contains(solvedHole.Moves, m => m.Kind == ToolpathMoveKind.LeadIn && m.LaserOn);
        Assert.Contains(solvedHole.Moves, m => m.Kind == ToolpathMoveKind.LeadOut && m.LaserOn);
        Assert.DoesNotContain(
            res.Warnings,
            w => w.Contains("P2-HOLE", StringComparison.Ordinal)
                 && (w.Contains("clamped", StringComparison.OrdinalIgnoreCase)
                     || w.Contains("shortened", StringComparison.OrdinalIgnoreCase)
                     || w.Contains("suppressed", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void OpenProfile_TuckedCopedChannel_GuardsUsingNearestSectionPlanePoints()
    {
        // Two C-channel open-profile parts where P1's top flange is recessed and P2's top flange tucks in.
        // P1: web at Y=-20 (X=510), bottom flange at Z=-25 (X=510), top flange recessed at Z=+25 (X=490).
        // P2: top flange tucked to X=495 (Z=+25), web at Y=-20 (X=515), bottom flange at Z=-25 (X=515).
        // Axial bounding boxes overlap by 15 mm (495 vs 510), but section-plane clearance is 5.0 mm everywhere!
        var nPosX = new Vec3D(1, 0, 0);
        var nNegX = new Vec3D(-1, 0, 0);

        ExtractedContour MakeOpenPass(string id, ContourKind kind, Vec3D cutN, params (double X, double Y, double Z, double Ny, double Nz)[] v)
        {
            var pts = v.Select(p => new ContourSamplePoint(
                new Vec3D(p.X, p.Y, p.Z),
                new Vec3D(0, p.Ny, p.Nz).Normalized(),
                cutN,
                0.0)).ToImmutableArray();
            return new ExtractedContour(id, kind, false, pts, pts.Min(p => p.PositionMm.X), pts.Max(p => p.PositionMm.X), 100.0, true);
        }

        var c1 = new ExtractedPartContours("CH1", "ch.step", "Channel", 20.0, 490.0, 40, 50, 3, false, 0, 0, null, false,
            ImmutableArray.Create(
                MakeOpenPass("CH1-L", ContourKind.EndCutLeft, nNegX, (20, 20, 25, 0, 1), (20, -20, 25, 0, 1), (20, -20, -25, -1, 0), (20, 20, -25, 0, -1)),
                MakeOpenPass("CH1-R-top", ContourKind.EndCutRight, nPosX, (490, -20, 25, 0, 1), (490, 20, 25, 0, 1)),
                MakeOpenPass("CH1-R-web", ContourKind.EndCutRight, nPosX, (510, -20, 20, -1, 0), (510, -20, -20, -1, 0)),
                MakeOpenPass("CH1-R-bot", ContourKind.EndCutRight, nPosX, (510, -20, -25, 0, -1), (510, 20, -25, 0, -1))),
            ImmutableArray<string>.Empty);

        var c2 = new ExtractedPartContours("CH2", "ch.step", "Channel", 495.0, 490.0, 40, 50, 3, false, 0, 15.0, null, false,
            ImmutableArray.Create(
                MakeOpenPass("CH2-L-top", ContourKind.EndCutLeft, nNegX, (495, -20, 25, 0, 1), (495, 20, 25, 0, 1)),
                MakeOpenPass("CH2-L-web", ContourKind.EndCutLeft, nNegX, (515, -20, 20, -1, 0), (515, -20, -20, -1, 0)),
                MakeOpenPass("CH2-L-bot", ContourKind.EndCutLeft, nNegX, (515, -20, -25, 0, -1), (515, 20, -25, 0, -1)),
                MakeOpenPass("CH2-R", ContourKind.EndCutRight, nPosX, (985, 20, 25, 0, 1), (985, -20, 25, 0, 1), (985, -20, -25, -1, 0), (985, 20, -25, 0, -1))),
            ImmutableArray<string>.Empty);

        var input = new StockContourInput(1, "JOB-OPEN-TUCK", 6000, 10, 0, 1.0, 120, false, null,
            ImmutableArray.Create(c1, c2));

        var opts = LaserExportOptions.Default with { LeadInLengthMm = 8.0, LeadOutLengthMm = 8.0, KerfMm = 1.0 };
        ToolpathGenerationResult res = LaserToolpathPipeline.Generate(input, opts);

        Assert.True(res.IsSuccess, string.Join("; ", res.Errors));
        Assert.Equal(0, res.Toolpath!.Statistics.CommonCutSavedCount);

        // CH1-R-top (X=490) must stay <= 495 - 0.60 = 494.40; CH2-L-top (X=495) must stay >= 490 + 0.60 = 490.60.
        var ch1Top = Assert.Single(res.Toolpath.OrderedContours, c => c.ContourId == "CH1-R-top");
        var ch2Top = Assert.Single(res.Toolpath.OrderedContours, c => c.ContourId == "CH2-L-top");
        Assert.All(ch1Top.Moves, m => Assert.True(m.Target.WorldXMm <= 494.4 + 1e-4, $"CH1-R-top exceeded clearance: X={m.Target.WorldXMm:F4}"));
        Assert.All(ch2Top.Moves, m => Assert.True(m.Target.WorldXMm >= 490.6 - 1e-4, $"CH2-L-top exceeded clearance: X={m.Target.WorldXMm:F4}"));
    }

    // ── 5. Fail-Closed BeforeExportValidator NEIGHBOUR-GOUGE Gate ────────────────────────────────

    [Theory]
    [InlineData(ToolpathMoveKind.LeadIn)]
    [InlineData(ToolpathMoveKind.LeadOut)]
    [InlineData(ToolpathMoveKind.Overcut)]
    [InlineData(ToolpathMoveKind.Cut)]
    public void BeforeExportValidator_RejectsHandCraftedGougingMoveInBoth1ArgAnd2ArgOverloads(ToolpathMoveKind gougeKind)
    {
        // Generate a valid tucked saddle pair first, then mutate a single point of P2-left so it
        // penetrates P1-right's material by 0.25 mm at its exact azimuth (e.g. theta = 0° where P1's ear is at X = 520.0).
        var input = BuildTuckedSaddlePairInput(gapMm: 3.0, kerfMm: 1.0);
        var opts = LaserExportOptions.Default with { LeadInLengthMm = 2.0, LeadOutLengthMm = 1.0, OvercutLengthMm = 1.0, KerfMm = 1.0 };
        ToolpathGenerationResult validGen = LaserToolpathPipeline.Generate(input, opts);
        Assert.True(validGen.IsSuccess, string.Join("; ", validGen.Errors));
        StockToolpath validToolpath = validGen.Toolpath!;

        // Baseline must pass both 1-arg and 2-arg validation.
        Assert.True(BeforeExportValidator.Validate(validToolpath).IsValid);
        Assert.True(BeforeExportValidator.Validate(validToolpath, input).IsValid);

        int p2LeftIdx = -1;
        for (int i = 0; i < validToolpath.OrderedContours.Length; i++)
        {
            if (validToolpath.OrderedContours[i].ContourId == "P2-left")
            {
                p2LeftIdx = i;
                break;
            }
        }

        Assert.True(p2LeftIdx >= 0);
        ToolpathContour p2Left = validToolpath.OrderedContours[p2LeftIdx];

        // At (Y = 0, Z = +16) [theta = 0°], P1-right's ear extends to X = 520.0 mm.
        // Place a gouging point at X = 519.75 (0.25 mm inside P1's ear!).
        MachinePoint GougeAtP1Ear(MachinePoint template) => template with
        {
            XMm = 519.75,
            WorldXMm = 519.75,
            WorldYMm = 0.0,
            WorldZMm = PipeRadiusMm,
        };

        ToolpathContour mutatedContour;
        if (gougeKind == ToolpathMoveKind.LeadIn)
        {
            // Mutate pierce point (start of LeadIn) into P1's ear.
            MachinePoint badPierce = GougeAtP1Ear(p2Left.PiercePoint);
            var badMoves = p2Left.Moves.SetItem(0, p2Left.Moves[0] with { Target = badPierce });
            mutatedContour = p2Left with { PiercePoint = badPierce, Moves = badMoves };
        }
        else
        {
            int targetMoveIdx = -1;
            for (int i = 0; i < p2Left.Moves.Length; i++)
            {
                if (p2Left.Moves[i].Kind == gougeKind)
                {
                    targetMoveIdx = i;
                    break;
                }
            }

            Assert.True(targetMoveIdx >= 0, $"Expected a {gougeKind} move on P2-left.");
            MachinePoint badTarget = GougeAtP1Ear(p2Left.Moves[targetMoveIdx].Target);
            mutatedContour = p2Left with { Moves = p2Left.Moves.SetItem(targetMoveIdx, p2Left.Moves[targetMoveIdx] with { Target = badTarget }) };
        }

        StockToolpath badToolpath = validToolpath with
        {
            OrderedContours = validToolpath.OrderedContours.SetItem(p2LeftIdx, mutatedContour),
        };

        // 1-arg Validate(StockToolpath) reconstructs neighbour boundaries from toolpath.Parts!
        ToolpathValidationResult val1 = BeforeExportValidator.Validate(badToolpath);
        Assert.False(val1.IsValid, $"1-arg BeforeExportValidator should have rejected gouging {gougeKind}.");
        Assert.Contains(val1.Errors, e => e.Contains("neighbour gouge", StringComparison.OrdinalIgnoreCase) && e.Contains("P1", StringComparison.Ordinal));

        // 2-arg Validate(StockToolpath, StockContourInput) also rejects fail-closed!
        ToolpathValidationResult val2 = BeforeExportValidator.Validate(badToolpath, input);
        Assert.False(val2.IsValid, $"2-arg BeforeExportValidator should have rejected gouging {gougeKind}.");
        Assert.Contains(val2.Errors, e => e.Contains("neighbour gouge", StringComparison.OrdinalIgnoreCase) && e.Contains("P1", StringComparison.Ordinal));
    }

    // ── 6. End-to-End 4-Axis G-Code Export Across All 3 Dialects on Tucked Saddle Bar ───────────

    [Theory]
    [InlineData(PostProcessorKind.GenericIso)]
    [InlineData(PostProcessorKind.BochuFscut)]
    [InlineData(PostProcessorKind.Siemens840D)]
    public void TuckedSaddleBar_4AxisEndToEndExport_ValidGCodeAcrossAllThreeDialects(PostProcessorKind dialect)
    {
        const double gapMm = 3.0;
        const double kerfMm = 1.0;
        const double p1StartMm = 20.0;
        const double lengthMm = 500.0;
        double p1EndMm = p1StartMm + lengthMm;
        double p2StartMm = p1EndMm - SaddleMaxTuckOverlapMm + gapMm + kerfMm;

        var input = BuildTuckedSaddlePairInput(gapMm: gapMm, kerfMm: kerfMm, p1StartMm: p1StartMm, lengthMm: lengthMm);
        var options = LaserExportOptions.Default with
        {
            PostProcessor = dialect,
            Kinematics = LaserKinematicsMode.FourAxis,
            RotaryAxis = LaserRotaryAxis.C,
            LeadInShape = LeadShape.Linear,
            LeadInLengthMm = 12.0, // Exceeds ear-to-trough 10.63 mm clearance -> triggers shortening warning
            LeadOutLengthMm = 2.0,
            OvercutLengthMm = 0.5,
            KerfMm = kerfMm,
        };

        ToolpathGenerationResult gen = LaserToolpathPipeline.Generate(input, options);
        Assert.True(gen.IsSuccess, string.Join("; ", gen.Errors));
        Assert.NotNull(gen.Toolpath);

        // Both end cuts present (no dedup), zero gouge, lead shortening warning emitted.
        Assert.Equal(0, gen.Toolpath.Statistics.CommonCutSavedCount);
        Assert.Equal(4, gen.Toolpath.OrderedContours.Length);
        Assert.Contains(gen.Toolpath.OrderedContours, c => c.ContourId == "P1-right");
        Assert.Contains(gen.Toolpath.OrderedContours, c => c.ContourId == "P2-left");
        Assert.Contains(gen.Warnings, w => w.Contains("shortened", StringComparison.OrdinalIgnoreCase));

        double c1 = ComputeMinAnalyticalClearance(
            gen.Toolpath.OrderedContours.Single(c => c.ContourId == "P1-right"),
            (y, z) => AnalyticalP2LeftBoundaryX(p2StartMm, y, z),
            neighbourIsBelow: false);
        double c2 = ComputeMinAnalyticalClearance(
            gen.Toolpath.OrderedContours.Single(c => c.ContourId == "P2-left"),
            (y, z) => AnalyticalP1RightBoundaryX(p1EndMm, y, z),
            neighbourIsBelow: true);
        Assert.True(c1 >= (0.5 * kerfMm) - 0.05, $"P1-right min clearance={c1:F6}");
        Assert.True(c2 >= (0.5 * kerfMm) - 0.05, $"P2-left min clearance={c2:F6}");

        // Emit G-code and verify strict dialect syntax + laser/gas on/off pairing.
        string gcode = GCodePostProcessor.Emit(gen.Toolpath, options);
        Assert.False(string.IsNullOrWhiteSpace(gcode));
        Assert.DoesNotContain("NaN", gcode, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Infinity", gcode, StringComparison.OrdinalIgnoreCase);

        PostProcessorProfile profile = GCodePostProcessor.GetProfile(dialect);
        VerifyLaserAndGasPairing(gcode, profile, expectedContours: 4);
    }

    private static void VerifyLaserAndGasPairing(string gcode, PostProcessorProfile profile, int expectedContours)
    {
        bool laserOn = false;
        bool gasOn = false;
        int laserOnCount = 0;
        int laserOffCount = 0;
        int gasOnCount = 0;
        int gasOffCount = 0;
        int g01Count = 0;

        foreach (string raw in gcode.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line == "%" || line.StartsWith("O", StringComparison.Ordinal))
                continue;
            if (profile.CommentPrefix == "(" && line.StartsWith("(", StringComparison.Ordinal))
                continue;
            if (profile.CommentPrefix != "(" && line.StartsWith(";", StringComparison.Ordinal))
                continue;

            Assert.DoesNotContain(",", line, StringComparison.Ordinal);

            if (line == profile.GasOnCode)
            {
                Assert.False(gasOn, "Gas turned on twice without GasOff.");
                gasOn = true;
                gasOnCount++;
            }
            else if (line == profile.GasOffCode)
            {
                Assert.True(gasOn, "Gas turned off without GasOn.");
                Assert.False(laserOn, "Gas turned off while laser was active.");
                gasOn = false;
                gasOffCount++;
            }
            else if (line == profile.LaserOnCode)
            {
                Assert.False(laserOn, "Laser turned on twice without LaserOff.");
                Assert.True(gasOn, "Laser turned on before assist gas.");
                laserOn = true;
                laserOnCount++;
            }
            else if (line == profile.LaserOffCode)
            {
                Assert.True(laserOn, "Laser turned off without LaserOn.");
                laserOn = false;
                laserOffCount++;
            }
            else if (line.StartsWith("G00 ", StringComparison.Ordinal))
            {
                Assert.False(laserOn, $"Rapid G00 emitted while laser ON: {line}");
            }
            else if (line.StartsWith("G01 ", StringComparison.Ordinal))
            {
                Assert.True(laserOn, $"Cutting G01 emitted while laser OFF: {line}");
                Assert.DoesNotContain(" B", line, StringComparison.Ordinal); // 4-axis mode: zero bevel axis
                g01Count++;
            }
        }

        Assert.False(laserOn, "Program ended with laser still ON.");
        Assert.False(gasOn, "Program ended with assist gas still ON.");
        Assert.Equal(expectedContours, laserOnCount);
        Assert.Equal(expectedContours, laserOffCount);
        Assert.Equal(expectedContours, gasOnCount);
        Assert.Equal(expectedContours, gasOffCount);
        Assert.True(g01Count > expectedContours * 10, $"Expected rich 3D saddle G01 moves, got {g01Count}.");
    }
}
