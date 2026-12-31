using Argent.Domain;

namespace Argent.Domain.Tests;

public class CopeCommonCutTests
{
    private const int Samples = 360;

    private static readonly ComplexEndCut TwoRegionCope = new(new[]
    {
        new CutFaceRegion(35.0, 120.0),
        new CutFaceRegion(55.0, 140.0),
    });

    /// <summary>
    /// Builds a 360-sample sinusoidal saddle profile:
    /// right end <c>R(θ) = -depth * sin²(θ - az)</c> in <c>[-depth, 0]</c>;
    /// left end <c>L(θ) = +depth * sin²(θ - az)</c> in <c>[0, +depth]</c>.
    /// Two identical sinusoidal saddles become complementary when rolled by 90°/270°:
    /// <c>R(θ) - L(θ - 90°) = -depth * (sin² + cos²) = -depth</c> everywhere.
    /// </summary>
    private static EndProfile SinusoidalSaddle(bool isLeft, double depthMm, double azimuthDeg = 0.0)
    {
        double azRad = azimuthDeg * Math.PI / 180.0;
        var samples = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double th = 2.0 * Math.PI * i / Samples - azRad;
            double s = Math.Sin(th);
            double offset = depthMm * s * s;
            samples[i] = isLeft ? offset : -offset;
        }

