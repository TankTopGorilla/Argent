using System.Collections.Immutable;
using Argent.Domain.Toolpath;

namespace Argent.Domain.Tests;

/// <summary>
/// Regression tests for Cluster B toolpath safety remediation:
/// 1. Signed directional axial bounds in <see cref="CommonCutDeduplicator"/> so spoofed/overlapping
///    shared-cut partners penetrating the previous part (&gt; 0.05 mm) are NEVER merged/dropped and
///    fail closed in <see cref="BeforeExportValidator"/>, while valid kerf=0 and kerf=2 shared cuts
///    (square, 45° miter, cope) still merge cleanly.
/// 2. 1-arg <see cref="BeforeExportValidator.Validate(StockToolpath)"/> reconstructing the true 3D
///    slanted miter/cope boundary from the preceding part's shared common-cut contour when the
///    following part's EndCutLeft was deduplicated.
/// </summary>
public sealed class ToolpathRemediationTests
{
    private const double PipeRadiusMm = 16.0; // Ø32x2 round pipe

    // ── Synthetic Ø32x2 Round-Pipe Helpers ───────────────────────────────────────────────────────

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

    /// <summary>
    /// Builds a 45° miter end cut on a Ø32x2 round pipe lying on the plane X(Z) = centerXMm + Z:
    /// at Z = -16 mm (heel), X = centerXMm - 16; at Z = +16 mm (ear), X = centerXMm + 16.
    /// Outward cut-face normals are (+1/sqrt2, 0, -1/sqrt2) for EndCutRight and (-1/sqrt2, 0, +1/sqrt2) for EndCutLeft.
    /// </summary>
    private static ExtractedContour BuildMiter45PipeEndCut(
        string contourId,
        ContourKind kind,
        double centerXMm,
        int segments = 72)
    {
        double invSqrt2 = Math.Sqrt(0.5);
        Vec3D cutNormal = kind == ContourKind.EndCutRight
            ? new Vec3D(invSqrt2, 0.0, -invSqrt2)
            : new Vec3D(-invSqrt2, 0.0, invSqrt2);

        var pts = ImmutableArray.CreateBuilder<ContourSamplePoint>(segments);
        double minX = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;

        for (int i = 0; i < segments; i++)
        {
            double theta = (2.0 * Math.PI * i) / segments;
            double ny = Math.Sin(theta);
            double nz = Math.Cos(theta);
            double y = PipeRadiusMm * ny;
            double z = PipeRadiusMm * nz;
            double x = centerXMm + z;

            if (x < minX) minX = x;
            if (x > maxX) maxX = x;

            pts.Add(new ContourSamplePoint(
                PositionMm: new Vec3D(x, y, z),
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

    /// <summary>
    /// Builds a matching mating cope (saddle) curve on a Ø32x2 round pipe where X(theta) = baseXMm + amp * |cos(theta)|,
    /// so prevRight and currLeft have identical 3D curves shifted axially by kerf with opposing cut-face normals.
    /// </summary>
    private static ExtractedContour BuildCopePipeEndCut(
        string contourId,
        ContourKind kind,
        double baseXMm,
        double amplitudeMm = 12.0,
        int segments = 72)
    {
        Vec3D cutNormal = kind == ContourKind.EndCutRight
            ? new Vec3D(1.0, 0.0, 0.0)
            : new Vec3D(-1.0, 0.0, 0.0);

        var pts = ImmutableArray.CreateBuilder<ContourSamplePoint>(segments);
        double minX = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;

        for (int i = 0; i < segments; i++)
        {
            double theta = (2.0 * Math.PI * i) / segments;
            double ny = Math.Sin(theta);
            double nz = Math.Cos(theta);
            double x = baseXMm + (amplitudeMm * Math.Abs(Math.Cos(theta)));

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

    /// <summary>
    /// Builds a circular inner hole on the +Z (top, wallSign = +1) or -Z (bottom, wallSign = -1)
    /// wall of a Ø32x2 round pipe.
    /// </summary>
    private static ExtractedContour BuildPipeInnerHole(
        string contourId,
        double centerXMm,
        double diameterMm,
        double wallZSign = 1.0,
        int segments = 24)
    {
        double r = 0.5 * diameterMm;
        var pts = ImmutableArray.CreateBuilder<ContourSamplePoint>(segments);
        for (int i = 0; i < segments; i++)
        {
            double a = (2.0 * Math.PI * i) / segments;
            double hx = centerXMm + (r * Math.Cos(a));
            double hy = r * Math.Sin(a);
            double hz = wallZSign * Math.Sqrt((PipeRadiusMm * PipeRadiusMm) - (hy * hy));
            Vec3D surfN = new Vec3D(0.0, hy, hz).Normalized();
            // Cut-face normal of a perpendicular hole lies in the pipe's local surface tangent plane
            // (orthogonal to surfN), so machine bevel angle is 0° in both 4-axis and 5-axis modes.
            Vec3D circumTangent = Vec3D.Cross(Vec3D.UnitX, surfN).Normalized();
            Vec3D cutNormal = ((Vec3D.UnitX * Math.Cos(a)) + (circumTangent * Math.Sin(a))).Normalized();
            pts.Add(new ContourSamplePoint(
                PositionMm: new Vec3D(hx, hy, hz),
                SurfaceNormal: surfN,
                CutFaceNormal: cutNormal,
                BevelAngleDeg: 0.0));
        }

        return new ExtractedContour(
            ContourId: contourId,
            Kind: ContourKind.InnerHole,
            IsClosed: true,
            Points: pts.MoveToImmutable(),
            MinXMm: centerXMm - r,
            MaxXMm: centerXMm + r,
            PerimeterMm: Math.PI * diameterMm,
            IsOuterContour: false);
    }

    private static StockContourInput BuildSharedMiter45PairInput(
        double kerfMm,
        ExtractedContour? extraP1Contour = null,
        double extraShiftP2Mm = 0.0)
    {
        const double p1Start = 10.0;
        const double length = 500.0;
        const double p1End = p1Start + length; // 510.0
        const double p1MiterCenterX = p1End - PipeRadiusMm; // 494.0 -> spans [478.0, 510.0]

        double axialKerf = kerfMm * Math.Sqrt(2.0);
        double p2MiterCenterX = p1MiterCenterX + axialKerf + extraShiftP2Mm;
        double p2Start = p2MiterCenterX - PipeRadiusMm; // 478.0 + axialKerf + extraShift

        var p1Left = BuildFlatPipeEndCut("P1#1-left", ContourKind.EndCutLeft, p1Start);
        var p1Right = BuildMiter45PipeEndCut("P1#1-right", ContourKind.EndCutRight, p1MiterCenterX);
        var p1Contours = extraP1Contour is null
            ? ImmutableArray.Create(p1Left, p1Right)
            : ImmutableArray.Create(extraP1Contour, p1Left, p1Right);

        var p2Left = BuildMiter45PipeEndCut("P1#2-left", ContourKind.EndCutLeft, p2MiterCenterX);
        var p2Right = BuildFlatPipeEndCut("P1#2-right", ContourKind.EndCutRight, p2Start + length);

        var p1 = new ExtractedPartContours(
            InstanceId: "P1#1",
            SourcePath: "miter45_r16.step",
            ProfileFamily: "RoundPipe",
            StartMm: p1Start,
            LengthMm: length,
            SectionWidthMm: 32.0,
            SectionHeightMm: 32.0,
            WallThicknessMm: 2.0,
            IsReversed: false,
            RollDegrees: 0.0,
            AllowedOverlapBeforeMm: 0.0,
            CommonCutPartnerId: null,
            IsTailPiece: false,
            Contours: p1Contours,
            Warnings: ImmutableArray<string>.Empty);

        var p2 = new ExtractedPartContours(
            InstanceId: "P1#2",
            SourcePath: "miter45_r16.step",
            ProfileFamily: "RoundPipe",
            StartMm: p2Start,
            LengthMm: length,
            SectionWidthMm: 32.0,
            SectionHeightMm: 32.0,
            WallThicknessMm: 2.0,
            IsReversed: false,
            RollDegrees: 0.0,
            AllowedOverlapBeforeMm: 2.0 * PipeRadiusMm,
            CommonCutPartnerId: "P1#1",
            IsTailPiece: false,
            Contours: ImmutableArray.Create(p2Left, p2Right),
            Warnings: ImmutableArray<string>.Empty);

        return new StockContourInput(
            StockIndex: 1,
            JobId: "JOB-MITER45-SHARED",
            StockLengthMm: 6000.0,
            StartGapMm: 10.0,
            HeadTrimMm: 0.0,
            KerfMm: kerfMm,
            RightClampDeadzoneMm: 120.0,
            AllowClampTailRecovery: false,
            FrameConvention: TubeKinematicsSolver.FramePlusXStart,
            Parts: ImmutableArray.Create(p1, p2));
    }

    // ── 1. Signed Directional Common-Cut Guard (#64.1) ───────────────────────────────────────────

    [Fact]
    public void SpoofedSharedCut_SolidOverlap3MmIntoPreviousPart_NeverMergesAndFailsClosed()
    {
        // P1#1 ends at X = 510 mm; P1#2 is spoofed with CommonCutPartnerId = "P1#1" but shifted
        // -3 mm inside P1#1's solid (X = 507 mm) with kerf = 2 mm (old symmetric tol 3.5 mm would merge!).
        const double kerfMm = 2.0;
        var p1 = new ExtractedPartContours(
            InstanceId: "P1#1",
            SourcePath: "pipe.step",
            ProfileFamily: "RoundPipe",
            StartMm: 10.0,
            LengthMm: 500.0,
            SectionWidthMm: 32.0,
            SectionHeightMm: 32.0,
            WallThicknessMm: 2.0,
            IsReversed: false,
            RollDegrees: 0.0,
            AllowedOverlapBeforeMm: 0.0,
            CommonCutPartnerId: null,
            IsTailPiece: false,
            Contours: ImmutableArray.Create(
                BuildFlatPipeEndCut("P1#1-left", ContourKind.EndCutLeft, 10.0),
                BuildFlatPipeEndCut("P1#1-right", ContourKind.EndCutRight, 510.0)),
            Warnings: ImmutableArray<string>.Empty);

        var p2 = new ExtractedPartContours(
            InstanceId: "P1#2",
            SourcePath: "pipe.step",
            ProfileFamily: "RoundPipe",
            StartMm: 507.0,
            LengthMm: 500.0,
            SectionWidthMm: 32.0,
            SectionHeightMm: 32.0,
            WallThicknessMm: 2.0,
            IsReversed: false,
            RollDegrees: 0.0,
            AllowedOverlapBeforeMm: 0.0,
            CommonCutPartnerId: "P1#1",
            IsTailPiece: false,
            Contours: ImmutableArray.Create(
                BuildFlatPipeEndCut("P1#2-left", ContourKind.EndCutLeft, 507.0),
                BuildFlatPipeEndCut("P1#2-right", ContourKind.EndCutRight, 1007.0)),
            Warnings: ImmutableArray<string>.Empty);

        var input = new StockContourInput(
            StockIndex: 1,
            JobId: "JOB-SPOOF-OVERLAP-3MM",
            StockLengthMm: 6000.0,
            StartGapMm: 10.0,
            HeadTrimMm: 0.0,
            KerfMm: kerfMm,
            RightClampDeadzoneMm: 120.0,
            AllowClampTailRecovery: false,
            FrameConvention: TubeKinematicsSolver.FramePlusXStart,
            Parts: ImmutableArray.Create(p1, p2));

        // Stage 1: CommonCutDeduplicator MUST NOT merge or drop P1#2-left.
        DeduplicationResult dedup = CommonCutDeduplicator.Deduplicate(input);
        Assert.Equal(0, dedup.CommonCutSavedCount);
        var allDedupContours = dedup.Parts.SelectMany(p => p.Contours).ToList();
        Assert.Equal(4, allDedupContours.Count);
        Assert.Contains(allDedupContours, c => c.Contour.ContourId == "P1#2-left" && !c.IsSharedCommonCut);
        Assert.Contains(allDedupContours, c => c.Contour.ContourId == "P1#1-right" && !c.IsSharedCommonCut);

        // Full pipeline MUST fail closed with a neighbour gouge error!
        var opts = LaserExportOptions.Default with { KerfMm = kerfMm };
        ToolpathGenerationResult gen = LaserToolpathPipeline.Generate(input, opts);
        Assert.False(gen.IsSuccess);
        Assert.Null(gen.Toolpath);
        Assert.Contains(gen.Errors, e =>
            e.Contains("neighbour gouge", StringComparison.OrdinalIgnoreCase)
            && (e.Contains("P1#1", StringComparison.Ordinal) || e.Contains("P1#2", StringComparison.Ordinal)));
    }

    [Fact]
    public void SpoofedSharedCut_Miter45SolidOverlap3Mm_NeverMergesAndFailsClosed()
    {
        // Same -3 mm solid overlap spoof on a 45° miter with kerf = 2 mm (net shift = -3 mm from prevRight).
        const double kerfMm = 2.0;
        double axialKerf = kerfMm * Math.Sqrt(2.0);
        // Shift P1#2 so currLeft sits 3.0 mm inside P1#1's miter face (delta = -3.0 mm).
        StockContourInput input = BuildSharedMiter45PairInput(kerfMm: kerfMm, extraShiftP2Mm: -(axialKerf + 3.0));

        DeduplicationResult dedup = CommonCutDeduplicator.Deduplicate(input);
        Assert.Equal(0, dedup.CommonCutSavedCount);
        Assert.Contains(dedup.Parts.SelectMany(p => p.Contours), c => c.Contour.ContourId == "P1#2-left");

        var opts = LaserExportOptions.Default with
        {
            Kinematics = LaserKinematicsMode.FiveAxisBevel,
            MaxBevelAngleDeg = 45.0,
            KerfMm = kerfMm,
        };
        ToolpathGenerationResult gen = LaserToolpathPipeline.Generate(input, opts);
        Assert.False(gen.IsSuccess);
        Assert.Contains(gen.Errors, e => e.Contains("neighbour gouge", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(2.0)]
    public void ValidSharedCut_SquareEnd_Kerf0AndKerf2_StillMergesCleanly(double kerfMm)
    {
        var p1 = new ExtractedPartContours(
            InstanceId: "P1#1",
            SourcePath: "pipe.step",
            ProfileFamily: "RoundPipe",
            StartMm: 10.0,
            LengthMm: 500.0,
            SectionWidthMm: 32.0,
            SectionHeightMm: 32.0,
            WallThicknessMm: 2.0,
            IsReversed: false,
            RollDegrees: 0.0,
            AllowedOverlapBeforeMm: 0.0,
            CommonCutPartnerId: null,
            IsTailPiece: false,
            Contours: ImmutableArray.Create(
                BuildFlatPipeEndCut("P1#1-left", ContourKind.EndCutLeft, 10.0),
                BuildFlatPipeEndCut("P1#1-right", ContourKind.EndCutRight, 510.0)),
            Warnings: ImmutableArray<string>.Empty);

        double p2Start = 510.0 + kerfMm;
        var p2 = new ExtractedPartContours(
            InstanceId: "P1#2",
            SourcePath: "pipe.step",
            ProfileFamily: "RoundPipe",
            StartMm: p2Start,
            LengthMm: 500.0,
            SectionWidthMm: 32.0,
            SectionHeightMm: 32.0,
            WallThicknessMm: 2.0,
            IsReversed: false,
            RollDegrees: 0.0,
            AllowedOverlapBeforeMm: 0.0,
            CommonCutPartnerId: "P1#1",
            IsTailPiece: false,
            Contours: ImmutableArray.Create(
                BuildFlatPipeEndCut("P1#2-left", ContourKind.EndCutLeft, p2Start),
                BuildFlatPipeEndCut("P1#2-right", ContourKind.EndCutRight, p2Start + 500.0)),
            Warnings: ImmutableArray<string>.Empty);

        var input = new StockContourInput(
            StockIndex: 1,
            JobId: $"JOB-VALID-SQ-K{kerfMm}",
            StockLengthMm: 6000.0,
            StartGapMm: 10.0,
            HeadTrimMm: 0.0,
            KerfMm: kerfMm,
            RightClampDeadzoneMm: 120.0,
            AllowClampTailRecovery: false,
            FrameConvention: TubeKinematicsSolver.FramePlusXStart,
            Parts: ImmutableArray.Create(p1, p2));

        var opts = LaserExportOptions.Default with { KerfMm = kerfMm };
        ToolpathGenerationResult gen = LaserToolpathPipeline.Generate(input, opts);

        Assert.True(gen.IsSuccess, string.Join("; ", gen.Errors));
        Assert.Equal(1, gen.Toolpath!.Statistics.CommonCutSavedCount);
        Assert.Equal(3, gen.Toolpath.OrderedContours.Length);
        Assert.DoesNotContain(gen.Toolpath.OrderedContours, c => c.ContourId == "P1#2-left");
        Assert.True(BeforeExportValidator.Validate(gen.Toolpath).IsValid);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(2.0)]
    public void ValidSharedCut_Miter45_Kerf0AndKerf2_StillMergesCleanly(double kerfMm)
    {
        StockContourInput input = BuildSharedMiter45PairInput(kerfMm: kerfMm);
        var opts = LaserExportOptions.Default with
        {
            Kinematics = LaserKinematicsMode.FiveAxisBevel,
            MaxBevelAngleDeg = 45.0,
            KerfMm = kerfMm,
        };

        ToolpathGenerationResult gen = LaserToolpathPipeline.Generate(input, opts);

        Assert.True(gen.IsSuccess, string.Join("; ", gen.Errors));
        Assert.Equal(1, gen.Toolpath!.Statistics.CommonCutSavedCount);
        Assert.Equal(3, gen.Toolpath.OrderedContours.Length);
        var shared = Assert.Single(gen.Toolpath.OrderedContours, c => c.ContourId == "P1#1-right");
        Assert.True(shared.IsSharedCommonCut);
        Assert.Equal("P1#2", shared.CommonCutPartnerId);
        Assert.True(BeforeExportValidator.Validate(gen.Toolpath).IsValid);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(2.0)]
    public void ValidSharedCut_CopeEnd_Kerf0AndKerf2_StillMergesCleanly(double kerfMm)
    {
        const double p1Start = 10.0;
        const double length = 500.0;
        const double copeAmp = 12.0;
        const double p1BaseX = (p1Start + length) - copeAmp; // 498.0 -> spans [498.0, 510.0]
        double p2BaseX = p1BaseX + kerfMm;

        var p1 = new ExtractedPartContours(
            InstanceId: "P1#1",
            SourcePath: "cope.step",
            ProfileFamily: "RoundPipe",
            StartMm: p1Start,
            LengthMm: length,
            SectionWidthMm: 32.0,
            SectionHeightMm: 32.0,
            WallThicknessMm: 2.0,
            IsReversed: false,
            RollDegrees: 0.0,
            AllowedOverlapBeforeMm: 0.0,
            CommonCutPartnerId: null,
            IsTailPiece: false,
            Contours: ImmutableArray.Create(
                BuildFlatPipeEndCut("P1#1-left", ContourKind.EndCutLeft, p1Start),
                BuildCopePipeEndCut("P1#1-right", ContourKind.EndCutRight, p1BaseX, copeAmp)),
            Warnings: ImmutableArray<string>.Empty);

        var p2 = new ExtractedPartContours(
            InstanceId: "P1#2",
            SourcePath: "cope.step",
            ProfileFamily: "RoundPipe",
            StartMm: p2BaseX,
            LengthMm: length,
            SectionWidthMm: 32.0,
            SectionHeightMm: 32.0,
            WallThicknessMm: 2.0,
            IsReversed: false,
            RollDegrees: 0.0,
            AllowedOverlapBeforeMm: copeAmp,
            CommonCutPartnerId: "P1#1",
            IsTailPiece: false,
            Contours: ImmutableArray.Create(
                BuildCopePipeEndCut("P1#2-left", ContourKind.EndCutLeft, p2BaseX, copeAmp),
                BuildFlatPipeEndCut("P1#2-right", ContourKind.EndCutRight, p2BaseX + length)),
            Warnings: ImmutableArray<string>.Empty);

        var input = new StockContourInput(
            StockIndex: 1,
            JobId: $"JOB-VALID-COPE-K{kerfMm}",
            StockLengthMm: 6000.0,
            StartGapMm: 10.0,
            HeadTrimMm: 0.0,
            KerfMm: kerfMm,
            RightClampDeadzoneMm: 120.0,
            AllowClampTailRecovery: false,
            FrameConvention: TubeKinematicsSolver.FramePlusXStart,
            Parts: ImmutableArray.Create(p1, p2));

        var opts = LaserExportOptions.Default with { KerfMm = kerfMm };
        ToolpathGenerationResult gen = LaserToolpathPipeline.Generate(input, opts);

        Assert.True(gen.IsSuccess, string.Join("; ", gen.Errors));
        Assert.Equal(1, gen.Toolpath!.Statistics.CommonCutSavedCount);
        Assert.Equal(3, gen.Toolpath.OrderedContours.Length);
        Assert.True(BeforeExportValidator.Validate(gen.Toolpath).IsValid);
    }

    // ── 2. 1-Arg BeforeExportValidator Shared 3D Slanted Miter Boundary (#65.2) ──────────────────

    [Theory]
    [InlineData(0.0)]
    [InlineData(2.0)]
    public void OneArgValidator_SharedMiter45_InnerHoleInsideP1MiterEar_PassesWithZeroErrors(double kerfMm)
    {
        // Ø32x2 shared 45° miter: P1#1 miter plane is X(Z) = 494 + Z (spans [478, 510]).
        // P1#2 starts at StartMm = 478 + axialKerf (478.0 for kerf=0, 480.83 for kerf=2).
        // Place an Ø8 mm InnerHole on P1#1's +Z miter ear at X = 492 mm (X in [488, 496], Z in [15.49, 16.0]):
        //   - Every point of the hole has X > P1#2.StartMm (would falsely fail a flat planar StartMm box!),
        //   - Yet every point is strictly on P1#1's side of the 45° miter plane (X <= 496 < 494 + 15.49 = 509.49)!
        var earHole = BuildPipeInnerHole("P1#1-EAR-HOLE", centerXMm: 492.0, diameterMm: 8.0, wallZSign: 1.0);
        StockContourInput input = BuildSharedMiter45PairInput(kerfMm: kerfMm, extraP1Contour: earHole);

        var opts = LaserExportOptions.Default with
        {
            Kinematics = LaserKinematicsMode.FiveAxisBevel,
            MaxBevelAngleDeg = 45.0,
            LeadInLengthMm = 1.5,
            LeadOutLengthMm = 1.0,
            KerfMm = kerfMm,
        };

        ToolpathGenerationResult gen = LaserToolpathPipeline.Generate(input, opts);
        Assert.True(gen.IsSuccess, string.Join("; ", gen.Errors));
        StockToolpath toolpath = gen.Toolpath!;

        Assert.Equal(1, toolpath.Statistics.CommonCutSavedCount);
        Assert.DoesNotContain(toolpath.OrderedContours, c => c.ContourId == "P1#2-left");

        // Confirm precondition: the hole genuinely lies past P1#2.StartMm in X.
        double p2StartMm = toolpath.Parts.Single(p => p.InstanceId == "P1#2").StartMm;
        ToolpathContour solvedHole = Assert.Single(toolpath.OrderedContours, c => c.ContourId == "P1#1-EAR-HOLE");
        Assert.All(solvedHole.Moves, m => Assert.True(m.Target.WorldXMm > p2StartMm));

        // 1-arg Validate(StockToolpath) MUST reconstruct the 3D slanted miter boundary from P1#1's
        // shared common-cut contour and pass with 0 errors!
        ToolpathValidationResult oneArgResult = BeforeExportValidator.Validate(toolpath);
        Assert.True(oneArgResult.IsValid, string.Join("; ", oneArgResult.Errors));
        Assert.Empty(oneArgResult.Errors);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(2.0)]
    public void OneArgValidator_SharedMiter45_HoleCrossingPastMiterPlaneIntoP2_FailsClosedWithNeighbourGouge(double kerfMm)
    {
        // Start from a valid shared 45° miter toolpath with an InnerHole inside P1#1's +Z miter ear,
        // then shift that hole's WorldX past the 45° miter plane (e.g. +20 mm -> X ~ 512 mm at Z = +16
        // where the miter plane is at X = 510 mm, penetrating P1#2's material!).
        var earHole = BuildPipeInnerHole("P1#1-EAR-HOLE", centerXMm: 492.0, diameterMm: 8.0, wallZSign: 1.0);
        StockContourInput validInput = BuildSharedMiter45PairInput(kerfMm: kerfMm, extraP1Contour: earHole);

        var opts = LaserExportOptions.Default with
        {
            Kinematics = LaserKinematicsMode.FiveAxisBevel,
            MaxBevelAngleDeg = 45.0,
            LeadInLengthMm = 1.5,
            LeadOutLengthMm = 1.0,
            KerfMm = kerfMm,
        };

        ToolpathGenerationResult validGen = LaserToolpathPipeline.Generate(validInput, opts);
        Assert.True(validGen.IsSuccess, string.Join("; ", validGen.Errors));
        StockToolpath validToolpath = validGen.Toolpath!;

        // 1) Mutate the solved toolpath so P1#1-EAR-HOLE crosses past the 45° miter plane into P1#2 (+20 mm).
        int holeIdx = -1;
        for (int i = 0; i < validToolpath.OrderedContours.Length; i++)
        {
            if (validToolpath.OrderedContours[i].ContourId == "P1#1-EAR-HOLE")
            {
                holeIdx = i;
                break;
            }
        }

        Assert.True(holeIdx >= 0);
        ToolpathContour hole = validToolpath.OrderedContours[holeIdx];
        const double shiftX = 20.0; // X ~ 512 mm > 510 mm (+Z miter ear) and > 510 + axialKerf (512.83 max, hole reaches 516 mm!)

        ToolpathContour gougingHole = hole with
        {
            PiercePoint = hole.PiercePoint with
            {
                XMm = hole.PiercePoint.XMm + shiftX,
                WorldXMm = hole.PiercePoint.WorldXMm + shiftX,
            },
            Moves = hole.Moves
                .Select(m => m with
                {
                    Target = m.Target with
                    {
                        XMm = m.Target.XMm + shiftX,
                        WorldXMm = m.Target.WorldXMm + shiftX,
                    },
                })
                .ToImmutableArray(),
        };

        StockToolpath badToolpath = validToolpath with
        {
            OrderedContours = validToolpath.OrderedContours.SetItem(holeIdx, gougingHole),
        };

        // 1-arg Validate(StockToolpath) MUST fail closed with neighbour gouge into P1#2!
        ToolpathValidationResult oneArgVal = BeforeExportValidator.Validate(badToolpath);
        Assert.False(oneArgVal.IsValid, "1-arg validator must reject a hole crossing past the 45° miter plane into P1#2.");
        Assert.Contains(oneArgVal.Errors, e =>
            e.Contains("neighbour gouge", StringComparison.OrdinalIgnoreCase)
            && e.Contains("P1#2", StringComparison.Ordinal));

        // 2) Also verify full pipeline fails closed when a hole on the -Z wall (at X = 492, where
        //    the 45° miter plane is at X = 478) sits strictly inside P1#2's material!
        var bottomGougeHole = BuildPipeInnerHole("P1#1-BAD-BOT-HOLE", centerXMm: 492.0, diameterMm: 8.0, wallZSign: -1.0);
        StockContourInput badInput = BuildSharedMiter45PairInput(kerfMm: kerfMm, extraP1Contour: bottomGougeHole);
        ToolpathGenerationResult badGen = LaserToolpathPipeline.Generate(badInput, opts);
        Assert.False(badGen.IsSuccess);
        Assert.Contains(badGen.Errors, e =>
            e.Contains("neighbour gouge", StringComparison.OrdinalIgnoreCase)
            && e.Contains("P1#2", StringComparison.Ordinal));
    }
}
