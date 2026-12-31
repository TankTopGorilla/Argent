using System.Collections.Immutable;
using Argent.Domain.Toolpath;

namespace Argent.Domain.Tests;

public sealed class LaserToolpathTests
{
    // ── Helper Builders ───────────────────────────────────────────────────────────────────────────

    private static ExtractedContour BuildSquareEndCut(
        string id,
        ContourKind kind,
        double x,
        double halfSize = 20.0,
        double miterBevelDeg = 0.0)
    {
        // Planar square loop with flat wall midpoints and corner transitions.
        var cutNormal = miterBevelDeg == 0.0
            ? (kind == ContourKind.EndCutLeft ? new Vec3D(-1, 0, 0) : new Vec3D(1, 0, 0))
            : new Vec3D(
                Math.Cos(miterBevelDeg * Math.PI / 180.0),
                0.0,
                Math.Sin(miterBevelDeg * Math.PI / 180.0));

        double s = Math.Sqrt(0.5);
        var pts = ImmutableArray.Create(
            // Top wall (+Z)
            Pt(x, 0, halfSize, 0, 0, 1, cutNormal, miterBevelDeg),
            Pt(x, halfSize, halfSize, 0, 0, 1, cutNormal, miterBevelDeg),
            Pt(x, halfSize, halfSize, 0, s, s, cutNormal, miterBevelDeg * s),
            // Right wall (+Y)
            Pt(x, halfSize, halfSize, 0, 1, 0, cutNormal, 0.0),
            Pt(x, halfSize, 0, 0, 1, 0, cutNormal, 0.0),
            Pt(x, halfSize, -halfSize, 0, 1, 0, cutNormal, 0.0),
            Pt(x, halfSize, -halfSize, 0, s, -s, cutNormal, -miterBevelDeg * s),
            // Bottom wall (-Z)
            Pt(x, halfSize, -halfSize, 0, 0, -1, cutNormal, -miterBevelDeg),
            Pt(x, 0, -halfSize, 0, 0, -1, cutNormal, -miterBevelDeg),
            Pt(x, -halfSize, -halfSize, 0, 0, -1, cutNormal, -miterBevelDeg),
            Pt(x, -halfSize, -halfSize, 0, -s, -s, cutNormal, -miterBevelDeg * s),
            // Left wall (-Y)
            Pt(x, -halfSize, -halfSize, 0, -1, 0, cutNormal, 0.0),
            Pt(x, -halfSize, 0, 0, -1, 0, cutNormal, 0.0),
            Pt(x, -halfSize, halfSize, 0, -1, 0, cutNormal, 0.0),
            Pt(x, -halfSize, halfSize, 0, -s, s, cutNormal, miterBevelDeg * s),
            Pt(x, -halfSize, halfSize, 0, 0, 1, cutNormal, miterBevelDeg));

        return new ExtractedContour(
            ContourId: id,
            Kind: kind,
            IsClosed: true,
            Points: pts,
            MinXMm: x,
            MaxXMm: x,
            PerimeterMm: 8.0 * halfSize,
            IsOuterContour: true);
    }

    private static ExtractedContour BuildRoundPipeEndCut(
        string id,
        ContourKind kind,
        double x,
        double radius = 16.0,
        int segments = 36,
        double startAngleDeg = 0.0)
    {
        var cutNormal = kind == ContourKind.EndCutLeft ? new Vec3D(-1, 0, 0) : new Vec3D(1, 0, 0);
        var builder = ImmutableArray.CreateBuilder<ContourSamplePoint>(segments);
        for (int i = 0; i < segments; i++)
        {
            double angleRad = ((startAngleDeg + (360.0 * i / segments)) * Math.PI) / 180.0;
            double ny = Math.Sin(angleRad);
            double nz = Math.Cos(angleRad);
            builder.Add(new ContourSamplePoint(
                PositionMm: new Vec3D(x, radius * ny, radius * nz),
                SurfaceNormal: new Vec3D(0, ny, nz),
                CutFaceNormal: cutNormal,
                BevelAngleDeg: 0.0));
        }

        return new ExtractedContour(
            ContourId: id,
            Kind: kind,
            IsClosed: true,
            Points: builder.MoveToImmutable(),
            MinXMm: x,
            MaxXMm: x,
            PerimeterMm: 2.0 * Math.PI * radius,
            IsOuterContour: true);
    }

    private static ExtractedContour BuildCircularHoleOnWall(
        string id,
        double centerX,
        double diameterMm,
        Vec3D wallNormal,
        double wallOffsetMm = 20.0,
        int segments = 24)
    {
        double r = 0.5 * diameterMm;
        Vec3D n = wallNormal.Normalized();
        Vec3D u = Vec3D.UnitX;
        Vec3D v = Vec3D.Cross(n, u).Normalized();
        Vec3D center = new Vec3D(centerX, 0, 0) + (n * wallOffsetMm);

        var builder = ImmutableArray.CreateBuilder<ContourSamplePoint>(segments);
        for (int i = 0; i < segments; i++)
        {
            double theta = (2.0 * Math.PI * i) / segments;
            Vec3D radial = (u * Math.Cos(theta)) + (v * Math.Sin(theta));
            Vec3D pos = center + (radial * r);
            builder.Add(new ContourSamplePoint(
                PositionMm: pos,
                SurfaceNormal: n,
                CutFaceNormal: radial,
                BevelAngleDeg: 0.0));
        }

        return new ExtractedContour(
            ContourId: id,
            Kind: ContourKind.InnerHole,
            IsClosed: true,
            Points: builder.MoveToImmutable(),
            MinXMm: centerX - r,
            MaxXMm: centerX + r,
            PerimeterMm: Math.PI * diameterMm,
            IsOuterContour: false);
    }

    private static ExtractedPartContours BuildSquarePart(
        string instanceId,
        double startMm,
        double lengthMm,
        IEnumerable<ExtractedContour>? extraContours = null,
        string? commonCutPartnerId = null,
        double allowedOverlapBeforeMm = 0.0,
        bool isTailPiece = false,
        double rightMiterBevelDeg = 0.0,
        double leftMiterBevelDeg = 0.0)
    {
        var contours = ImmutableArray.CreateBuilder<ExtractedContour>();
        contours.Add(BuildSquareEndCut($"{instanceId}-left", ContourKind.EndCutLeft, startMm, 20.0, leftMiterBevelDeg));
        contours.Add(BuildSquareEndCut($"{instanceId}-right", ContourKind.EndCutRight, startMm + lengthMm, 20.0, rightMiterBevelDeg));
        if (extraContours is not null)
            contours.AddRange(extraContours);

        return new ExtractedPartContours(
            InstanceId: instanceId,
            SourcePath: $"{instanceId}.step",
            ProfileFamily: "RectangularTube",
            StartMm: startMm,
            LengthMm: lengthMm,
            SectionWidthMm: 40.0,
            SectionHeightMm: 40.0,
            WallThicknessMm: 2.0,
            IsReversed: false,
            RollDegrees: 0.0,
            AllowedOverlapBeforeMm: allowedOverlapBeforeMm,
            CommonCutPartnerId: commonCutPartnerId,
            IsTailPiece: isTailPiece,
            Contours: contours.ToImmutable(),
            Warnings: ImmutableArray<string>.Empty);
    }

    private static ContourSamplePoint Pt(
        double x, double y, double z,
        double nx, double ny, double nz,
        Vec3D cutNormal,
        double bevelDeg) =>
        new(
            PositionMm: new Vec3D(x, y, z),
            SurfaceNormal: new Vec3D(nx, ny, nz).Normalized(),
            CutFaceNormal: cutNormal,
            BevelAngleDeg: bevelDeg);

    // ── 1. Common-Cut Deduplication Tests ─────────────────────────────────────────────────────────

    [Fact]
    public void CommonCutDeduplication_PartnerParts_SavesDuplicateCutAndMarksSharedPass()
    {
        var partA = BuildSquarePart("P1", startMm: 10.0, lengthMm: 500.0);
        var partB = BuildSquarePart("P2", startMm: 510.2, lengthMm: 500.0, commonCutPartnerId: "P1");

        var input = new StockContourInput(
            StockIndex: 1,
            JobId: "JOB-CC-1",
            StockLengthMm: 6000.0,
            StartGapMm: 10.0,
            HeadTrimMm: 0.0,
            KerfMm: 0.2,
            RightClampDeadzoneMm: 120.0,
            AllowClampTailRecovery: false,
            FrameConvention: null,
            Parts: ImmutableArray.Create(partA, partB));

        var result = LaserToolpathPipeline.Generate(input);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.NotNull(result.Toolpath);
        Assert.Equal(1, result.Toolpath.Statistics.CommonCutSavedCount);
        Assert.Equal(3, result.Toolpath.OrderedContours.Length); // P1-left, P1-right (shared), P2-right

        var sharedContour = Assert.Single(result.Toolpath.OrderedContours, c => c.ContourId == "P1-right");
        Assert.True(sharedContour.IsSharedCommonCut);
        Assert.Equal("P2", sharedContour.CommonCutPartnerId);

        Assert.DoesNotContain(result.Toolpath.OrderedContours, c => c.ContourId == "P2-left");
    }

    [Fact]
    public void CommonCutDeduplication_NonPartnerAdjacentParts_KeepsBothEndCuts()
    {
        var partA = BuildSquarePart("P1", startMm: 10.0, lengthMm: 500.0);
        var partB = BuildSquarePart("P2", startMm: 510.2, lengthMm: 500.0, commonCutPartnerId: null, allowedOverlapBeforeMm: 0.0);

        var input = new StockContourInput(
            StockIndex: 1,
            JobId: "JOB-NOCC",
            StockLengthMm: 6000.0,
            StartGapMm: 10.0,
            HeadTrimMm: 0.0,
            KerfMm: 0.2,
            RightClampDeadzoneMm: 120.0,
            AllowClampTailRecovery: false,
            FrameConvention: null,
            Parts: ImmutableArray.Create(partA, partB));

        var result = LaserToolpathPipeline.Generate(input);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.NotNull(result.Toolpath);
        Assert.Equal(0, result.Toolpath.Statistics.CommonCutSavedCount);
        Assert.Equal(4, result.Toolpath.OrderedContours.Length);
        Assert.All(result.Toolpath.OrderedContours, c => Assert.False(c.IsSharedCommonCut));
        Assert.Contains(result.Toolpath.OrderedContours, c => c.ContourId == "P1-right");
        Assert.Contains(result.Toolpath.OrderedContours, c => c.ContourId == "P2-left");
    }