        return EndProfile.FromSamples(samples);
    }

    /// <summary>
    /// Builds a true complementary concave/convex cylindrical cope pair from the cut curve
    /// <c>f(θ) = depth * |cos(θ - az)|</c>:
    /// concave right end <c>R(θ) = f(θ) - depth</c> in <c>[-depth, 0]</c>;
    /// convex left end <c>L(θ) = f(θ)</c> in <c>[0, +depth]</c>.
    /// When aligned, <c>R(θ) - L(θ) = -depth</c> identically at every θ.
    /// </summary>
    private static EndProfile ConcaveCopeRight(double depthMm, double azimuthDeg = 0.0)
    {
        double azRad = azimuthDeg * Math.PI / 180.0;
        var samples = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double th = 2.0 * Math.PI * i / Samples - azRad;
            samples[i] = depthMm * Math.Abs(Math.Cos(th)) - depthMm;
        }

        return EndProfile.FromSamples(samples);
    }

    private static EndProfile ConvexCopeLeft(double depthMm, double azimuthDeg = 0.0)
    {
        double azRad = azimuthDeg * Math.PI / 180.0;
        var samples = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double th = 2.0 * Math.PI * i / Samples - azRad;
            samples[i] = depthMm * Math.Abs(Math.Cos(th));
        }

        return EndProfile.FromSamples(samples);
    }

    private static EndProfile ConcaveCopeLeft(double depthMm, double azimuthDeg = 0.0)
    {
        double azRad = azimuthDeg * Math.PI / 180.0;
        var samples = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double th = 2.0 * Math.PI * i / Samples - azRad;
            samples[i] = depthMm * (1.0 - Math.Abs(Math.Cos(th)));
        }

        return EndProfile.FromSamples(samples);
    }

    private static ImportedPartDefinition PipePart(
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
            TestSupport.VerifiedPipe(32m, 2m),
            leftEnd,
            rightEnd,
            new ContourProof.Closed(TestSupport.ContourPipe269),
            lengthMm,
            leftProfile,
            rightProfile);

    private static Job CreatePipeJob(
        IEnumerable<PartRequest> requests,
        double stockLengthMm = 6000,
        double startGapMm = 0,
        double interPartGapMm = 3,
        double kerfMm = 2,
        bool allowCommonCuts = true)
    {
        var identity = new CrossSectionIdentity(
            SectionShape.RoundPipe,
            new PipeProfileDimensions(32m, 2m),
            new ContourProof.Closed(TestSupport.ContourPipe269));
        var settings = new JobSettings(
            stockLengthMm,
            startGapMm,
            interPartGapMm,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: allowCommonCuts,
            kerfMm: kerfMm);
        return Job.Create(new JobId("COPE-PIPE-JOB"), identity, settings, requests);
    }

    [Fact]
    public void TryCheckCopeMating_mates_complementary_convex_and_concave_profiles_with_exact_overlap()
    {
        const double depth = 16.0;
        const double kerf = 2.0;

        EndProfile rightConcave = ConcaveCopeRight(depth, azimuthDeg: 0.0);
        EndProfile leftConvex = ConvexCopeLeft(depth, azimuthDeg: 0.0);

        MiterMatingResult copeResult = EndProfileMath.TryCheckCopeMating(
            TwoRegionCope, rightConcave, TwoRegionCope, leftConvex, kerf);

        Assert.True(copeResult.CanMate);
        Assert.Equal(-depth, copeResult.ProfileAdvanceMm, 9);
        Assert.Equal(kerf, copeResult.AxialKerfMm, 9);
        Assert.Equal(0.0, copeResult.FlatnessErrorMm, 9);

        // Unified dispatcher routes cope/cope to TryCheckCopeMating identically.
        MiterMatingResult sharedResult = EndProfileMath.TryCheckSharedCutMating(
            TwoRegionCope, rightConcave, TwoRegionCope, leftConvex, kerf);
        Assert.Equal(copeResult, sharedResult);

        // Miter checker must reject ComplexEndCut.
        MiterMatingResult miterResult = EndProfileMath.TryCheckMiterMating(
            TwoRegionCope, rightConcave, TwoRegionCope, leftConvex, kerf);
        Assert.False(miterResult.CanMate);
    }

    [Fact]
    public void Identical_90deg_symmetric_pipe_saddles_discover_90_or_270_cyclic_roll_and_share_cut()
    {
        const double depth = 12.0;
        const double kerf = 2.0;

        EndProfile saddleLeft = SinusoidalSaddle(isLeft: true, depthMm: depth, azimuthDeg: 0.0);
        EndProfile saddleRight = SinusoidalSaddle(isLeft: false, depthMm: depth, azimuthDeg: 0.0);

        // At roll = 0°, identical saddles do NOT mate (valley faces valley, flatness = 2*depth).
        MiterMatingResult unrolled = EndProfileMath.TryCheckCopeMating(
            TwoRegionCope, saddleRight, TwoRegionCope, saddleLeft, kerf);
        Assert.False(unrolled.CanMate);
        Assert.Equal(2.0 * depth, unrolled.FlatnessErrorMm, 6);

        // FindBestCopeMating over RoundPipe orientations discovers exact 90° cyclic roll.
        var roundAllowed = EndProfileMath.AllowedOrientations(
            SectionShape.RoundPipe, new PipeProfileDimensions(32m, 2m));
        MiterMatingSearchResult search = EndProfileMath.FindBestCopeMating(
            TwoRegionCope, saddleRight,
            TwoRegionCope, saddleLeft,
            new SquareEndCut(), EndProfile.Constant,
            roundAllowed, kerf);

        Assert.True(search.Mating.CanMate);
        Assert.False(search.RightOrientation.IsReversed);
        Assert.Equal(90.0, search.RightOrientation.NormalizedRollDegrees, 6);
        Assert.Equal(-depth, search.Mating.ProfileAdvanceMm, 6);
        Assert.Equal(kerf, search.Mating.AxialKerfMm, 6);
        Assert.True(search.Mating.FlatnessErrorMm <= 1e-6);

        // End-to-end through Nester (BarSequencer + CommonCutMerger + NestPlanValidator).
        ImportedPartDefinition pipeA = PipePart("PA", 500.0, new SquareEndCut(), TwoRegionCope, EndProfile.Constant, saddleRight);
        ImportedPartDefinition pipeB = PipePart("PB", 400.0, TwoRegionCope, new SquareEndCut(), saddleLeft, EndProfile.Constant);

        Job job = CreatePipeJob(new[] { new PartRequest(pipeA, 1), new PartRequest(pipeB, 1) }, kerfMm: kerf, interPartGapMm: 3.0);
        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess, outcome.UnsupportedReason);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(2, ordered.Length);
        Assert.NotNull(ordered[1].CommonCut);
        Assert.Equal(ordered[0].InstanceId, ordered[1].CommonCut!.PartnerId);
        Assert.True(
            ordered[0].RollDegrees is 90.0 or 270.0 || ordered[1].RollDegrees is 90.0 or 270.0,
            $"Expected 90° or 270° cyclic roll discovery, got ({ordered[0].RollDegrees}°, {ordered[1].RollDegrees}°)");

        // Exact station advance: prevEnd - depth + kerfMm.
        double expectedStart = 500.0 - depth + kerf;
        Assert.Equal(expectedStart, ordered[1].StartXMm, 6);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Complementary_pipe_copes_at_arbitrary_azimuth_discover_exact_non_cardinal_roll()
    {
        const double depth = 14.0;
        const double kerf = 2.0;

        EndProfile rightConcave0 = ConcaveCopeRight(depth, azimuthDeg: 0.0);
        EndProfile leftConvex37 = ConvexCopeLeft(depth, azimuthDeg: 37.0);

        ImportedPartDefinition pipeA = PipePart("PA", 500.0, new SquareEndCut(), TwoRegionCope, EndProfile.Constant, rightConcave0);
        ImportedPartDefinition pipeB = PipePart("PB", 400.0, TwoRegionCope, new SquareEndCut(), leftConvex37, EndProfile.Constant);

        Job job = CreatePipeJob(new[] { new PartRequest(pipeA, 1), new PartRequest(pipeB, 1) }, kerfMm: kerf, interPartGapMm: 3.0);
        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess, outcome.UnsupportedReason);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();

        Assert.NotNull(ordered[1].CommonCut);
        Assert.Equal(500.0 - depth + kerf, ordered[1].StartXMm, 6);
        Assert.True(
            ordered[1].RollDegrees is 323.0 or 143.0,
            $"Expected 323° or 143° cyclic roll to align 37° cope with 0° mate, got {ordered[1].RollDegrees}°");
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));

        // Standalone CommonCutMerger.Merge also picks the exact optimal roll angle (not an off-by-1° angle).
        var roundAllowed = EndProfileMath.AllowedOrientations(
            SectionShape.RoundPipe, new PipeProfileDimensions(32m, 2m));
        var aId = new PartInstanceId("PA#1");
        var bId = new PartInstanceId("PB#1");
        var ends = new Dictionary<PartInstanceId, (EndCut, EndCut, EndProfile, EndProfile, IReadOnlyList<PartAxialOrientation>)>
        {
            [aId] = (new SquareEndCut(), TwoRegionCope, EndProfile.Constant, rightConcave0, roundAllowed),
            [bId] = (TwoRegionCope, new SquareEndCut(), leftConvex37, EndProfile.Constant, roundAllowed),
        };
        var merged = CommonCutMerger.Merge(
            new[] { new MergeSlot(aId, 0, 500), new MergeSlot(bId, 505, 400) },
            ends, kerfMm: kerf, startGapMm: 0);

        Assert.NotNull(merged[1].CommonCut);
        Assert.True(
            merged[1].RollDegrees is 143.0 or 323.0,
            $"Expected exact optimal roll 143° or 323° from standalone CommonCutMerger, got {merged[1].RollDegrees}°");
        Assert.Equal(500.0 - depth + kerf, merged[1].StartMm, 6);
    }

    [Fact]
    public void Shaped_square_tube_and_IBeam_complementary_copes_mate_only_within_legal_discrete_orientations()
    {
        const double depth = 12.0;
        const double kerf = 2.0;

        // 1. Square 40x40x4 tube: right concave at 0°, left convex at 90° -> rolls 90° or 270°.
        var sqIdentity = new CrossSectionIdentity(
            SectionShape.RectangularTube,
            new TubeProfileDimensions(40m, 40m, 4m),
            new ContourProof.Closed(TestSupport.SqContour));
        var sqA = new ImportedPartDefinition(
            new PartDefinitionId("SQA"), "SQA", "sqa.step",
            TestSupport.Verified(SectionShape.RectangularTube, 40m, 40m, 4m),
            new SquareEndCut(), TwoRegionCope,
            new ContourProof.Closed(TestSupport.SqContour),
            500.0, EndProfile.Constant, ConcaveCopeRight(depth, azimuthDeg: 0.0));
        var sqB = new ImportedPartDefinition(
            new PartDefinitionId("SQB"), "SQB", "sqb.step",
            TestSupport.Verified(SectionShape.RectangularTube, 40m, 40m, 4m),
            TwoRegionCope, new SquareEndCut(),
            new ContourProof.Closed(TestSupport.SqContour),
            400.0, ConvexCopeLeft(depth, azimuthDeg: 90.0), EndProfile.Constant);

        var sqJob = Job.Create(
            new JobId("SQ-COPE"),
            sqIdentity,
            new JobSettings(6000, 0, 3, 0, allowCommonCuts: true, kerfMm: kerf),
            new[] { new PartRequest(sqA, 1), new PartRequest(sqB, 1) });
        NestOutcome sqOutcome = Nester.Nest(sqJob);
        Assert.True(sqOutcome.IsSuccess);
        Placement[] sqPlaced = Assert.Single(sqOutcome.Result!.Stocks).Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.NotNull(sqPlaced[1].CommonCut);
        Assert.True(
            sqPlaced[0].RollDegrees is 90.0 or 270.0 || sqPlaced[1].RollDegrees is 90.0 or 270.0,
            $"Expected 90° or 270° roll on square tube cope, got ({sqPlaced[0].RollDegrees}°, {sqPlaced[1].RollDegrees}°)");
        Assert.Equal(500.0 - depth + kerf, sqPlaced[1].StartXMm, 6);
        Assert.Empty(NestPlanValidator.Validate(sqJob, sqOutcome.Result));

        // 2. I-beam (HE100A): legal orientations are 0°/180° + Z-flip (never 90°/270°).
        // Asymmetric single-lobe cope: right = -depth*(1 - cos(θ))/2, left = +depth*(1 - cos(θ))/2.
        // At 0° they do not mate; rolling 180° shifts cos(θ) -> -cos(θ), making them complementary!
        var iRight = EndProfile.FromSamples(Enumerable.Range(0, Samples)
            .Select(i => -depth * 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / Samples))));
        var iLeft = EndProfile.FromSamples(Enumerable.Range(0, Samples)
            .Select(i => depth * 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / Samples))));

        var iDims = new OpenProfileDimensions(96m, 100m, 5m, 8m, 0m, 80m);
        var iIdentity = new CrossSectionIdentity(
            SectionShape.IBeam, iDims, new ContourProof.Open(TestSupport.C80x8OpenContour));
        var iA = new ImportedPartDefinition(
            new PartDefinitionId("IA"), "IA", "ia.step",
            TestSupport.VerifiedOpen(SectionShape.IBeam, 96m, 100m, 5m, 8m, 0m, 80m),
            new SquareEndCut(), TwoRegionCope,
            new ContourProof.Open(TestSupport.C80x8OpenContour),
            600.0, EndProfile.Constant, iRight);
        var iB = new ImportedPartDefinition(
            new PartDefinitionId("IB"), "IB", "ib.step",
            TestSupport.VerifiedOpen(SectionShape.IBeam, 96m, 100m, 5m, 8m, 0m, 80m),
            TwoRegionCope, new SquareEndCut(),
            new ContourProof.Open(TestSupport.C80x8OpenContour),
            500.0, iLeft, EndProfile.Constant);

        var iJob = Job.Create(
            new JobId("IBEAM-COPE"),
            iIdentity,
            new JobSettings(6000, 0, 3, 0, allowCommonCuts: true, kerfMm: kerf),
            new[] { new PartRequest(iA, 1), new PartRequest(iB, 1) });
        NestOutcome iOutcome = Nester.Nest(iJob);
        Assert.True(iOutcome.IsSuccess);
        Placement[] iPlaced = Assert.Single(iOutcome.Result!.Stocks).Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.NotNull(iPlaced[1].CommonCut);
        Assert.All(iPlaced, p => Assert.True(p.RollDegrees is 0.0 or 180.0));
        Assert.True(
            iPlaced[0].RollDegrees == 180.0 || iPlaced[1].RollDegrees == 180.0,
            $"Expected 180° roll on I-beam cope, got ({iPlaced[0].RollDegrees}°, {iPlaced[1].RollDegrees}°)");
        Assert.Equal(600.0 - depth + kerf, iPlaced[1].StartXMm, 6);
        Assert.Empty(NestPlanValidator.Validate(iJob, iOutcome.Result));
    }

    [Fact]
    public void Asymmetric_or_mismatching_copes_are_strictly_rejected()
    {
        const double kerf = 2.0;

        // 1. Different cope depths (16 mm vs 10 mm) fail flatness tolerance.
        MiterMatingResult diffDepth = EndProfileMath.TryCheckCopeMating(
            TwoRegionCope, ConcaveCopeRight(16.0), TwoRegionCope, ConvexCopeLeft(10.0), kerf);
        Assert.False(diffDepth.CanMate);
        Assert.Equal(6.0, diffDepth.FlatnessErrorMm, 6);

        // 2. Two identical sharp equal-diameter saddles cannot share a single cut even when rolled 90°
        // (|cos θ| + |sin θ| varies between 1 and sqrt(2), so flatness = 16*(sqrt(2)-1) ≈ 6.627 mm > 0.5 mm).
        var roundAllowed = EndProfileMath.AllowedOrientations(
            SectionShape.RoundPipe, new PipeProfileDimensions(32m, 2m));
        EndProfile sharpRight = ConcaveCopeRight(16.0);
        EndProfile sharpLeft = ConcaveCopeLeft(16.0);

        MiterMatingSearchResult sharpSearch = EndProfileMath.FindBestCopeMating(
            TwoRegionCope, sharpRight,
            TwoRegionCope, sharpLeft,
            new SquareEndCut(), EndProfile.Constant,
            roundAllowed, kerf);
        Assert.False(sharpSearch.Mating.CanMate);

        // End-to-end in Nester: non-complementary copes remain two SEPARATE cuts (no common cut), but the
        // nester rolls PB 90° so its ears tuck into PA's troughs: separation = reqAdv + gap + kerf with
        // reqAdv = -(2R - sqrt(2)R) for R = 16. (Previously asserted 505 mm: the tuck was clamped away.)
        ImportedPartDefinition pipeA = PipePart("PA", 500.0, new SquareEndCut(), TwoRegionCope, EndProfile.Constant, sharpRight);
        ImportedPartDefinition pipeB = PipePart("PB", 400.0, TwoRegionCope, new SquareEndCut(), sharpLeft, EndProfile.Constant);

        Job job = CreatePipeJob(new[] { new PartRequest(pipeA, 1), new PartRequest(pipeB, 1) }, kerfMm: kerf, interPartGapMm: 3.0);
        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        Placement[] ordered = Assert.Single(outcome.Result!.Stocks).Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Null(ordered[1].CommonCut);
        double expectedTuck = -(2.0 * 16.0 - Math.Sqrt(2.0) * 16.0);
        Assert.Equal(500.0 + expectedTuck + 5.0, ordered[1].StartXMm, 2);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Unmeasured_or_constant_ComplexEndCut_ends_are_strictly_rejected_everywhere()
    {
        const double kerf = 2.0;
        EndProfile measuredRight = ConcaveCopeRight(12.0);
        EndProfile measuredLeft = ConvexCopeLeft(12.0);

        // Both constant (UNMEASURED / CONSTANT) -> rejected.
        Assert.False(EndProfileMath.TryCheckCopeMating(
            TwoRegionCope, EndProfile.Constant, TwoRegionCope, EndProfile.Constant, kerf).CanMate);
        Assert.False(EndProfileMath.TryCheckSharedCutMating(
            TwoRegionCope, EndProfile.Constant, TwoRegionCope, EndProfile.Constant, kerf).CanMate);

        // One measured, one constant -> rejected.
        Assert.False(EndProfileMath.TryCheckCopeMating(
            TwoRegionCope, measuredRight, TwoRegionCope, EndProfile.Constant, kerf).CanMate);
        Assert.False(EndProfileMath.TryCheckCopeMating(
            TwoRegionCope, EndProfile.Constant, TwoRegionCope, measuredLeft, kerf).CanMate);

        // Undersampled (< 360) profile -> rejected.
        EndProfile shortRight = EndProfile.FromSamples(Enumerable.Range(0, 180).Select(i => -10.0 * Math.Abs(Math.Cos(2 * Math.PI * i / 180.0))));
        EndProfile shortLeft = EndProfile.FromSamples(Enumerable.Range(0, 180).Select(i => 10.0 * (1.0 - Math.Abs(Math.Cos(2 * Math.PI * i / 180.0)))));
        Assert.False(EndProfileMath.TryCheckCopeMating(
            TwoRegionCope, shortRight, TwoRegionCope, shortLeft, kerf).CanMate);

        // End-to-end in Nester: UNMEASURED ComplexEndCut parts NEVER merge.
        ImportedPartDefinition unmeasuredA = PipePart("UA", 500.0, new SquareEndCut(), TwoRegionCope, EndProfile.Constant, EndProfile.Constant);
        ImportedPartDefinition unmeasuredB = PipePart("UB", 400.0, TwoRegionCope, new SquareEndCut(), EndProfile.Constant, EndProfile.Constant);
        Job job = CreatePipeJob(new[] { new PartRequest(unmeasuredA, 1), new PartRequest(unmeasuredB, 1) }, kerfMm: kerf, interPartGapMm: 3.0);

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        Placement[] ordered = Assert.Single(outcome.Result!.Stocks).Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Null(ordered[1].CommonCut);
        Assert.Equal(505.0, ordered[1].StartXMm, 6);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));

        // Independent NestPlanValidator safety gate: a forged plan claiming a shared cut on
        // UNMEASURED ComplexEndCut ends is rejected with a violation.
        var forged = new NestResult(job.Id, new[]
        {
            new StockResult(1, new[]
            {
                new Placement(job.Instances[0].Id, PlacementTransform.StockFrame(0), startXMm: 0),
                new Placement(job.Instances[1].Id, PlacementTransform.StockFrame(502),
                    new CommonCutPair(job.Instances[0].Id, PartEnd.Left, PartEnd.Right), startXMm: 502),
            }),
        });
        Assert.Contains(NestPlanValidator.Validate(job, forged),
            v => v.Contains("not compatible for a shared cut"));
    }

    [Fact]
    public void Square_plus_cope_and_miter_plus_cope_are_strictly_rejected()
    {
        const double kerf = 2.0;
        EndProfile rightConcave = ConcaveCopeRight(12.0);
        EndProfile leftConvex = ConvexCopeLeft(12.0);

        // Square + Cope -> rejected.
        Assert.False(EndProfileMath.TryCheckCopeMating(
            new SquareEndCut(), EndProfile.Constant, TwoRegionCope, leftConvex, kerf).CanMate);
        Assert.False(EndProfileMath.TryCheckSharedCutMating(
            new SquareEndCut(), EndProfile.Constant, TwoRegionCope, leftConvex, kerf).CanMate);
        Assert.False(EndProfileMath.TryCheckSharedCutMating(
            TwoRegionCope, rightConcave, new SquareEndCut(), EndProfile.Constant, kerf).CanMate);

        // Miter + Cope (even with numerically complementary profiles!) -> rejected.
        Assert.False(EndProfileMath.TryCheckCopeMating(
            new SimpleEndCut(45.0), rightConcave, TwoRegionCope, leftConvex, kerf).CanMate);
        Assert.False(EndProfileMath.TryCheckSharedCutMating(
            new SimpleEndCut(45.0), rightConcave, TwoRegionCope, leftConvex, kerf).CanMate);
        Assert.False(EndProfileMath.TryCheckSharedCutMating(
            TwoRegionCope, rightConcave, new SimpleEndCut(45.0), leftConvex, kerf).CanMate);

        // End-to-end in Nester: Miter + Cope stay separate and warning text is accurate.
        ImportedPartDefinition miterPart = PipePart("M", 500.0, new SquareEndCut(), new SimpleEndCut(45.0), EndProfile.Constant, rightConcave);
        ImportedPartDefinition copePart = PipePart("C", 400.0, TwoRegionCope, new SquareEndCut(), leftConvex, EndProfile.Constant);
        Job job = CreatePipeJob(new[] { new PartRequest(miterPart, 1), new PartRequest(copePart, 1) }, kerfMm: kerf, interPartGapMm: 3.0);

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        Placement[] ordered = Assert.Single(outcome.Result!.Stocks).Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Null(ordered[1].CommonCut);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));

        Assert.DoesNotContain(outcome.Warnings, w => w.Contains("cope shared cuts are not modelled", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(outcome.Warnings, w => w.Contains("complementary measured cope/saddle", StringComparison.OrdinalIgnoreCase));
    }
}
