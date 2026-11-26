using System.Diagnostics;
using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class BarSequencerTests
{
    private const int Samples = 360;

    private static EndProfile PlanarMiter(bool isLeft, double angleDeg, double azimuthDeg, double radiusMm = 20.0)
    {
        double tan = Math.Tan(angleDeg * Math.PI / 180.0);
        double amp = radiusMm * tan;
        double azRad = azimuthDeg * Math.PI / 180.0;
        var samples = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double th = 2.0 * Math.PI * i / Samples;
            double offset = amp * Math.Cos(th - azRad);
            samples[i] = isLeft ? amp + offset : -amp + offset;
        }

        return EndProfile.FromSamples(samples);
    }

    private static ImportedPartDefinition SquarePart(
        string id,
        double lengthMm,
        EndCut leftEnd,
        EndCut rightEnd,
        EndProfile leftProfile,
        EndProfile rightProfile) =>
        new(
            new PartDefinitionId(id),
            id,
            id + ".step",
            TestSupport.Verified(SectionShape.RectangularTube, 40m, 40m, 4m),
            leftEnd,
            rightEnd,
            new ContourProof.Closed(TestSupport.SqContour),
            lengthMm,
            leftProfile,
            rightProfile);

    private static Job CreateSquareJob(
        IEnumerable<PartRequest> requests,
        double stockLengthMm = 6000,
        double startGapMm = 0,
        double interPartGapMm = 3,
        double kerfMm = 2,
        bool allowCommonCuts = true,
        double rightClampDeadzoneMm = 0)
    {
        var identity = new CrossSectionIdentity(
            SectionShape.RectangularTube,
            new TubeProfileDimensions(40m, 40m, 4m),
            new ContourProof.Closed(TestSupport.SqContour));
        var settings = new JobSettings(
            stockLengthMm,
            startGapMm,
            interPartGapMm,
            rightClampDeadzoneMm: rightClampDeadzoneMm,
            allowCommonCuts: allowCommonCuts,
            kerfMm: kerfMm);
        return Job.Create(new JobId("SEQ-JOB"), identity, settings, requests);
    }

    [Fact]
    public void RollAxial_and_ToCanonicalStockBasis_match_stock_frame_rotations()
    {
        // Miter sloped along +u (0 deg in section basis): L(0) = 40, L(90) = 20, L(180) = 0, L(270) = 20.
        EndProfile uSloped = PlanarMiter(isLeft: true, angleDeg: 45.0, azimuthDeg: 0.0);

        // Rolling +90 deg about +X sends +Y (0) -> +Z (90).
        EndProfile rolled90 = EndProfileMath.RollAxial(uSloped, 90.0);
        Assert.Equal(20.0, rolled90.At(0), 6);
        Assert.Equal(40.0, rolled90.At(90), 6);
        Assert.Equal(20.0, rolled90.At(180), 6);
        Assert.Equal(0.0, rolled90.At(270), 6);

        // Full 360 deg roll is identity.
        EndProfile rolled360 = EndProfileMath.RollAxial(rolled90, 270.0);
        for (int i = 0; i < Samples; i++)
            Assert.Equal(uSloped.At(i), rolled360.At(i), 6);

        // Constant profile remains Constant.
        Assert.Same(EndProfile.Constant, EndProfileMath.RollAxial(EndProfile.Constant, 90.0));
        Assert.Same(EndProfile.Constant, EndProfileMath.ToCanonicalStockBasis(EndProfile.Constant, 0.0));

        // Canonicalizing when thinDirectionAngleDeg = 90 deg is identity (thin already = +v = +Z).
        EndProfile canonicalAt90 = EndProfileMath.ToCanonicalStockBasis(uSloped, thinDirectionAngleDeg: 90.0);
        for (int i = 0; i < Samples; i++)
            Assert.Equal(uSloped.At(i), canonicalAt90.At(i), 6);

        // Canonicalizing when thinDirectionAngleDeg = 0 deg (thin = +u) maps +u to +Z (90 deg stock).
        EndProfile canonicalAt0 = EndProfileMath.ToCanonicalStockBasis(uSloped, thinDirectionAngleDeg: 0.0);
        Assert.Equal(40.0, canonicalAt0.At(90), 6);
        Assert.Equal(0.0, canonicalAt0.At(270), 6);
    }

    [Fact]
    public void StockFrameBuilder_and_PlacementTransform_produce_proper_rolled_and_flipped_transforms()
    {
        RigidTransform3D p = PlacementTransform.StockFrame(100.0, 500.0, isReversed: true, rollDegrees: 90.0);
        // Roll +90 then flip 180 about +Z: X'=-X, Y'=Z, Z'=Y; Tx = 600.
        var (px, py, pz) = p.ApplyTo(0, 10, 20);
        Assert.Equal(600.0, px, 6);
        Assert.Equal(20.0, py, 6);
        Assert.Equal(10.0, pz, 6);

        RigidTransform3D frame = StockFrameBuilder.Build(
            axis: (1, 0, 0),
            sectionU: (0, 1, 0),
            sectionV: (0, 0, 1),
            thinDirectionAngleDeg: 90.0,
            stationMinMm: 10.0,
            startMm: 100.0,
            reversed: true,
            stationMaxMm: 510.0,
            rollDegrees: 90.0);

        double det = frame.M11 * (frame.M22 * frame.M33 - frame.M23 * frame.M32)
                     - frame.M12 * (frame.M21 * frame.M33 - frame.M23 * frame.M31)
                     + frame.M13 * (frame.M21 * frame.M32 - frame.M22 * frame.M31);
        Assert.Equal(1.0, det, 9);
        Assert.Equal(610.0, frame.TxMm, 9);
        Assert.Equal((100.0, 0.0, 0.0), frame.ApplyTo(510.0, 0, 0));
    }

    [Fact]
    public void Stock1_and_Stock2_workbench_scenario_starts_square_and_chains_4_shared_cuts()
    {
        // Exact lengths & end types from the user's 40x40x4 workbench screenshot:
        // Stock 1 receives P2(1840), P6(1760), P3(1320), P7(500), P1(260) -> sum = 5680 + gaps <= 6000.
        // Stock 2 receives P4(1040), P5(960).
        EndProfile miterL = PlanarMiter(isLeft: true, angleDeg: 45.0, azimuthDeg: 0.0);
        EndProfile miterR = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 0.0);
        EndProfile miterROpp = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 180.0);

        ImportedPartDefinition p1 = SquarePart("P1", 260, new SquareEndCut(), new SquareEndCut(), EndProfile.Constant, EndProfile.Constant);
        ImportedPartDefinition p2 = SquarePart("P2", 1840, new SimpleEndCut(45.0), new SimpleEndCut(45.0), miterL, miterROpp);
        ImportedPartDefinition p3 = SquarePart("P3", 1320, new SquareEndCut(), new SimpleEndCut(45.0), EndProfile.Constant, miterR);
        ImportedPartDefinition p4 = SquarePart("P4", 1040, new SimpleEndCut(45.0), new SimpleEndCut(45.0), miterL, miterROpp);
        ImportedPartDefinition p5 = SquarePart("P5", 960, new SquareEndCut(), new SquareEndCut(), EndProfile.Constant, EndProfile.Constant);
        ImportedPartDefinition p6 = SquarePart("P6", 1760, new SquareEndCut(), new SquareEndCut(), EndProfile.Constant, EndProfile.Constant);
        ImportedPartDefinition p7 = SquarePart("P7", 500, new SquareEndCut(), new SimpleEndCut(45.0), EndProfile.Constant, miterR);

        Job job = CreateSquareJob(
            new[]
            {
                new PartRequest(p1, 1),
                new PartRequest(p2, 1),
                new PartRequest(p3, 1),
                new PartRequest(p4, 1),
                new PartRequest(p5, 1),
                new PartRequest(p6, 1),
                new PartRequest(p7, 1),
            },
            stockLengthMm: 6000,
            startGapMm: 3,
            interPartGapMm: 3,
            kerfMm: 2,
            allowCommonCuts: true,
            rightClampDeadzoneMm: 250);

        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.BestFitDecreasing });

        Assert.True(outcome.IsSuccess);
        Assert.Equal(2, outcome.Result!.Stocks.Length);

        var defs = job.Requests.ToDictionary(r => r.Definition.Id, r => r.Definition);

        // Verify Stock 1: starts Square, 4 shared cuts (every boundary mated!), ends Square.
        StockResult stock1 = outcome.Result.Stocks[0];
        Placement[] s1 = stock1.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(5, s1.Length);
        Assert.Equal(4, s1.Count(p => p.CommonCut is not null));

        var s1FirstDef = defs[job.Instances.Single(i => i.Id == s1[0].InstanceId).DefinitionId];
        (EndCut s1FirstLeft, _, _, _) = EndProfileMath.TransformEnds(
            s1FirstDef.LeftEnd, s1FirstDef.RightEnd, s1FirstDef.LeftProfile, s1FirstDef.RightProfile,
            s1[0].IsReversed, s1[0].RollDegrees);
        Assert.IsType<SquareEndCut>(s1FirstLeft);

        var s1LastDef = defs[job.Instances.Single(i => i.Id == s1[^1].InstanceId).DefinitionId];
        (_, EndCut s1LastRight, _, _) = EndProfileMath.TransformEnds(
            s1LastDef.LeftEnd, s1LastDef.RightEnd, s1LastDef.LeftProfile, s1LastDef.RightProfile,
            s1[^1].IsReversed, s1[^1].RollDegrees);
        Assert.IsType<SquareEndCut>(s1LastRight);

        // Verify P2 is nested between P3 and P7 (in either direction) sharing both 45-deg miters!
        int p2Index = Array.FindIndex(s1, p => p.InstanceId.Value.StartsWith("P2#", StringComparison.Ordinal));
        Assert.InRange(p2Index, 1, s1.Length - 2);
        string[] p2Neighbors = { s1[p2Index - 1].InstanceId.Value[..2], s1[p2Index + 1].InstanceId.Value[..2] };
        Assert.Contains("P3", p2Neighbors);
        Assert.Contains("P7", p2Neighbors);

        // Verify Stock 2: P5 [Sq|Sq] comes FIRST, P4 [45|45] comes SECOND (bar starts Square!).
        StockResult stock2 = outcome.Result.Stocks[1];
        Placement[] s2 = stock2.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(2, s2.Length);
        Assert.StartsWith("P5#", s2[0].InstanceId.Value, StringComparison.Ordinal);
        Assert.StartsWith("P4#", s2[1].InstanceId.Value, StringComparison.Ordinal);

        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Square_tube_with_perpendicular_45deg_miter_planes_rolls_90_or_270_to_mate()
    {
        // Part A: [Sq | 45° along Y (0 deg)]
        // Part B: [45° along Z (90 deg) | Sq] — needs 90 or 270 roll to align with Part A's right miter plane.
        EndProfile rightAlongY = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 0.0);
        EndProfile leftAlongZ = PlanarMiter(isLeft: true, angleDeg: 45.0, azimuthDeg: 90.0);

        ImportedPartDefinition a = SquarePart("A", 500, new SquareEndCut(), new SimpleEndCut(45.0), EndProfile.Constant, rightAlongY);
        ImportedPartDefinition b = SquarePart("B", 400, new SimpleEndCut(45.0), new SquareEndCut(), leftAlongZ, EndProfile.Constant);

        Job job = CreateSquareJob(new[] { new PartRequest(a, 1), new PartRequest(b, 1) }, kerfMm: 2.0, interPartGapMm: 3.0);
        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();

        Assert.StartsWith("A#", ordered[0].InstanceId.Value, StringComparison.Ordinal);
        Assert.StartsWith("B#", ordered[1].InstanceId.Value, StringComparison.Ordinal);
        Assert.NotNull(ordered[1].CommonCut);
        Assert.True(
            ordered[0].RollDegrees is 90.0 or 270.0 || ordered[1].RollDegrees is 90.0 or 270.0,
            $"Expected a 90° or 270° roll for perpendicular square miter, got ({ordered[0].RollDegrees}°, {ordered[1].RollDegrees}°)");

        // Miter overlap recovered (< 500 + 3).
        Assert.True(ordered[1].StartXMm < 465.0, $"Expected miter overlap recovery, got StartXMm={ordered[1].StartXMm}");
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Rectangular_60x40_tube_restricts_roll_to_0_or_180_and_never_rolls_90()
    {
        // Part A: wide=60, thin=40, miter sloped along Z (azimuth 90, narrow flare 40).
        // Part B: miter sloped along Y (azimuth 0, wide flare 60).
        // Rolling 90 deg is illegal on non-square 60x40 tubes (wide face must stay horizontal).
        var identity = new CrossSectionIdentity(
            SectionShape.RectangularTube,
            new TubeProfileDimensions(60m, 40m, 4m),
            new ContourProof.Closed(TestSupport.RectContour));

        EndProfile rightZ = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 90.0, radiusMm: 20.0);
        EndProfile leftY = PlanarMiter(isLeft: true, angleDeg: 45.0, azimuthDeg: 0.0, radiusMm: 30.0);

        var a = new ImportedPartDefinition(
            new PartDefinitionId("RA"), "RA", "ra.step",
            TestSupport.Verified(SectionShape.RectangularTube, 60m, 40m, 4m),
            new SquareEndCut(), new SimpleEndCut(45.0),
            new ContourProof.Closed(TestSupport.RectContour),
            500, EndProfile.Constant, rightZ);
        var b = new ImportedPartDefinition(
            new PartDefinitionId("RB"), "RB", "rb.step",
            TestSupport.Verified(SectionShape.RectangularTube, 60m, 40m, 4m),
            new SimpleEndCut(45.0), new SquareEndCut(),
            new ContourProof.Closed(TestSupport.RectContour),
            400, leftY, EndProfile.Constant);

        var job = Job.Create(
            new JobId("RECT-JOB"),
            identity,
            new JobSettings(6000, 0, 3, 0, allowCommonCuts: true, kerfMm: 2),
            new[] { new PartRequest(a, 1), new PartRequest(b, 1) });

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);

        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.All(ordered, p => Assert.True(p.RollDegrees is 0.0 or 180.0));
        Assert.Null(ordered[1].CommonCut);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Round_pipe_mates_arbitrary_azimuth_miters_by_rolling()
    {
        var pipeContour = TestSupport.ContourPipe269;
        var identity = new CrossSectionIdentity(
            SectionShape.RoundPipe,
            new PipeProfileDimensions(32m, 2m),
            new ContourProof.Closed(pipeContour));

        EndProfile right0 = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 0.0, radiusMm: 16.0);
        EndProfile left37 = PlanarMiter(isLeft: true, angleDeg: 45.0, azimuthDeg: 37.0, radiusMm: 16.0);

        var a = new ImportedPartDefinition(
            new PartDefinitionId("PA"), "PA", "pa.step",
            TestSupport.VerifiedPipe(32m, 2m),
            new SquareEndCut(), new SimpleEndCut(45.0),
            new ContourProof.Closed(pipeContour),
            500, EndProfile.Constant, right0);
        var b = new ImportedPartDefinition(
            new PartDefinitionId("PB"), "PB", "pb.step",
            TestSupport.VerifiedPipe(32m, 2m),
            new SimpleEndCut(45.0), new SquareEndCut(),
            new ContourProof.Closed(pipeContour),
            400, left37, EndProfile.Constant);

        var job = Job.Create(
            new JobId("PIPE-ROLL"),
            identity,
            new JobSettings(6000, 0, 3, 0, allowCommonCuts: true, kerfMm: 2),
            new[] { new PartRequest(a, 1), new PartRequest(b, 1) });

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);

        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.NotNull(ordered[1].CommonCut);
        Assert.True(ordered[1].StartXMm < 500.0);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Chiral_angle_profile_never_flips_or_rolls()
    {
        EndProfile left = PlanarMiter(isLeft: true, angleDeg: 45.0, azimuthDeg: 0.0);
        EndProfile rightOpp = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 180.0);

        var identity = new CrossSectionIdentity(
            SectionShape.Angle,
            new OpenProfileDimensions(110m, 110m, null, 9m, 0m, 101m),
            new ContourProof.Open(TestSupport.L110x110x9OpenContour));

        var angle = new ImportedPartDefinition(
            new PartDefinitionId("L"), "L", "l.step",
            TestSupport.VerifiedOpen(SectionShape.Angle, 110m, 110m, null, 9m, 0m, 101m),
            new SimpleEndCut(45.0), new SimpleEndCut(45.0),
            new ContourProof.Open(TestSupport.L110x110x9OpenContour),
            500, left, rightOpp);

        var job = Job.Create(
            new JobId("ANGLE-SEQ"),
            identity,
            new JobSettings(6000, 0, 3, 0, allowCommonCuts: true, kerfMm: 2),
            new[] { new PartRequest(angle, 2) });

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Assert.All(stock.Placements, p =>
        {
            Assert.False(p.IsReversed);
            Assert.Equal(0.0, p.RollDegrees);
        });
        Assert.Null(stock.Placements[1].CommonCut);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Bar_with_14_parts_sequences_fast_deterministically_and_passes_validator()
    {
        EndProfile miterL = PlanarMiter(isLeft: true, angleDeg: 45.0, azimuthDeg: 0.0);
        EndProfile miterR = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 0.0);

        ImportedPartDefinition miter45 = SquarePart("M45", 300, new SimpleEndCut(45.0), new SimpleEndCut(45.0), miterL, miterR);
        ImportedPartDefinition sq = SquarePart("SQ", 300, new SquareEndCut(), new SquareEndCut(), EndProfile.Constant, EndProfile.Constant);
        ImportedPartDefinition half = SquarePart("HALF", 300, new SquareEndCut(), new SimpleEndCut(45.0), EndProfile.Constant, miterR);

        Job job = CreateSquareJob(
            new[]
            {
                new PartRequest(miter45, 5),
                new PartRequest(sq, 5),
                new PartRequest(half, 4),
            },
            stockLengthMm: 6000,
            allowCommonCuts: true);

        var sw = Stopwatch.StartNew();
        NestOutcome first = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        sw.Stop();
        NestOutcome second = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(first.IsSuccess);
        StockResult stock = Assert.Single(first.Result!.Stocks);
        Assert.Equal(14, stock.Placements.Length);
        Assert.True(sw.ElapsedMilliseconds < 500, $"Expected fast sequencing on 14-part bar, took {sw.ElapsedMilliseconds} ms");
        Assert.Empty(NestPlanValidator.Validate(job, first.Result));

        // Starts square on first part and deterministic across runs.
        Placement[] s1 = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Placement[] s2 = second.Result!.Stocks[0].Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(s1.Select(p => (p.InstanceId, p.StartXMm, p.IsReversed, p.RollDegrees)),
                     s2.Select(p => (p.InstanceId, p.StartXMm, p.IsReversed, p.RollDegrees)));
    }
}