    [Fact]
    public void CommonCutDeduplication_OverlapMiterAndChain_SavesMultipleSharedCuts()
    {
        // P1 right miter spans [470, 510], P2 nests with 40mm overlap starting at 470.2 -> shared!
        var p1Left = BuildSquareEndCut("P1-left", ContourKind.EndCutLeft, 10.0);
        var p1Right = BuildSquareEndCut("P1-right", ContourKind.EndCutRight, 510.0) with { MinXMm = 470.0, MaxXMm = 510.0 };
        var p1 = new ExtractedPartContours("P1", "p1.step", "RectangularTube", 10.0, 500.0, 40, 40, 2, false, 0, 0, null, false,
            ImmutableArray.Create(p1Left, p1Right), ImmutableArray<string>.Empty);

        var p2Left = BuildSquareEndCut("P2-left", ContourKind.EndCutLeft, 470.2) with { MinXMm = 470.2, MaxXMm = 510.2 };
        var p2Right = BuildSquareEndCut("P2-right", ContourKind.EndCutRight, 970.2);
        var p2 = new ExtractedPartContours("P2", "p2.step", "RectangularTube", 470.2, 500.0, 40, 40, 2, false, 0, 40.0, "P1", false,
            ImmutableArray.Create(p2Left, p2Right), ImmutableArray<string>.Empty);

        var p3 = BuildSquarePart("P3", startMm: 970.4, lengthMm: 400.0, commonCutPartnerId: "P2");

        var input = new StockContourInput(1, "JOB-CHAIN", 6000.0, 10.0, 0.0, 0.2, 120.0, false, null,
            ImmutableArray.Create(p3, p1, p2)); // Deliberately unsorted input order!

        var result = LaserToolpathPipeline.Generate(input);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.Equal(2, result.Toolpath!.Statistics.CommonCutSavedCount);
        Assert.DoesNotContain(result.Toolpath.OrderedContours, c => c.ContourId == "P2-left");
        Assert.DoesNotContain(result.Toolpath.OrderedContours, c => c.ContourId == "P3-left");
    }

    // ── 2. Head-Trim & Tail-Piece Tests ───────────────────────────────────────────────────────────

    [Fact]
    public void HeadTrim_GeneratesFirstCutoffPassAtStartGapPlusHeadTrim()
    {
        var partA = BuildSquarePart("P1", startMm: 20.0, lengthMm: 400.0);
        var input = new StockContourInput(
            StockIndex: 1,
            JobId: "JOB-HT",
            StockLengthMm: 6000.0,
            StartGapMm: 5.0,
            HeadTrimMm: 10.0,
            KerfMm: 0.2,
            RightClampDeadzoneMm: 120.0,
            AllowClampTailRecovery: false,
            FrameConvention: null,
            Parts: ImmutableArray.Create(partA));

        var result = LaserToolpathPipeline.Generate(input);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        var first = result.Toolpath!.OrderedContours[0];
        Assert.Equal(1, first.SequenceOrder);
        Assert.Equal(CommonCutDeduplicator.HeadTrimPartInstanceId, first.PartInstanceId);
        Assert.Equal(ContourKind.Cutoff, first.Kind);
        Assert.True(first.IsClosed);

        // All cut moves of head trim lie on X = StartGapMm + HeadTrimMm = 15.0 mm.
        var cutMoves = first.Moves.Where(m => m.Kind == ToolpathMoveKind.Cut).ToList();
        Assert.NotEmpty(cutMoves);
        Assert.All(cutMoves, m => Assert.Equal(15.0, m.Target.WorldXMm, precision: 3));
    }

    [Theory]
    [InlineData("RoundPipe", true)]
    [InlineData("RectangularTube", true)]
    [InlineData("Channel", false)]
    [InlineData("Angle", false)]
    [InlineData("IBeam", false)]
    public void HeadTrim_SynthesizesValidContourAcrossAllProfileFamilies(string family, bool expectClosed)
    {
        var part = BuildSquarePart("P1", startMm: 25.0, lengthMm: 300.0) with { ProfileFamily = family };
        var input = new StockContourInput(1, "JOB-FAM", 6000.0, 5.0, 15.0, 0.2, 120.0, false, null,
            ImmutableArray.Create(part));

        var result = LaserToolpathPipeline.Generate(input);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        var trim = result.Toolpath!.OrderedContours[0];
        Assert.Equal(CommonCutDeduplicator.HeadTrimPartInstanceId, trim.PartInstanceId);
        Assert.Equal(expectClosed, trim.IsClosed);
        Assert.True(trim.CutLengthMm > 10.0);
    }

    [Fact]
    public void TailPiece_SkipsRearCutoffAtStockEndAndPreservesInnerFeaturesAndLeftEndCut()
    {
        var hole = BuildCircularHoleOnWall("tail-hole", centerX: 5650.0, diameterMm: 14.0, Vec3D.UnitZ);
        var tailPart = BuildSquarePart(
            "P-TAIL",
            startMm: 5500.0,
            lengthMm: 500.0, // Ends right at StockLengthMm = 6000.0 (inside 120mm right clamp deadzone)
            extraContours: [hole],
            isTailPiece: true);

        var input = new StockContourInput(
            StockIndex: 1,
            JobId: "JOB-TAIL",
            StockLengthMm: 6000.0,
            StartGapMm: 0.0,
            HeadTrimMm: 0.0,
            KerfMm: 0.2,
            RightClampDeadzoneMm: 120.0,
            AllowClampTailRecovery: true,
            FrameConvention: null,
            Parts: ImmutableArray.Create(tailPart));

        var result = LaserToolpathPipeline.Generate(input);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        var contours = result.Toolpath!.OrderedContours;
        Assert.Equal(2, contours.Length);
        Assert.Equal("tail-hole", contours[0].ContourId);
        Assert.Equal("P-TAIL-left", contours[1].ContourId);
        Assert.DoesNotContain(contours, c => c.Kind == ContourKind.EndCutRight);
    }

    // ── 3. Sequencing Tests ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void Sequencing_OrdersHeadTrimThenPart1InnerBeforeOuterThenPart2InnerBeforeOuter()
    {
        var p1HoleFar = BuildCircularHoleOnWall("P1-hole-far", centerX: 400.0, diameterMm: 12.0, Vec3D.UnitY); // C=90°
        var p1HoleNear = BuildCircularHoleOnWall("P1-hole-near", centerX: 120.0, diameterMm: 12.0, Vec3D.UnitZ); // C=0°
        var p1 = BuildSquarePart("P1", startMm: 50.0, lengthMm: 450.0, extraContours: [p1HoleFar, p1HoleNear]);

        var p2Hole = BuildCircularHoleOnWall("P2-hole", centerX: 700.0, diameterMm: 16.0, Vec3D.UnitZ);
        var p2 = BuildSquarePart("P2", startMm: 550.0, lengthMm: 400.0, extraContours: [p2Hole]);

        // Supply parts in reverse order to verify head-to-tail sorting.
        var input = new StockContourInput(1, "JOB-SEQ", 6000.0, 5.0, 10.0, 0.2, 120.0, false, null,
            ImmutableArray.Create(p2, p1));

        var result = LaserToolpathPipeline.Generate(input);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        var ids = result.Toolpath!.OrderedContours.Select(c => c.ContourId).ToArray();
        Assert.Equal(
            [
                CommonCutDeduplicator.HeadTrimContourId,
                "P1-hole-near",
                "P1-hole-far",
                "P1-left",
                "P1-right",
                "P2-hole",
                "P2-left",
                "P2-right",
            ],
            ids);

        // Monotonic 1-based SequenceOrder.
        Assert.Equal(Enumerable.Range(1, ids.Length), result.Toolpath.OrderedContours.Select(c => c.SequenceOrder));
    }

    [Fact]
    public void Sequencing_NearestNeighborInnerOrderingReducesTravelOverArbitraryOrder()
    {
        // Place 3 holes out of order on top face: X=450, X=100, X=250.
        var h450 = BuildCircularHoleOnWall("H450", centerX: 450.0, diameterMm: 12.0, Vec3D.UnitZ);
        var h100 = BuildCircularHoleOnWall("H100", centerX: 100.0, diameterMm: 12.0, Vec3D.UnitZ);
        var h250 = BuildCircularHoleOnWall("H250", centerX: 250.0, diameterMm: 12.0, Vec3D.UnitZ);

        var part = BuildSquarePart("P1", startMm: 20.0, lengthMm: 500.0, extraContours: [h450, h100, h250]);
        var input = new StockContourInput(1, "JOB-NN", 6000.0, 0.0, 0.0, 0.2, 0.0, false, null,
            ImmutableArray.Create(part));

        var result = LaserToolpathPipeline.Generate(input);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        var innerOrder = result.Toolpath!.OrderedContours
            .Where(c => c.Kind == ContourKind.InnerHole)
            .Select(c => c.ContourId)
            .ToArray();

        // Starting from (X=0, C=0), nearest-neighbor must pick H100 -> H250 -> H450 (not H450 -> H100 -> H250).
        Assert.Equal(["H100", "H250", "H450"], innerOrder);
    }

    // ── 4. Lead-In / Lead-Out / Overcut Tests ─────────────────────────────────────────────────────

    [Fact]
    public void LeadIn_InnerHole_PiercesStrictlyInsideSlugTowardCentroid()
    {
        var hole = BuildCircularHoleOnWall("H1", centerX: 200.0, diameterMm: 20.0, Vec3D.UnitZ, wallOffsetMm: 20.0);
        var part = BuildSquarePart("P1", startMm: 50.0, lengthMm: 400.0, extraContours: [hole]);
        var input = new StockContourInput(1, "JOB-LEAD", 6000.0, 0.0, 0.0, 0.2, 0.0, false, null,
            ImmutableArray.Create(part));

        var options = LaserExportOptions.Default with { LeadInLengthMm = 3.0, LeadOutLengthMm = 1.5, OvercutLengthMm = 2.0 };
        var result = LaserToolpathPipeline.Generate(input, options);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        var solvedHole = Assert.Single(result.Toolpath!.OrderedContours, c => c.ContourId == "H1");

        Vec3D holeCenter = new(200.0, 0.0, 20.0);
        Vec3D pierceWorld = new(solvedHole.PiercePoint.WorldXMm, solvedHole.PiercePoint.WorldYMm, solvedHole.PiercePoint.WorldZMm);
        double distFromCenter = pierceWorld.DistanceTo(holeCenter);

        // Hole radius is 10mm (24-gon chord tilts forwardTangent 7.5° inward), lead-in is 3mm
        // at default LeadInAngleDeg=45° -> distance = sqrt(10^2 + 3^2 - 2*10*3*sin(37.5°)) = 8.513 mm (strictly inside!).
        Assert.InRange(distFromCenter, 7.8, 8.7);
        Assert.Equal(20.0, pierceWorld.Z, precision: 3); // Tangent to top wall Z = 20

        // At LeadInAngleDeg=90°, perpendicular entry pierces straight toward centroid at R - L = 7.0 mm.
        var res90 = LaserToolpathPipeline.Generate(input, options with { LeadInAngleDeg = 90.0 });
        Assert.True(res90.IsSuccess, string.Join("; ", res90.Errors));
        var hole90 = Assert.Single(res90.Toolpath!.OrderedContours, c => c.ContourId == "H1");
        Vec3D pierce90 = new(hole90.PiercePoint.WorldXMm, hole90.PiercePoint.WorldYMm, hole90.PiercePoint.WorldZMm);
        Assert.InRange(pierce90.DistanceTo(holeCenter), 6.5, 7.5);

        Assert.Contains(solvedHole.Moves, m => m.Kind == ToolpathMoveKind.LeadIn && m.LaserOn);
        Assert.Contains(solvedHole.Moves, m => m.Kind == ToolpathMoveKind.Overcut && m.LaserOn);
        Assert.Contains(solvedHole.Moves, m => m.Kind == ToolpathMoveKind.LeadOut && m.LaserOn);
    }

    [Fact]
    public void LeadIn_SmallInnerHole_ClampsSafelyWithWarningAndNeverCrossesOppositeWall()
    {
        // Ø3.0 mm tiny hole with requested 2.5 mm lead-in -> must clamp to 0.45 * 3.0 = 1.35 mm!
        var smallHole = BuildCircularHoleOnWall("H-TINY", centerX: 200.0, diameterMm: 3.0, Vec3D.UnitZ, wallOffsetMm: 20.0);
        var part = BuildSquarePart("P1", startMm: 50.0, lengthMm: 400.0, extraContours: [smallHole]);
        var input = new StockContourInput(1, "JOB-CLAMP", 6000.0, 0.0, 0.0, 0.2, 0.0, false, null,
            ImmutableArray.Create(part));

        var options = LaserExportOptions.Default with { LeadInLengthMm = 2.5 };
        var result = LaserToolpathPipeline.Generate(input, options);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.Contains(result.Warnings, w => w.Contains("clamped", StringComparison.OrdinalIgnoreCase) && w.Contains("H-TINY", StringComparison.Ordinal));

        var solvedHole = Assert.Single(result.Toolpath!.OrderedContours, c => c.ContourId == "H-TINY");
        Vec3D holeCenter = new(200.0, 0.0, 20.0);
        Vec3D pierceWorld = new(solvedHole.PiercePoint.WorldXMm, solvedHole.PiercePoint.WorldYMm, solvedHole.PiercePoint.WorldZMm);
        double distFromCenter = pierceWorld.DistanceTo(holeCenter);

        // Radius = 1.5 mm, clamped lead-in = 1.35 mm -> pierce is ~0.15 mm from center, strictly inside!
        Assert.True(distFromCenter < 1.5, $"Pierce fell outside Ø3mm hole (dist={distFromCenter:F3}mm)");
    }

    [Fact]
    public void LeadIn_OuterEndCuts_ApproachFromScrapSideAndArcLeadProducesSmoothSegments()
    {
        var hole = BuildCircularHoleOnWall("H-ARC", centerX: 250.0, diameterMm: 20.0, Vec3D.UnitZ, wallOffsetMm: 20.0);
        var part = BuildSquarePart("P1", startMm: 50.0, lengthMm: 400.0, extraContours: [hole]);
        var input = new StockContourInput(1, "JOB-ARC", 6000.0, 0.0, 0.0, 0.2, 0.0, false, null,
            ImmutableArray.Create(part));

        var options = LaserExportOptions.Default with { LeadInLengthMm = 2.5, LeadInShape = LeadShape.Arc };
        var result = LaserToolpathPipeline.Generate(input, options);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));

        var leftCut = Assert.Single(result.Toolpath!.OrderedContours, c => c.Kind == ContourKind.EndCutLeft);
        var rightCut = Assert.Single(result.Toolpath.OrderedContours, c => c.Kind == ContourKind.EndCutRight);
        var arcHole = Assert.Single(result.Toolpath.OrderedContours, c => c.ContourId == "H-ARC");

        // Left cut at X=50 approaches from -X (< 50); right cut at X=450 approaches from +X (> 450).
        Assert.True(leftCut.PiercePoint.WorldXMm < 50.0, $"Expected left cut pierce < 50, got {leftCut.PiercePoint.WorldXMm}");
        Assert.True(rightCut.PiercePoint.WorldXMm > 450.0, $"Expected right cut pierce > 450, got {rightCut.PiercePoint.WorldXMm}");

        // Arc lead-in emits multiple polyline segments (> 1 LeadIn move) and stays inside the hole.
        int arcLeadMoves = arcHole.Moves.Count(m => m.Kind == ToolpathMoveKind.LeadIn);
        Assert.True(arcLeadMoves >= 4, $"Expected smooth multi-segment arc lead-in, got {arcLeadMoves} moves");
        Vec3D pierceWorld = new(arcHole.PiercePoint.WorldXMm, arcHole.PiercePoint.WorldYMm, arcHole.PiercePoint.WorldZMm);
        Assert.True(pierceWorld.DistanceTo(new Vec3D(250.0, 0.0, 20.0)) < 10.0);
    }

    // ── 5. Kinematics Tests (4-Axis, 5-Axis, Unwrapping, Frames) ──────────────────────────────────

    [Fact]
    public void Kinematics_RoundPipeFullWrap_UnwrapsContinuouslyAcrossPlusMinus180Boundary()
    {
        // Start near +170° so the loop crosses the ±180° atan2 branch cut right away!
        var leftCut = BuildRoundPipeEndCut("pipe-left", ContourKind.EndCutLeft, 20.0, radius: 16.0, segments: 36, startAngleDeg: 170.0);
        var rightCut = BuildRoundPipeEndCut("pipe-right", ContourKind.EndCutRight, 520.0, radius: 16.0, segments: 36, startAngleDeg: 170.0);

        var pipePart = new ExtractedPartContours(
            "PIPE-1", "pipe.step", "RoundPipe", 20.0, 500.0, 32.0, 32.0, 2.0, false, 0, 0, null, false,
            ImmutableArray.Create(leftCut, rightCut), ImmutableArray<string>.Empty);

        var input = new StockContourInput(1, "JOB-PIPE", 6000.0, 0.0, 0.0, 0.2, 0.0, false, null,
            ImmutableArray.Create(pipePart));

        var options = LaserExportOptions.Default with { CutHeightMm = 1.0, LeadInLengthMm = 0.0, LeadOutLengthMm = 0.0 };
        var result = LaserToolpathPipeline.Generate(input, options);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        var contour = result.Toolpath!.OrderedContours[0];

        // Every cutting move stays centered over pipe TDC (Y ≈ 0, Z ≈ R + CutHeight = 17.0) with no >180° jump.
        for (int i = 1; i < contour.Moves.Length; i++)
        {
            double deltaRot = Math.Abs(contour.Moves[i].Target.RotaryDeg - contour.Moves[i - 1].Target.RotaryDeg);
            Assert.True(deltaRot <= 15.0, $"Unexpected rotary jump {deltaRot:F2} deg at move #{i}");
            Assert.Equal(0.0, contour.Moves[i].Target.YMm, precision: 3);
            Assert.Equal(17.0, contour.Moves[i].Target.ZMm, precision: 3);
            Assert.Equal(0.0, contour.Moves[i].Target.BevelDeg, precision: 6);
        }

        // Physical circumference cut length ≈ 2 * pi * 16 = 100.53 mm (within polygon chord tolerance).
        double expectedCirc = 2.0 * Math.PI * 16.0;
        Assert.InRange(contour.CutLengthMm, expectedCirc * 0.99, expectedCirc * 1.01);
    }

    [Fact]
    public void Kinematics_SquareTubeFlatWalls_MapsExactMachineYAndZAndRotary()
    {
        // Four flat-wall test points with CutHeight = 1.0 on a 40x40 square tube.
        var cutN = new Vec3D(1, 0, 0);
        var wallPts = ImmutableArray.Create(
            Pt(100, 5, 20, 0, 0, 1, cutN, 0),    // Top (+Z):    C=0°,   Y=+5, Z=21
            Pt(100, 20, 5, 0, 1, 0, cutN, 0),    // Right (+Y):  C=90°,  Y=-5, Z=21
            Pt(100, 5, -20, 0, 0, -1, cutN, 0),  // Bottom (-Z): C=180°, Y=-5, Z=21
            Pt(100, -20, 5, 0, -1, 0, cutN, 0)); // Left (-Y):   C=270°, Y=+5, Z=21

        var openContour = new ExtractedContour("walls", ContourKind.EndCutRight, IsClosed: false, wallPts, 100, 100, 100, true);
        var part = new ExtractedPartContours("SQ-1", "sq.step", "RectangularTube", 0, 100, 40, 40, 2, false, 0, 0, null, false,
            ImmutableArray.Create(openContour), ImmutableArray<string>.Empty);
        var input = new StockContourInput(1, "JOB-SQ", 6000.0, 0, 0, 0, 0, false, null, ImmutableArray.Create(part));

        var options = LaserExportOptions.Default with { CutHeightMm = 1.0, LeadInLengthMm = 0.0, LeadOutLengthMm = 0.0 };
        var result = LaserToolpathPipeline.Generate(input, options);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        var moves = result.Toolpath!.OrderedContours[0].Moves;
        Assert.Equal(4, moves.Length);

        // Top wall
        Assert.Equal(0.0, moves[0].Target.RotaryDeg, precision: 3);
        Assert.Equal(5.0, moves[0].Target.YMm, precision: 3);
        Assert.Equal(21.0, moves[0].Target.ZMm, precision: 3);

        // Right wall
        Assert.Equal(90.0, moves[1].Target.RotaryDeg, precision: 3);
        Assert.Equal(-5.0, moves[1].Target.YMm, precision: 3);
        Assert.Equal(21.0, moves[1].Target.ZMm, precision: 3);

        // Bottom wall
        Assert.Equal(180.0, moves[2].Target.RotaryDeg, precision: 3);
        Assert.Equal(-5.0, moves[2].Target.YMm, precision: 3);
        Assert.Equal(21.0, moves[2].Target.ZMm, precision: 3);

        // Left wall (unwrapped continuously to +270°)
        Assert.Equal(270.0, moves[3].Target.RotaryDeg, precision: 3);
        Assert.Equal(5.0, moves[3].Target.YMm, precision: 3);
        Assert.Equal(21.0, moves[3].Target.ZMm, precision: 3);
    }

    [Fact]
    public void Kinematics_FiveAxisEmitsSignedBevel_AndFourAxisFlattensWithAdvisoryWarning()
    {
        // Build a 30° miter end cut where CutFaceNormal implies 30° bevel (testing CutFaceNormal derivation too!).
        double rad30 = 30.0 * Math.PI / 180.0;
        var miterCutFaceNormal = new Vec3D(Math.Cos(rad30), 0.0, Math.Sin(rad30));
        var pts = ImmutableArray.Create(
            // BevelAngleDeg left at 0.0 so TubeKinematicsSolver derives +30° from CutFaceNormal · SurfaceNormal!
            Pt(300, 0, 20, 0, 0, 1, miterCutFaceNormal, 0.0),
            Pt(300, 20, 0, 0, 1, 0, miterCutFaceNormal, 0.0),
            Pt(300, 0, -20, 0, 0, -1, miterCutFaceNormal, 0.0),
            Pt(300, -20, 0, 0, -1, 0, miterCutFaceNormal, 0.0));

        var miter = new ExtractedContour("miter-right", ContourKind.EndCutRight, true, pts, 300, 300, 120, true);
        var part = new ExtractedPartContours("M1", "m1.step", "RectangularTube", 50, 250, 40, 40, 2, false, 0, 0, null, false,
            ImmutableArray.Create(miter), ImmutableArray<string>.Empty);
        var input = new StockContourInput(1, "JOB-BEVEL", 6000.0, 0, 0, 0, 0, false, null, ImmutableArray.Create(part));

        // 5-axis mode: emits ±30° bevel on top/bottom walls and 0° on side walls.
        var fiveAxisOpts = LaserExportOptions.Default with
        {
            Kinematics = LaserKinematicsMode.FiveAxisBevel,
            MaxBevelAngleDeg = 45.0,
            LeadInLengthMm = 0.0,
            LeadOutLengthMm = 0.0,
        };
        var fiveRes = LaserToolpathPipeline.Generate(input, fiveAxisOpts);
        Assert.True(fiveRes.IsSuccess, string.Join("; ", fiveRes.Errors));
        var fiveMoves = fiveRes.Toolpath!.OrderedContours[0].Moves;
        Assert.Contains(fiveMoves, m => Math.Abs(m.Target.BevelDeg - 30.0) < 0.01);
        Assert.Contains(fiveMoves, m => Math.Abs(m.Target.BevelDeg + 30.0) < 0.01);
        Assert.Equal(30.0, fiveRes.Toolpath.Statistics.MaxBevelAngleDeg, precision: 2);

        // 4-axis mode: flattens every BevelDeg to 0.0 and emits advisory warning!
        var fourAxisOpts = LaserExportOptions.Default with
        {
            Kinematics = LaserKinematicsMode.FourAxis,
            LeadInLengthMm = 0.0,
            LeadOutLengthMm = 0.0,
        };
        var fourRes = LaserToolpathPipeline.Generate(input, fourAxisOpts);
        Assert.True(fourRes.IsSuccess, string.Join("; ", fourRes.Errors));
        Assert.All(fourRes.Toolpath!.OrderedContours[0].Moves, m => Assert.Equal(0.0, m.Target.BevelDeg));
        Assert.Contains(fourRes.Warnings, w => w.Contains("4-axis", StringComparison.OrdinalIgnoreCase) && w.Contains("bevel", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Kinematics_FrameConventions_ShiftPlusXEndAndWarnOnPlusZStart()
    {
        var part = BuildSquarePart("P1", startMm: 100.0, lengthMm: 400.0);

        var endFrameInput = new StockContourInput(1, "JOB-FRAME", 6000.0, 0, 0, 0, 0, false, "plus-x-end",
            ImmutableArray.Create(part));
        var endRes = LaserToolpathPipeline.Generate(endFrameInput, LaserExportOptions.Default with { LeadInLengthMm = 0, LeadOutLengthMm = 0 });
        Assert.True(endRes.IsSuccess, string.Join("; ", endRes.Errors));
        var leftCut = Assert.Single(endRes.Toolpath!.OrderedContours, c => c.Kind == ContourKind.EndCutLeft);
        Assert.Equal(100.0 - 6000.0, leftCut.PiercePoint.XMm, precision: 3);
        Assert.Equal(100.0, leftCut.PiercePoint.WorldXMm, precision: 3);

        var zFrameInput = new StockContourInput(1, "JOB-FRAME-Z", 6000.0, 0, 0, 0, 0, false, "plus-z-start",
            ImmutableArray.Create(part));
        var zRes = LaserToolpathPipeline.Generate(zFrameInput, LaserExportOptions.Default with { LeadInLengthMm = 0, LeadOutLengthMm = 0 });
        Assert.True(zRes.IsSuccess, string.Join("; ", zRes.Errors));
        Assert.Contains(zRes.Warnings, w => w.Contains("plus-z-start", StringComparison.OrdinalIgnoreCase));
        var zLeft = Assert.Single(zRes.Toolpath!.OrderedContours, c => c.Kind == ContourKind.EndCutLeft);
        Assert.Equal(100.0, zLeft.PiercePoint.XMm, precision: 3);
    }

    // ── 6. Pre-Export Validator Fail-Closed Tests ─────────────────────────────────────────────────

    [Fact]
    public void Validator_RejectsNaNInContourPoint()
    {
        var badContour = new ExtractedContour(
            "bad-nan",
            ContourKind.EndCutLeft,
            true,
            ImmutableArray.Create(
                Pt(100, 0, 20, 0, 0, 1, Vec3D.UnitX, 0),
                Pt(double.NaN, 20, 0, 0, 1, 0, Vec3D.UnitX, 0)),
            100, 100, 50, true);

        var part = new ExtractedPartContours("P1", "p1.step", "RectangularTube", 100, 200, 40, 40, 2, false, 0, 0, null, false,
            ImmutableArray.Create(badContour), ImmutableArray<string>.Empty);
        var input = new StockContourInput(1, "JOB-NAN", 6000.0, 0, 0, 0, 0, false, null, ImmutableArray.Create(part));

        var result = LaserToolpathPipeline.Generate(input);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Toolpath);
        Assert.Contains(result.Errors, e => e.Contains("non-finite", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validator_RejectsEmptyContours()
    {
        var input = new StockContourInput(1, "JOB-EMPTY", 6000.0, 0, 0, 0, 0, false, null,
            ImmutableArray<ExtractedPartContours>.Empty);

        var result = LaserToolpathPipeline.Generate(input);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Toolpath);
        Assert.Contains(result.Errors, e => e.Contains("no contours", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validator_RejectsRightClampDeadzonePenetration()
    {
        // Stock 6000 mm, deadzone 120 mm -> safe limit 5880 mm. Non-tail part ends at 5950 mm -> must FAIL!
        var part = BuildSquarePart("P-DEADZONE", startMm: 5450.0, lengthMm: 500.0, isTailPiece: false);
        var input = new StockContourInput(1, "JOB-DZ", 6000.0, 0, 0, 0, RightClampDeadzoneMm: 120.0, false, null,
            ImmutableArray.Create(part));

        var result = LaserToolpathPipeline.Generate(input);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Toolpath);
        Assert.Contains(result.Errors, e => e.Contains("deadzone", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validator_RejectsFiveAxisBevelExceedingMaxBevelAngle()
    {
        var part = BuildSquarePart("P-BEVEL", startMm: 50.0, lengthMm: 300.0, rightMiterBevelDeg: 52.0);
        var input = new StockContourInput(1, "JOB-BMAX", 6000.0, 0, 0, 0, 0, false, null,
            ImmutableArray.Create(part));

        var options = LaserExportOptions.Default with
        {
            Kinematics = LaserKinematicsMode.FiveAxisBevel,
            MaxBevelAngleDeg = 45.0,
        };
        var result = LaserToolpathPipeline.Generate(input, options);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Toolpath);
        Assert.Contains(result.Errors, e => e.Contains("bevel", StringComparison.OrdinalIgnoreCase) && e.Contains("MaxBevelAngleDeg", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_RejectsInvalidExportOptionsFailClosed()
    {
        var part = BuildSquarePart("P1", startMm: 50.0, lengthMm: 300.0);
        var input = new StockContourInput(1, "JOB-BADOPT", 6000.0, 0, 0, 0, 0, false, null,
            ImmutableArray.Create(part));

        var badOptions = LaserExportOptions.Default with
        {
            FeedRateMmPerMin = -100.0,
            MaxBevelAngleDeg = 95.0,
            LeadInLengthMm = double.PositiveInfinity,
        };

        var result = LaserToolpathPipeline.Generate(input, badOptions);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Toolpath);
        Assert.True(result.Errors.Length >= 3);
    }

    [Fact]
    public void Validator_StandaloneChecksCatchRotaryJumpAndBrokenLaserState()
    {
        var p0 = new MachinePoint(100, 0, 21, 0.0, 0.0, 100, 0, 20, 0, 0, 1);
        var pJump = new MachinePoint(100, 0, 21, 210.0, 0.0, 100, 0, 20, 0, 0, 1); // 210° jump > 180.05°!

        var badContour = new ToolpathContour(
            SequenceOrder: 1,
            ContourId: "bad-rot",
            PartInstanceId: "P1",
            Kind: ContourKind.EndCutLeft,
            IsClosed: false,
            IsSharedCommonCut: false,
            CommonCutPartnerId: null,
            PiercePoint: p0,
            Moves: ImmutableArray.Create(
                new ToolpathMove(ToolpathMoveKind.Rapid, p0, 15000, LaserOn: true, 0),   // Violation: Rapid with LaserOn=true
                new ToolpathMove(ToolpathMoveKind.Cut, pJump, 3000, LaserOn: true, 10)), // Violation: 210° rotary jump
            CutLengthMm: 10.0,
            MaxBevelAngleDeg: 0.0,
            PierceDelayMs: 200);

        var badToolpath = new StockToolpath(
            StockToolpath.CurrentSchemaVersion,
            1, "JOB-VAL", 6000.0, "RectangularTube", 40, 40, 0.2, 0, 0, "plus-x-start",
            LaserExportOptions.Default,
            ImmutableArray<PartToolpath>.Empty,
            ImmutableArray.Create(badContour),
            new ToolpathStatistics(1, 1, 10, 0, 1, 0, 0),
            ImmutableArray<string>.Empty);

        var validation = BeforeExportValidator.Validate(badToolpath);

        Assert.False(validation.IsValid);
        Assert.Contains(validation.Errors, e => e.Contains("LaserOn=false", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(validation.Errors, e => e.Contains("rotary discontinuity", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CommonCutDeduplication_SeparatedPartnersBeyondTolerance_DoNotFalseDeduplicate()
    {
        var partA = BuildSquarePart("P1", startMm: 10.0, lengthMm: 500.0);
        // 50 mm gap despite CommonCutPartnerId="P1" -> must NOT drop P2-left!
        var partB = BuildSquarePart("P2", startMm: 560.0, lengthMm: 400.0, commonCutPartnerId: "P1");

        var input = new StockContourInput(1, "JOB-GAP", 6000.0, 10.0, 0.0, 0.2, 120.0, false, null,
            ImmutableArray.Create(partA, partB));

        var result = LaserToolpathPipeline.Generate(input);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.Equal(0, result.Toolpath!.Statistics.CommonCutSavedCount);
        Assert.Equal(4, result.Toolpath.OrderedContours.Length);
        Assert.Contains(result.Toolpath.OrderedContours, c => c.ContourId == "P2-left");
    }

    [Fact]
    public void Sequencing_RotaryWeightedNearestNeighborAndSmoothMidpointStartSelection()
    {
        // Head starts at (X=0, C=0°).
        // Hole on bottom face (-Z, C=180°) at X=110 -> cost = 110 + 0.5*180 = 200.
        // Hole on top face (+Z, C=0°) at X=140 -> cost = 140 + 0 = 140 -> must be cut FIRST!
        var holeBottom = BuildCircularHoleOnWall("H-BOT", centerX: 110.0, diameterMm: 12.0, -Vec3D.UnitZ);
        var holeTop = BuildCircularHoleOnWall("H-TOP", centerX: 140.0, diameterMm: 12.0, Vec3D.UnitZ);

        // Also test duplicate closing vertex stripping + smooth midpoint preference on closed end cut.
        var endCut = BuildSquareEndCut("P1-left", ContourKind.EndCutLeft, 100.0);
        var duplicatedClosingPts = endCut.Points.Add(endCut.Points[0]); // Explicit duplicate closing vertex
        var dupEndCut = endCut with { Points = duplicatedClosingPts };

        var part = new ExtractedPartContours("P1", "p1.step", "RectangularTube", 100.0, 400.0, 40, 40, 2, false, 0, 0, null, false,
            ImmutableArray.Create(holeBottom, holeTop, dupEndCut), ImmutableArray<string>.Empty);
        var input = new StockContourInput(1, "JOB-ROT-SEQ", 6000.0, 0, 0, 0, 0, false, null, ImmutableArray.Create(part));

        var result = LaserToolpathPipeline.Generate(input, LaserExportOptions.Default with { LeadInLengthMm = 0, LeadOutLengthMm = 0 });

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        var ids = result.Toolpath!.OrderedContours.Select(c => c.ContourId).ToArray();
        Assert.Equal(["H-TOP", "H-BOT", "P1-left"], ids);

        // After H-BOT (C=180°), P1-left should start on smooth bottom wall midpoint (Y=0, Z=-20), NOT a corner!
        var solvedEndCut = result.Toolpath.OrderedContours[2];
        Assert.Equal(0.0, solvedEndCut.PiercePoint.WorldYMm, precision: 3);
        Assert.Equal(-20.0, solvedEndCut.PiercePoint.WorldZMm, precision: 3);
    }

    [Fact]
    public void LeadIn_ThinSlotAndZeroStartOuterCut_ClampSafelyAndPassValidation()
    {
        // Thin 4 mm x 40 mm slot on top face (Z=+20) with 2.5 mm requested lead-in -> clamps to 0.45 * 4 = 1.8 mm.
        var slotPts = ImmutableArray.Create(
            Pt(100, -2, 20, 0, 0, 1, new Vec3D(0, -1, 0), 0),
            Pt(120, -2, 20, 0, 0, 1, new Vec3D(0, -1, 0), 0),
            Pt(140, -2, 20, 0, 0, 1, new Vec3D(0, -1, 0), 0),
            Pt(140, 2, 20, 0, 0, 1, new Vec3D(0, 1, 0), 0),
            Pt(120, 2, 20, 0, 0, 1, new Vec3D(0, 1, 0), 0),
            Pt(100, 2, 20, 0, 0, 1, new Vec3D(0, 1, 0), 0));
        var slot = new ExtractedContour("SLOT-1", ContourKind.InnerSlot, true, slotPts, 100, 140, 88, false);

        // Part starts right at StartMm = 0.0 with LeadIn = 2.5 mm -> outer -X lead-in must clamp safely >= -1.5!
        var part = BuildSquarePart("P-ZERO", startMm: 0.0, lengthMm: 300.0, extraContours: [slot]);
        var input = new StockContourInput(1, "JOB-SLOT", 6000.0, 0, 0, 0, 0, false, null, ImmutableArray.Create(part));

        var opts = LaserExportOptions.Default with { LeadInLengthMm = 2.5 };
        var result = LaserToolpathPipeline.Generate(input, opts);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        var solvedSlot = Assert.Single(result.Toolpath!.OrderedContours, c => c.ContourId == "SLOT-1");
        Assert.InRange(solvedSlot.PiercePoint.WorldYMm, -1.9, 1.9);

        var solvedLeft = Assert.Single(result.Toolpath.OrderedContours, c => c.Kind == ContourKind.EndCutLeft);
        Assert.True(solvedLeft.PiercePoint.WorldXMm < 0.0, "Outer left cut must still approach from -X scrap side");
        Assert.True(solvedLeft.PiercePoint.WorldXMm >= -1.5, "Outer left cut pierce must stay inside stock X tolerance");
    }

    [Fact]
    public void Kinematics_DegenerateRadialNormal_PreservesPreviousRotaryAngleCleanly()
    {
        var pts = ImmutableArray.Create(
            Pt(100, 20, 0, 0, 1, 0, Vec3D.UnitX, 0),   // Normal +Y -> C = 90°
            Pt(110, 20, 0, 1, 0, 0, Vec3D.UnitX, 0),   // Degenerate radial normal (ny=0, nz=0) -> must keep C = 90°!
            Pt(120, 20, 0, 0, 1, 0, Vec3D.UnitX, 0));

        var open = new ExtractedContour("degen", ContourKind.InnerCutout, false, pts, 100, 120, 20, false);
        var part = new ExtractedPartContours("P1", "p1.step", "RectangularTube", 50, 200, 40, 40, 2, false, 0, 0, null, false,
            ImmutableArray.Create(open), ImmutableArray<string>.Empty);
        var input = new StockContourInput(1, "JOB-DEGEN", 6000.0, 0, 0, 0, 0, false, null, ImmutableArray.Create(part));

        var result = LaserToolpathPipeline.Generate(input, LaserExportOptions.Default with { LeadInLengthMm = 0, LeadOutLengthMm = 0 });

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        var moves = result.Toolpath!.OrderedContours[0].Moves;
        Assert.All(moves, m => Assert.Equal(90.0, m.Target.RotaryDeg, precision: 3));
    }

    // ── 7. Adversarial Regression Tests (Bevel Sign, Common-Cut Normals, Gouge Prevention, Ordering) ─

    [Fact]
    public void Kinematics_FiveAxisBevelSign_MatchesParallelAndDistinguishesOpposingTrapezoidMiters()
    {
        double s = Math.Sqrt(0.5);
        // Trapezoid rail (top +Z longer than bottom -Z):
        // Left plane: x + z = 120 -> outward solid normal (-s, 0, -s). Top (+Z) B must be -45°.
        // Right plane: x - z = 480 -> outward solid normal (+s, 0, -s). Top (+Z) B must be +45°.
        var trapLeftCutN = new Vec3D(-s, 0, -s);
        var trapRightCutN = new Vec3D(s, 0, -s);

        var trapLeft = new ExtractedContour("trap-L", ContourKind.EndCutLeft, false,
            ImmutableArray.Create(
                Pt(100, 0, 20, 0, 0, 1, trapLeftCutN, 0.0),
                Pt(140, 0, -20, 0, 0, -1, trapLeftCutN, 0.0)),
            100, 140, 56.5, true);
        var trapRight = new ExtractedContour("trap-R", ContourKind.EndCutRight, false,
            ImmutableArray.Create(
                Pt(500, 0, 20, 0, 0, 1, trapRightCutN, 0.0),
                Pt(460, 0, -20, 0, 0, -1, trapRightCutN, 0.0)),
            460, 500, 56.5, true);

        var trapPart = new ExtractedPartContours("TRAP", "t.step", "RectangularTube", 100, 400, 40, 40, 2, false, 0, 0, null, false,
            ImmutableArray.Create(trapLeft, trapRight), ImmutableArray<string>.Empty);
        var fiveOpts = LaserExportOptions.Default with
        {
            Kinematics = LaserKinematicsMode.FiveAxisBevel,
            MaxBevelAngleDeg = 45.0,
            LeadInLengthMm = 0,
            LeadOutLengthMm = 0,
        };

        var trapRes = LaserToolpathPipeline.Generate(
            new StockContourInput(1, "JOB-TRAP", 6000, 0, 0, 0, 0, false, null, ImmutableArray.Create(trapPart)),
            fiveOpts);
        Assert.True(trapRes.IsSuccess, string.Join("; ", trapRes.Errors));
        var solvedTrapL = Assert.Single(trapRes.Toolpath!.OrderedContours, c => c.ContourId == "trap-L");
        var solvedTrapR = Assert.Single(trapRes.Toolpath.OrderedContours, c => c.ContourId == "trap-R");
        // Top (+Z) wall gets opposite B angles (-45° left vs +45° right) for opposing trapezoid ends.
        Assert.Equal(-45.0, solvedTrapL.Moves[0].Target.BevelDeg, precision: 2);
        Assert.Equal(+45.0, solvedTrapR.Moves[0].Target.BevelDeg, precision: 2);

        // Parallelogram rail (parallel left and right planes x - z = const):
        // Left outward normal (-s, 0, +s) and Right outward normal (+s, 0, -s) -> BOTH must emit +45° on top (+Z)!
        var paraLeftCutN = new Vec3D(-s, 0, +s);
        var paraLeft = new ExtractedContour("para-L", ContourKind.EndCutLeft, false,
            ImmutableArray.Create(
                Pt(140, 0, 20, 0, 0, 1, paraLeftCutN, 0.0),
                Pt(100, 0, -20, 0, 0, -1, paraLeftCutN, 0.0)),
            100, 140, 56.5, true);
        var paraPart = trapPart with { InstanceId = "PARA", Contours = ImmutableArray.Create(paraLeft, trapRight) };

        var paraRes = LaserToolpathPipeline.Generate(
            new StockContourInput(1, "JOB-PARA", 6000, 0, 0, 0, 0, false, null, ImmutableArray.Create(paraPart)),
            fiveOpts);
        Assert.True(paraRes.IsSuccess, string.Join("; ", paraRes.Errors));
        var solvedParaL = Assert.Single(paraRes.Toolpath!.OrderedContours, c => c.ContourId == "para-L");
        var solvedParaR = Assert.Single(paraRes.Toolpath.OrderedContours, c => c.ContourId == "trap-R");
        Assert.Equal(+45.0, solvedParaL.Moves[0].Target.BevelDeg, precision: 2);
        Assert.Equal(+45.0, solvedParaR.Moves[0].Target.BevelDeg, precision: 2);
    }

    [Fact]
    public void LeadIn_SharedCommonCutAndHeadTrimAndTightGap_NeverGougeFinishedParts()
    {
        // HeadTrim at X=15, P1 at [15.2, 515.2], P2 shared common cut at [515.4, 1015.4], P3 non-shared at [1016.4, 1516.4] (1.0 mm gap).
        var p1 = BuildSquarePart("P1", startMm: 15.2, lengthMm: 500.0);
        var p2 = BuildSquarePart("P2", startMm: 515.4, lengthMm: 500.0, commonCutPartnerId: "P1");
        var p3 = BuildSquarePart("P3", startMm: 1016.4, lengthMm: 500.0); // 1.0 mm inter-part gap

        var input = new StockContourInput(
            StockIndex: 1, JobId: "JOB-NOGOUGE", StockLengthMm: 6000.0,
            StartGapMm: 5.0, HeadTrimMm: 10.0, KerfMm: 0.2,
            RightClampDeadzoneMm: 120.0, AllowClampTailRecovery: false, FrameConvention: null,
            Parts: ImmutableArray.Create(p1, p2, p3));

        var opts = LaserExportOptions.Default with { LeadInLengthMm = 3.0, LeadOutLengthMm = 2.0 };
        var result = LaserToolpathPipeline.Generate(input, opts);
        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));

        // 1. HeadTrim at X=15.0 must approach from -X scrap side (< 15.0), NEVER into P1 (> 15.2)!
        var headTrim = Assert.Single(result.Toolpath!.OrderedContours, c => c.ContourId == CommonCutDeduplicator.HeadTrimContourId);
        Assert.True(headTrim.PiercePoint.WorldXMm < 15.0, $"HeadTrim pierced into +X (P1): X={headTrim.PiercePoint.WorldXMm:F3}");
        Assert.All(headTrim.Moves, m => Assert.True(m.Target.WorldXMm <= 15.0 + 1e-6, $"HeadTrim move gouged P1: X={m.Target.WorldXMm:F3}"));

        // 2. Shared common cut P1-right (X=515.2) must NOT pierce or lead-out into P2 (starts at 515.4)!
        var sharedCut = Assert.Single(result.Toolpath.OrderedContours, c => c.ContourId == "P1-right");
        Assert.True(sharedCut.IsSharedCommonCut);
        Assert.Equal(515.2, sharedCut.PiercePoint.WorldXMm, precision: 3);
        Assert.DoesNotContain(sharedCut.Moves, m => m.Kind is ToolpathMoveKind.LeadIn or ToolpathMoveKind.LeadOut);
        Assert.All(sharedCut.Moves, m => Assert.True(m.Target.WorldXMm <= 515.2 + 1e-6, $"Shared cut gouged P2: X={m.Target.WorldXMm:F3}"));

        // 3. Non-shared tight gap (P2 ends at 1015.4, P3 starts at 1016.4): lead-in/out must clamp inside [1015.4, 1016.4]!
        var p2Right = Assert.Single(result.Toolpath.OrderedContours, c => c.ContourId == "P2-right");
        Assert.All(p2Right.Moves, m => Assert.True(m.Target.WorldXMm <= 1016.4 + 1e-6, $"P2-right gouged P3: X={m.Target.WorldXMm:F3}"));
        var p3Left = Assert.Single(result.Toolpath.OrderedContours, c => c.ContourId == "P3-left");
        Assert.All(p3Left.Moves, m => Assert.True(m.Target.WorldXMm >= 1015.4 - 1e-6, $"P3-left gouged P2: X={m.Target.WorldXMm:F3}"));
    }

    [Fact]
    public void CommonCutDeduplication_RejectsCrossingOpposingMitersAndMatchesMultiContourOpenProfilesOneToOne()
    {
        double s = Math.Sqrt(0.5);
        // 1. Crossing X-shaped 45° miters (both occupy X in [460, 500], but normals are (+s,0,-s) vs (-s,0,-s), dot = 0):
        //    MUST NOT deduplicate!
        var p1RightCrossing = new ExtractedContour("P1-R", ContourKind.EndCutRight, true,
            ImmutableArray.Create(
                Pt(500, 0, 20, 0, 0, 1, new Vec3D(s, 0, -s), 45.0),
                Pt(480, 20, 0, 0, 1, 0, new Vec3D(s, 0, -s), 0.0),
                Pt(460, 0, -20, 0, 0, -1, new Vec3D(s, 0, -s), -45.0),
                Pt(480, -20, 0, 0, -1, 0, new Vec3D(s, 0, -s), 0.0)),
            460, 500, 160, true);
        var p2LeftCrossing = new ExtractedContour("P2-L", ContourKind.EndCutLeft, true,
            ImmutableArray.Create(
                Pt(460, 0, 20, 0, 0, 1, new Vec3D(-s, 0, -s), -45.0),
                Pt(480, 20, 0, 0, 1, 0, new Vec3D(-s, 0, -s), 0.0),
                Pt(500, 0, -20, 0, 0, -1, new Vec3D(-s, 0, -s), 45.0),
                Pt(480, -20, 0, 0, -1, 0, new Vec3D(-s, 0, -s), 0.0)),
            460, 500, 160, true);

        var p1Cross = new ExtractedPartContours("P1", "p1.step", "Square", 10, 490, 40, 40, 2, false, 0, 0, null, false,
            ImmutableArray.Create(BuildSquareEndCut("P1-L", ContourKind.EndCutLeft, 10), p1RightCrossing), ImmutableArray<string>.Empty);
        var p2Cross = new ExtractedPartContours("P2", "p2.step", "Square", 460, 490, 40, 40, 2, false, 0, 40, "P1", false,
            ImmutableArray.Create(p2LeftCrossing, BuildSquareEndCut("P2-R", ContourKind.EndCutRight, 950)), ImmutableArray<string>.Empty);

        var crossInput = new StockContourInput(1, "JOB-CROSS", 6000, 0, 0, 0.2, 0, false, null, ImmutableArray.Create(p1Cross, p2Cross));
        var crossDedup = CommonCutDeduplicator.Deduplicate(crossInput);
        Assert.Equal(0, crossDedup.CommonCutSavedCount);
        Assert.Contains(crossDedup.Parts.SelectMany(p => p.Contours), c => c.Contour.ContourId == "P2-L");
        Assert.Contains(crossDedup.Warnings, w => w.Contains("incompatible", StringComparison.OrdinalIgnoreCase));

        // Fail-closed NEIGHBOUR-GOUGE gate must also reject the physically intersecting 40 mm crossing miters.
        var crossRes = LaserToolpathPipeline.Generate(crossInput);
        Assert.False(crossRes.IsSuccess);
        Assert.Contains(crossRes.Errors, e => e.Contains("neighbour gouge", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(crossRes.Warnings, w => w.Contains("incompatible", StringComparison.OrdinalIgnoreCase));

        // 2. Multi-contour I-Beam: prev has 3 square end cuts at X=500 (top flange Z=+48, web Z in [-40,40], bottom flange Z=-48).
        //    curr has coped top flange recessed to X=564, while web and bottom flange sit at X=500.2.
        //    ONLY web and bottom flange should deduplicate (saved=2); recessed top flange must be kept!
        var nPosX = new Vec3D(1, 0, 0);
        var nNegX = new Vec3D(-1, 0, 0);
        ExtractedContour Flange(string id, ContourKind kind, double x, double z, Vec3D cutN) =>
            new(id, kind, false,
                ImmutableArray.Create(Pt(x, -50, z, 0, 0, z > 0 ? 1 : -1, cutN, 0), Pt(x, 50, z, 0, 0, z > 0 ? 1 : -1, cutN, 0)),
                x, x, 100, true);
        ExtractedContour Web(string id, ContourKind kind, double x, Vec3D cutN) =>
            new(id, kind, false,
                ImmutableArray.Create(Pt(x, 0, -40, 0, 1, 0, cutN, 0), Pt(x, 0, 40, 0, 1, 0, cutN, 0)),
                x, x, 80, true);

        var beam1 = new ExtractedPartContours("I1", "i1.step", "IBeam", 10, 490, 100, 96, 8, false, 0, 0, null, false,
            ImmutableArray.Create(
                Flange("I1-L-top", ContourKind.EndCutLeft, 10, 48, nNegX),
                Flange("I1-R-top", ContourKind.EndCutRight, 500, 48, nPosX),
                Web("I1-R-web", ContourKind.EndCutRight, 500, nPosX),
                Flange("I1-R-bot", ContourKind.EndCutRight, 500, -48, nPosX)),
            ImmutableArray<string>.Empty);
        var beam2 = new ExtractedPartContours("I2", "i2.step", "IBeam", 500.2, 500, 100, 96, 8, false, 0, 64.0, "I1", false,
            ImmutableArray.Create(
                Flange("I2-L-top-coped", ContourKind.EndCutLeft, 564.0, 48, nNegX),
                Web("I2-L-web", ContourKind.EndCutLeft, 500.2, nNegX),
                Flange("I2-L-bot", ContourKind.EndCutLeft, 500.2, -48, nNegX),
                Flange("I2-R-top", ContourKind.EndCutRight, 1000.2, 48, nPosX)),
            ImmutableArray<string>.Empty);

        var beamRes = LaserToolpathPipeline.Generate(
            new StockContourInput(1, "JOB-IBEAM-CC", 6000, 0, 0, 0.2, 0, false, null, ImmutableArray.Create(beam1, beam2)));
        Assert.True(beamRes.IsSuccess, string.Join("; ", beamRes.Errors));
        Assert.Equal(2, beamRes.Toolpath!.Statistics.CommonCutSavedCount);
        Assert.Contains(beamRes.Toolpath.OrderedContours, c => c.ContourId == "I2-L-top-coped");
        Assert.DoesNotContain(beamRes.Toolpath.OrderedContours, c => c.ContourId == "I2-L-web");
        Assert.DoesNotContain(beamRes.Toolpath.OrderedContours, c => c.ContourId == "I2-L-bot");
        Assert.False(Assert.Single(beamRes.Toolpath.OrderedContours, c => c.ContourId == "I1-R-top").IsSharedCommonCut);
        Assert.True(Assert.Single(beamRes.Toolpath.OrderedContours, c => c.ContourId == "I1-R-web").IsSharedCommonCut);
        Assert.True(Assert.Single(beamRes.Toolpath.OrderedContours, c => c.ContourId == "I1-R-bot").IsSharedCommonCut);
    }

    [Fact]
    public void Validator_RejectsInnerContourScheduledAfterOuterCutoffAndPiercePointMismatch()
    {
        var p0 = new MachinePoint(100, 0, 21, 0.0, 0.0, 100, 0, 20, 0, 0, 1);
        var p1 = new MachinePoint(110, 0, 21, 0.0, 0.0, 110, 0, 20, 0, 0, 1);
        var wrongPierce = new MachinePoint(150, 0, 21, 0.0, 0.0, 150, 0, 20, 0, 0, 1);

        var outerFirst = new ToolpathContour(1, "end-right", "P1", ContourKind.EndCutRight, false, false, null, p0,
            ImmutableArray.Create(
                new ToolpathMove(ToolpathMoveKind.Rapid, p0, 15000, false, 0),
                new ToolpathMove(ToolpathMoveKind.Cut, p1, 3000, true, 10)),
            10, 0, 200);
        var innerAfterOuter = new ToolpathContour(2, "hole-late", "P1", ContourKind.InnerHole, true, false, null, wrongPierce,
            ImmutableArray.Create(
                new ToolpathMove(ToolpathMoveKind.Rapid, p0, 15000, false, 0),
                new ToolpathMove(ToolpathMoveKind.Cut, p1, 3000, true, 10)),
            10, 0, 200);

        var bad = new StockToolpath(
            StockToolpath.CurrentSchemaVersion, 1, "JOB-ORD", 6000, "Square", 40, 40, 0.2, 0, 0, "plus-x-start",
            LaserExportOptions.Default,
            ImmutableArray<PartToolpath>.Empty,
            ImmutableArray.Create(outerFirst, innerAfterOuter),
            new ToolpathStatistics(2, 2, 20, 0, 1, 0, 0),
            ImmutableArray<string>.Empty);

        var res = BeforeExportValidator.Validate(bad);
        Assert.False(res.IsValid);
        Assert.Contains(res.Errors, e => e.Contains("inner-before-outer", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(res.Errors, e => e.Contains("PiercePoint does not match", StringComparison.OrdinalIgnoreCase));
    }

    // ── 8. Round 2 Remediation Regression Tests ───────────────────────────────────────────────────

    [Fact]
    public void Kinematics_FiveAxisBevel_ExactMachineFrameXZProjectionMatches60DegMiterAtC45()
    {
        // Synthetic 60° miter plane (canonCut = (cos 60°, 0, -sin 60°)) at rotary angle C = 45°
        // (surfN = (0, sin 45°, cos 45°)): exact machine-frame X-Z projection is
        // B = atan2(sin(60°)*cos(45°), cos(60°)) = atan(sqrt(3)/sqrt(2)) = 50.76848° (NOT asin = 37.761°).
        double rad60 = 60.0 * Math.PI / 180.0;
        double s45 = Math.Sqrt(0.5);
        var cutN = new Vec3D(Math.Cos(rad60), 0.0, -Math.Sin(rad60));
        var surfN = new Vec3D(0.0, s45, s45);

        double bevelDeg = TubeKinematicsSolver.ComputeMachineBevelDeg(cutN, surfN);
        double expectedDeg = Math.Atan(Math.Sqrt(1.5)) * (180.0 / Math.PI); // 50.7684795°
        Assert.InRange(bevelDeg, expectedDeg - 0.001, expectedDeg + 0.001);

        // Verify exact orthogonality n_cut_m · u_head(B) == 0.
        double nXM = cutN.X;
        double nZM = Vec3D.Dot(cutN, surfN);
        double bRad = bevelDeg * (Math.PI / 180.0);
        Assert.True(Math.Abs((nXM * Math.Sin(bRad)) + (nZM * Math.Cos(bRad))) < 1e-12);

        // Verify 45° miter at C = 45° corner fillet gives atan(1/sqrt(2)) = 35.26439°.
        var cut45 = new Vec3D(s45, 0.0, -s45);
        double bevel45Deg = TubeKinematicsSolver.ComputeMachineBevelDeg(cut45, surfN);
        double expected45Deg = Math.Atan(s45) * (180.0 / Math.PI); // 35.2643897°
        Assert.InRange(bevel45Deg, expected45Deg - 0.001, expected45Deg + 0.001);

        // Verify longitudinal perpendicular cut (nXM == 0, nZM == 0) emits 0.0°.
        Assert.Equal(0.0, TubeKinematicsSolver.ComputeMachineBevelDeg(new Vec3D(0, 1, 0), new Vec3D(0, 0, 1)), precision: 6);
    }

    [Fact]
    public void HeadTrim_OpenProfiles_AlignWithCanonicalWallsAndIBeamUsesThreeSeparatePasses()
    {
        // 1. Channel: canonical walls are [-Y, +Z, +Y] with open mouth at -Z (NEVER burning -Z!).
        var chanPart = BuildSquarePart("CH1", startMm: 30.0, lengthMm: 300.0) with
        {
            ProfileFamily = "Channel",
            SectionWidthMm = 80.0,
            SectionHeightMm = 45.0,
            WallThicknessMm = 8.0,
        };
        var chanRes = LaserToolpathPipeline.Generate(
            new StockContourInput(1, "JOB-HT-CH", 6000.0, 5.0, 10.0, 0.2, 120.0, false, null, ImmutableArray.Create(chanPart)),
            LaserExportOptions.Default with { LeadInLengthMm = 0, LeadOutLengthMm = 0 });
        Assert.True(chanRes.IsSuccess, string.Join("; ", chanRes.Errors));
        var chanTrim = Assert.Single(chanRes.Toolpath!.OrderedContours, c => c.PartInstanceId == CommonCutDeduplicator.HeadTrimPartInstanceId);
        Assert.False(chanTrim.IsClosed);
        Assert.Contains(chanTrim.Moves, m => m.Target.NormalY < -0.99);
        Assert.Contains(chanTrim.Moves, m => m.Target.NormalZ > 0.99);
        Assert.Contains(chanTrim.Moves, m => m.Target.NormalY > 0.99);
        Assert.DoesNotContain(chanTrim.Moves, m => m.Target.NormalZ < -0.5);

        // 2. Angle: canonical legs are [+Y, -Z] with open corner at -Y/+Z (NEVER burning -Y or +Z!).
        var angPart = BuildSquarePart("AN1", startMm: 30.0, lengthMm: 300.0) with
        {
            ProfileFamily = "Angle",
            SectionWidthMm = 110.0,
            SectionHeightMm = 110.0,
            WallThicknessMm = 9.0,
        };
        var angRes = LaserToolpathPipeline.Generate(
            new StockContourInput(1, "JOB-HT-AN", 6000.0, 5.0, 10.0, 0.2, 120.0, false, null, ImmutableArray.Create(angPart)),
            LaserExportOptions.Default with { LeadInLengthMm = 0, LeadOutLengthMm = 0 });
        Assert.True(angRes.IsSuccess, string.Join("; ", angRes.Errors));
        var angTrim = Assert.Single(angRes.Toolpath!.OrderedContours, c => c.PartInstanceId == CommonCutDeduplicator.HeadTrimPartInstanceId);
        Assert.False(angTrim.IsClosed);
        Assert.Contains(angTrim.Moves, m => m.Target.NormalY > 0.99);
        Assert.Contains(angTrim.Moves, m => m.Target.NormalZ < -0.99);
        Assert.DoesNotContain(angTrim.Moves, m => m.Target.NormalY < -0.5);
        Assert.DoesNotContain(angTrim.Moves, m => m.Target.NormalZ > 0.5);

        // 3. I-Beam: 3 separate open passes (+Z top flange, +Y web, -Z bottom flange) with safe Z retracts
        //    and ZERO flange double-burn backtracks!
        var ibmPart = BuildSquarePart("IB1", startMm: 30.0, lengthMm: 300.0) with
        {
            ProfileFamily = "IBeam",
            SectionWidthMm = 100.0,
            SectionHeightMm = 96.0,
            WallThicknessMm = 8.0,
        };
        var ibmRes = LaserToolpathPipeline.Generate(
            new StockContourInput(1, "JOB-HT-IB", 6000.0, 5.0, 10.0, 0.2, 120.0, false, null, ImmutableArray.Create(ibmPart)),
            LaserExportOptions.Default with { LeadInLengthMm = 0, LeadOutLengthMm = 0 });
        Assert.True(ibmRes.IsSuccess, string.Join("; ", ibmRes.Errors));
        var ibmTrims = ibmRes.Toolpath!.OrderedContours
            .Where(c => c.PartInstanceId == CommonCutDeduplicator.HeadTrimPartInstanceId)
            .ToList();
        Assert.Equal(3, ibmTrims.Count);
        Assert.All(ibmTrims, t => Assert.False(t.IsClosed));
        // Pass 1: top flange (+Z), cut length == 100 mm (no backtrack!)
        Assert.All(ibmTrims[0].Moves, m => Assert.True(m.Target.NormalZ > 0.99));
        Assert.InRange(ibmTrims[0].CutLengthMm, 99.5, 100.5);
        // Pass 2: central web (+Y), constant rotary C=90°
        Assert.All(ibmTrims[1].Moves, m => Assert.True(m.Target.NormalY > 0.99));
        Assert.InRange(ibmTrims[1].CutLengthMm, 79.5, 80.5);
        // Pass 3: bottom flange (-Z), cut length == 100 mm (no backtrack!)
        Assert.All(ibmTrims[2].Moves, m => Assert.True(m.Target.NormalZ < -0.99));
        Assert.InRange(ibmTrims[2].CutLengthMm, 99.5, 100.5);
    }

    [Fact]
    public void LeadIn_ArcOnTightGapMiteredOuterCut_NeverGougesNeighborPartAndLeadInAngleDegAffectsPierce()
    {
        // Tight-gap miter scenario: P1 ends at X=500.0 on a 45° miter (sloping from (500,20,20) to (460,20,-20)),
        // P2 starts at X=502.0 (2.0 mm gap), LeadInShape=Arc, LeadInLengthMm=3.0.
        // Every single waypoint on P1-right MUST stay strictly inside [460.0, 502.0] (0.000 mm neighbor gouge!).
        double s = Math.Sqrt(0.5);
        var miterCutN = new Vec3D(s, 0, -s);
        var miterRightPts = ImmutableArray.Create(
            Pt(500.0, 20.0, 20.0, 0, 1, 0, miterCutN, 0.0),
            Pt(480.0, 20.0, 0.0, 0, 1, 0, miterCutN, 0.0),
            Pt(460.0, 20.0, -20.0, 0, 1, 0, miterCutN, 0.0));
        var miterRight = new ExtractedContour("P1-miter-R", ContourKind.EndCutRight, false, miterRightPts, 460.0, 500.0, 56.57, true);

        var p1 = new ExtractedPartContours("P1", "p1.step", "Square", 100.0, 400.0, 40, 40, 2, false, 0, 0, null, false,
            ImmutableArray.Create(BuildSquareEndCut("P1-L", ContourKind.EndCutLeft, 100.0), miterRight),
            ImmutableArray<string>.Empty);
        var p2 = BuildSquarePart("P2", startMm: 502.0, lengthMm: 400.0);

        var input = new StockContourInput(1, "JOB-ARC-GAP", 6000.0, 0, 0, 0.2, 120.0, false, null,
            ImmutableArray.Create(p1, p2));

        var arcOpts = LaserExportOptions.Default with
        {
            LeadInShape = LeadShape.Arc,
            LeadInLengthMm = 3.0,
            LeadOutLengthMm = 2.0,
        };
        var arcRes = LaserToolpathPipeline.Generate(input, arcOpts);
        Assert.True(arcRes.IsSuccess, string.Join("; ", arcRes.Errors));

        var solvedMiterR = Assert.Single(arcRes.Toolpath!.OrderedContours, c => c.ContourId == "P1-miter-R");
        Assert.True(solvedMiterR.PiercePoint.WorldXMm <= 502.0 + 1e-6,
            $"Arc pierce gouged P2: X={solvedMiterR.PiercePoint.WorldXMm:F3} > 502.0");
        Assert.All(solvedMiterR.Moves, m =>
            Assert.True(m.Target.WorldXMm <= 502.0 + 1e-6,
                $"Arc waypoint gouged P2: X={m.Target.WorldXMm:F3} > 502.0"));

        // Verify LeadInAngleDeg actively rotates linear lead-in pierce coordinates (10° vs 80° must differ).
        var hole = BuildCircularHoleOnWall("H-ANG", centerX: 250.0, diameterMm: 20.0, Vec3D.UnitZ, wallOffsetMm: 20.0);
        var pAng = BuildSquarePart("PA", startMm: 50.0, lengthMm: 400.0, extraContours: [hole]);
        var angInput = new StockContourInput(1, "JOB-ANG", 6000.0, 0, 0, 0.2, 0.0, false, null, ImmutableArray.Create(pAng));

        var res10 = LaserToolpathPipeline.Generate(angInput, LaserExportOptions.Default with { LeadInShape = LeadShape.Linear, LeadInLengthMm = 3.0, LeadInAngleDeg = 10.0 });
        var res80 = LaserToolpathPipeline.Generate(angInput, LaserExportOptions.Default with { LeadInShape = LeadShape.Linear, LeadInLengthMm = 3.0, LeadInAngleDeg = 80.0 });
        Assert.True(res10.IsSuccess && res80.IsSuccess);

        var h10 = Assert.Single(res10.Toolpath!.OrderedContours, c => c.ContourId == "H-ANG");
        var h80 = Assert.Single(res80.Toolpath!.OrderedContours, c => c.ContourId == "H-ANG");
        double pierceDiff = new Vec3D(h10.PiercePoint.WorldXMm, h10.PiercePoint.WorldYMm, h10.PiercePoint.WorldZMm)
            .DistanceTo(new Vec3D(h80.PiercePoint.WorldXMm, h80.PiercePoint.WorldYMm, h80.PiercePoint.WorldZMm));
        Assert.True(pierceDiff > 1.5, $"Expected distinct pierce points for 10° vs 80° lead-in, got diff={pierceDiff:F4} mm");
        // Both pierces stay strictly inside the Ø20 mm hole!
        Assert.True(new Vec3D(h10.PiercePoint.WorldXMm, h10.PiercePoint.WorldYMm, h10.PiercePoint.WorldZMm).DistanceTo(new Vec3D(250, 0, 20)) < 10.0);
        Assert.True(new Vec3D(h80.PiercePoint.WorldXMm, h80.PiercePoint.WorldYMm, h80.PiercePoint.WorldZMm).DistanceTo(new Vec3D(250, 0, 20)) < 10.0);
    }

    [Fact]
    public void Kinematics_SolveAndComputeZSafeMm_AgreeIdenticallyWhenZSafeBelowCutHeightFloor()
    {
        // 40x40 square tube with flat-wall-only contour points, CutHeightMm=5.0, ZSafeMm=2.0:
        // Previously Solve() used 35.284 mm while ComputeZSafeMm() emitted 30.284 mm (5.000 mm mismatch).
        var cutN = new Vec3D(1, 0, 0);
        var flatPts = ImmutableArray.Create(
            Pt(100, 0, 20, 0, 0, 1, cutN, 0),
            Pt(100, 20, 0, 0, 1, 0, cutN, 0),
            Pt(100, 0, -20, 0, 0, -1, cutN, 0),
            Pt(100, -20, 0, 0, -1, 0, cutN, 0));
        var endCut = new ExtractedContour("flat-end", ContourKind.EndCutRight, true, flatPts, 100, 100, 120, true);
        var part = new ExtractedPartContours("SQ40", "sq.step", "Square", 0, 100, 40, 40, 2, false, 0, 0, null, false,
            ImmutableArray.Create(endCut), ImmutableArray<string>.Empty);
        var input = new StockContourInput(1, "JOB-ZSAFE", 6000.0, 0, 0, 0, 0, false, null, ImmutableArray.Create(part));

        var opts = LaserExportOptions.Default with
        {
            CutHeightMm = 5.0,
            ZSafeMm = 2.0,
            LeadInLengthMm = 0.0,
            LeadOutLengthMm = 0.0,
        };
        var result = LaserToolpathPipeline.Generate(input, opts);
        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));

        var tp = result.Toolpath!;
        double computedZSafe = TubeKinematicsSolver.ComputeZSafeMm(tp, opts);
        double expectedZSafe = (0.5 * Math.Sqrt(40 * 40 + 40 * 40)) + opts.CutHeightMm + opts.ZSafeMm; // 35.28427 mm
        Assert.Equal(expectedZSafe, computedZSafe, precision: 6);

        // Verify Solve()'s rapid segment length uses the EXACT same zSafe (zero discrepancy):
        // Initial rapid: retract(0) + xyRapid(100.0) + plunge(zSafe - 25.0); final retract: (zSafe - 25.0).
        double expectedTotalRapid = 100.0 + (2.0 * (computedZSafe - 25.0));
        Assert.Equal(expectedTotalRapid, tp.Statistics.RapidLengthMm, precision: 6);

        // Verify emitted G-code uses the exact same G00 Z35.284 retract height.
        string gcode = GCodePostProcessor.Emit(tp, opts);
        Assert.Contains("G00 Z35.284", gcode, StringComparison.Ordinal);
    }
}
