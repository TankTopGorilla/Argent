using Argent.Domain;

namespace Argent.Domain.Tests;

/// <summary>
/// Unit and end-to-end nesting tests for 3D non-common-cut profile interlock ("tuck"):
/// when two facing non-square ends cannot share a single cut, the nester picks the legal
/// orientation that minimizes <see cref="EndProfileMath.RequiredProfileAdvance"/> and places
/// the right-hand part at <c>reqAdv + InterPartGap + Kerf</c> (negative when ears tuck into
/// the neighbour's troughs) while keeping two separate cuts (<c>CommonCut == null</c>).
/// </summary>
public class ProfileInterlockNestingTests
{
    private const int Samples = 360;
    private const double PipeRadiusMm = 16.0; // Ø32x2 reference pipe
    private static readonly double ExpectedFishmouthTuckMm = -(2.0 * PipeRadiusMm - Math.Sqrt(2.0) * PipeRadiusMm); // ≈ -9.372583 mm

    private static readonly ComplexEndCut FishmouthCope = new(new[]
    {
        new CutFaceRegion(45.0, 95.0),
        new CutFaceRegion(45.0, 95.0),
    });

    private static readonly CrossSectionIdentity Pipe32x2 = new(
        SectionShape.RoundPipe,
        new PipeProfileDimensions(32m, 2m),
        new ContourProof.Closed(TestSupport.ContourPipe269));

    /// <summary>
    /// Exact equal-diameter 90° fishmouth / saddle cope on a round pipe of radius <paramref name="radiusMm"/>:
    /// <c>R(θ) = R·|cos(θ − az)| − R ∈ [−R, 0]</c> and <c>L(θ) = R·(1 − |cos(θ − az)|) ∈ [0, R]</c>.
    /// Two identical saddles cannot share one cut (flatness = R·(√2 − 1) ≈ 6.63 mm &gt; 0.5 mm),
    /// but rolling the right part 90° tucks its ears into the left part's troughs with exact
    /// <c>RequiredProfileAdvance = −(2R − √2·R) ≈ −9.3726 mm</c> for R = 16 mm.
    /// </summary>
    private static EndProfile FishmouthRight(double radiusMm = PipeRadiusMm, double azimuthDeg = 0.0)
    {
        double azRad = azimuthDeg * Math.PI / 180.0;
        var samples = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double th = 2.0 * Math.PI * i / Samples - azRad;
            samples[i] = radiusMm * Math.Abs(Math.Cos(th)) - radiusMm;
        }

        return EndProfile.FromSamples(samples);
    }

    private static EndProfile FishmouthLeft(double radiusMm = PipeRadiusMm, double azimuthDeg = 0.0)
    {
        double azRad = azimuthDeg * Math.PI / 180.0;
        var samples = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double th = 2.0 * Math.PI * i / Samples - azRad;
            samples[i] = radiusMm * (1.0 - Math.Abs(Math.Cos(th)));
        }

        return EndProfile.FromSamples(samples);
    }

    private static EndProfile PlanarMiter(bool isLeft, double angleDeg, double azimuthDeg = 0.0, double radiusMm = PipeRadiusMm)
    {
        double amp = radiusMm * Math.Tan(angleDeg * Math.PI / 180.0);
        double azRad = azimuthDeg * Math.PI / 180.0;
        var samples = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double th = 2.0 * Math.PI * i / Samples - azRad;
            double offset = amp * Math.Cos(th);
            samples[i] = isLeft ? amp + offset : -amp + offset;
        }

        return EndProfile.FromSamples(samples);
    }

    private static ImportedPartDefinition PipePart(
        string id,
        double lengthMm,
        EndCut leftEnd,
        EndCut rightEnd,
        EndProfile leftProfile,
        EndProfile rightProfile,
        double? leftCleanSpanMm = null,
        double? rightCleanSpanMm = null) =>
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
            rightProfile,
            leftCleanSpanMm,
            rightCleanSpanMm);

    private static Job CreatePipeJob(
        IEnumerable<PartRequest> requests,
        double stockLengthMm = 6000,
        double startGapMm = 0,
        double interPartGapMm = 3,
        double kerfMm = 1,
        double rightClampDeadzoneMm = 0,
        double headTrimMm = 0,
        bool allowCommonCuts = true,
        bool allowClampTailRecovery = false,
        StockInventory? inventory = null)
    {
        var settings = new JobSettings(
            stockLengthMm: stockLengthMm,
            startGapMm: startGapMm,
            interPartGapMm: interPartGapMm,
            rightClampDeadzoneMm: rightClampDeadzoneMm,
            allowCommonCuts: allowCommonCuts,
            kerfMm: kerfMm,
            headTrimMm: headTrimMm,
            inventory: inventory,
            allowClampTailRecovery: allowClampTailRecovery);
        return Job.Create(new JobId("INTERLOCK-JOB"), Pipe32x2, settings, requests);
    }

    [Fact]
    public void Identical_saddle_copes_tuck_at_90_degrees_with_exact_advance_and_null_common_cut()
    {
        EndProfile leftCope = FishmouthLeft();
        EndProfile rightCope = FishmouthRight();

        // Confirm shared cut is NOT legal for identical sharp saddles.
        var roundAllowed = EndProfileMath.AllowedOrientations(Pipe32x2);
        Assert.False(EndProfileMath.FindBestSharedCutMating(
            FishmouthCope, rightCope,
            FishmouthCope, leftCope,
            FishmouthCope, rightCope,
            roundAllowed, kerfMm: 1.0).Mating.CanMate);

        // FindBestProfileInterlock discovers roll = 90° (unflipped, lowest effort) with advance ≈ -9.3726 mm.
        ProfileInterlockResult interlock = EndProfileMath.FindBestProfileInterlock(
            rightCope,
            FishmouthCope, leftCope,
            FishmouthCope, rightCope,
            roundAllowed);

        Assert.True(interlock.Found);
        Assert.False(interlock.RightOrientation.IsReversed);
        Assert.Equal(90.0, interlock.RightOrientation.NormalizedRollDegrees, 6);
        Assert.Equal(ExpectedFishmouthTuckMm, interlock.ProfileAdvanceMm, 3);
        Assert.Equal(-ExpectedFishmouthTuckMm, interlock.RecoveredMm, 3);

        // End-to-end Nester: P3 × 2 with gap = 3, kerf = 1 -> separation = -9.3726 + 4 = -5.3726 mm.
        ImportedPartDefinition p3 = PipePart("P3", 500.0, FishmouthCope, FishmouthCope, leftCope, rightCope);
        Job job = CreatePipeJob(new[] { new PartRequest(p3, 2) }, interPartGapMm: 3, kerfMm: 1, allowCommonCuts: true);
        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess, outcome.UnsupportedReason);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(2, ordered.Length);
        Assert.Null(ordered[1].CommonCut);

        double rollDelta = Math.Abs(ordered[1].RollDegrees - ordered[0].RollDegrees) % 180.0;
        Assert.Equal(90.0, rollDelta, 6);

        double actualSep = ordered[1].StartXMm - (ordered[0].StartXMm + 500.0);
        Assert.Equal(ExpectedFishmouthTuckMm + 4.0, actualSep, 3);
        Assert.True(actualSep < 0, $"Expected negative tucked separation, got {actualSep}");
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Four_identical_P3_copes_alternate_0_90_0_90_with_three_tucks()
    {
        EndProfile leftCope = FishmouthLeft();
        EndProfile rightCope = FishmouthRight();
        ImportedPartDefinition p3 = PipePart("P3", 450.0, FishmouthCope, FishmouthCope, leftCope, rightCope);

        Job job = CreatePipeJob(new[] { new PartRequest(p3, 4) }, interPartGapMm: 3, kerfMm: 1, allowCommonCuts: true);
        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess, outcome.UnsupportedReason);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(4, ordered.Length);
        Assert.All(ordered, p => Assert.Null(p.CommonCut));

        // Optimal alternating rolls minimize effort: 0°, 90°, 0°, 90° (only two rolls total).
        Assert.Equal(new[] { 0.0, 90.0, 0.0, 90.0 }, ordered.Select(p => p.RollDegrees).ToArray());
        Assert.All(ordered, p => Assert.False(p.IsReversed));

        // Every adjacent boundary realizes the full tuck separation = reqAdv + 4 mm.
        for (int i = 1; i < ordered.Length; i++)
        {
            double sep = ordered[i].StartXMm - (ordered[i - 1].StartXMm + 450.0);
            Assert.Equal(ExpectedFishmouthTuckMm + 4.0, sep, 3);
        }

        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Shared_miter_common_cut_always_beats_profile_tuck_on_mixed_bar()
    {
        EndProfile leftCope = FishmouthLeft();
        EndProfile rightCope = FishmouthRight();
        EndProfile miterL = PlanarMiter(isLeft: true, angleDeg: 45.0, azimuthDeg: 0.0);
        EndProfile miterR = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 0.0);

        ImportedPartDefinition p1 = PipePart("P1", 600.0, new SimpleEndCut(45), new SimpleEndCut(45), miterL, miterR);
        ImportedPartDefinition p2 = PipePart("P2", 550.0, new SimpleEndCut(45), new SimpleEndCut(45), miterL, miterR);
        ImportedPartDefinition p3 = PipePart("P3", 450.0, FishmouthCope, FishmouthCope, leftCope, rightCope);

        Job job = CreatePipeJob(
            new[] { new PartRequest(p1, 2), new PartRequest(p2, 1), new PartRequest(p3, 2) },
            interPartGapMm: 3, kerfMm: 1, allowCommonCuts: true);
        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess, outcome.UnsupportedReason);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(5, ordered.Length);

        // Both miter boundaries (3 miter parts -> 2 shared cuts) MUST be common cuts!
        Assert.Equal(2, ordered.Count(p => p.CommonCut is not null));
        // Neither P3 placement shares a cut.
        Assert.All(ordered.Where(p => p.InstanceId.Value.StartsWith("P3", StringComparison.Ordinal)),
            p => Assert.Null(p.CommonCut));

        // The two P3 parts are placed adjacent and tucked with 90° relative roll.
        Placement[] p3Placed = ordered.Where(p => p.InstanceId.Value.StartsWith("P3", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, p3Placed.Length);
        int idx0 = Array.IndexOf(ordered, p3Placed[0]);
        int idx1 = Array.IndexOf(ordered, p3Placed[1]);
        Assert.Equal(idx0 + 1, idx1);
        double p3Sep = p3Placed[1].StartXMm - (p3Placed[0].StartXMm + 450.0);
        Assert.Equal(ExpectedFishmouthTuckMm + 4.0, p3Sep, 3);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void CommonCuts_false_still_tucks_non_common_cut_copes()
    {
        EndProfile leftCope = FishmouthLeft();
        EndProfile rightCope = FishmouthRight();
        ImportedPartDefinition p3 = PipePart("P3", 500.0, FishmouthCope, FishmouthCope, leftCope, rightCope);

        Job job = CreatePipeJob(new[] { new PartRequest(p3, 3) }, interPartGapMm: 3, kerfMm: 1, allowCommonCuts: false);
        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess, outcome.UnsupportedReason);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(3, ordered.Length);
        Assert.All(ordered, p => Assert.Null(p.CommonCut));
        Assert.Equal(new[] { 0.0, 90.0, 0.0 }, ordered.Select(p => p.RollDegrees).ToArray());

        for (int i = 1; i < ordered.Length; i++)
        {
            double sep = ordered[i].StartXMm - (ordered[i - 1].StartXMm + 500.0);
            Assert.Equal(ExpectedFishmouthTuckMm + 4.0, sep, 3);
        }

        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Effort_tie_break_prefers_no_roll_when_tuck_saving_differs_by_less_than_0_05mm()
    {
        // Construct a near-symmetric saddle where rolling 90° improves reqAdv by only 0.02 mm (< 0.05 mm).
        // Right end: constant -10 mm; Left end: 10 mm with a tiny 0.02 mm dip near θ = 0 vs θ = 90.
        // Better: two profiles where roll 0° gives reqAdv = -10.00 mm and roll 90° gives reqAdv = -10.02 mm.
        var rightSamples = new double[Samples];
        var leftSamples = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double th = 2.0 * Math.PI * i / Samples;
            // Base symmetrical wave (4-fold: invariant under 90° roll) plus tiny 0.01 mm 2-fold bias.
            double baseWave = 5.0 * Math.Cos(4.0 * th);
            double tinyBias = 0.01 * Math.Cos(2.0 * th);
            rightSamples[i] = -5.01 + baseWave - tinyBias; // in [-10.02, 0]
            leftSamples[i] = 5.01 + baseWave + tinyBias;   // in [0, 10.02]
        }

        // At roll 0°: R(θ) - L(θ) = -10.02 - 0.02*cos(2θ) => max = -10.00 mm.
        // At roll 90°: cos(4(θ-90°)) = cos(4θ), cos(2(θ-90°)) = -cos(2θ) => R(θ) - L(θ-90°) = -10.02 mm!
        // Difference = 0.02 mm < 0.05 mm -> effort tie-break MUST prefer roll 0° (EffortPenalty 0 vs 2).
        EndProfile rightProf = EndProfile.FromSamples(rightSamples);
        EndProfile leftProf = EndProfile.FromSamples(leftSamples);
        Assert.Equal(-10.00, EndProfileMath.RequiredProfileAdvance(rightProf, leftProf), 6);
        Assert.Equal(-10.02, EndProfileMath.RequiredProfileAdvance(rightProf, EndProfileMath.RollAxial(leftProf, 90)), 6);

        var roundAllowed = EndProfileMath.AllowedOrientations(Pipe32x2);
        ProfileInterlockResult best = EndProfileMath.FindBestProfileInterlock(
            rightProf,
            FishmouthCope, leftProf,
            new SquareEndCut(), EndProfile.Constant,
            roundAllowed);

        Assert.True(best.Found);
        Assert.Equal(PartAxialOrientation.Identity, best.RightOrientation);
        Assert.Equal(-10.00, best.ProfileAdvanceMm, 6);

        // End-to-end in Nester (BarSequencer DP): also stays at roll 0° (no unnecessary roll).
        // Make the profiles non-mateable for shared cuts (give left/right different cut kinds or make flatness > 0.5).
        // Here allowCommonCuts = false forces non-shared tuck evaluation.
        ImportedPartDefinition a = PipePart("A", 500.0, new SquareEndCut(), FishmouthCope, EndProfile.Constant, rightProf);
        ImportedPartDefinition b = PipePart("B", 400.0, FishmouthCope, new SquareEndCut(), leftProf, EndProfile.Constant);
        Job job = CreatePipeJob(new[] { new PartRequest(a, 1), new PartRequest(b, 1) }, interPartGapMm: 3, kerfMm: 1, allowCommonCuts: false);
        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess);
        Placement[] ordered = Assert.Single(outcome.Result!.Stocks).Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.All(ordered, p => Assert.Equal(0.0, p.RollDegrees, 6));
        Assert.All(ordered, p => Assert.False(p.IsReversed));
        Assert.Equal(500.0 - 10.00 + 4.0, ordered[1].StartXMm, 6);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Start_gap_head_trim_clamp_deadzone_and_tail_piece_invariants_are_respected_with_tucks()
    {
        EndProfile leftCope = FishmouthLeft();
        EndProfile rightCope = FishmouthRight();

        // 1. Start gap = 10, head trim = 20, kerf = 1 -> EffectiveStartMm = 31 mm.
        //    Right clamp deadzone = 150 mm on 1200 mm stock -> RightClampStartMm = 1050 mm -> usable = 1019 mm.
        //    Two 510 mm P3 copes: untucked = 510 + 4 + 510 = 1024 > 1019 (would need 2 bars);
        //    tucked = 510 + (-9.3726 + 4) + 510 = 1014.6274 <= 1019 -> fits 1 bar inside [31, 1050]!
        ImportedPartDefinition p3 = PipePart("P3", 510.0, FishmouthCope, FishmouthCope, leftCope, rightCope);
        Job windowJob = CreatePipeJob(
            new[] { new PartRequest(p3, 2) },
            stockLengthMm: 1200,
            startGapMm: 10,
            interPartGapMm: 3,
            kerfMm: 1,
            rightClampDeadzoneMm: 150,
            headTrimMm: 20,
            allowCommonCuts: true);

        NestOutcome windowOut = Nester.Nest(windowJob, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(windowOut.IsSuccess, windowOut.UnsupportedReason);
        StockResult windowStock = Assert.Single(windowOut.Result!.Stocks);
        Placement[] wOrdered = windowStock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(2, wOrdered.Length);
        Assert.Equal(31.0, wOrdered[0].StartXMm, 6);
        Assert.True(wOrdered[1].StartXMm + 510.0 <= 1050.0 + 1e-6);
        Assert.Null(wOrdered[1].CommonCut);
        Assert.Empty(NestPlanValidator.Validate(windowJob, windowOut.Result));

        // 2. Clamp tail piece with coped front end & square clean rear end behind a coped body part:
        //    Stock = 1200, deadzone = 200 -> RightClampStart = 1000.
        //    Body = 705 mm [Sq | Cope], Tail = 500 mm [Cope | Sq, clean rear = 450 >= 200].
        //    Tail flush at [700..1200]; front cut reaches 700 + 16 = 716 <= 1000 (outside clamp!).
        //    Body ends at 705, tail starts at 700 -> gap = -5.0 mm!
        //    At roll 0°, reqAdv = 0 -> needs +4 mm (fails); at roll 90°, reqAdv = -9.3726 -> needs -5.3726 <= -5.0 -> fits on 1 bar!
        ImportedPartDefinition body = PipePart("BODY", 705.0, new SquareEndCut(), FishmouthCope, EndProfile.Constant, rightCope,
            leftCleanSpanMm: 500, rightCleanSpanMm: 0);
        ImportedPartDefinition tail = PipePart("TAIL", 500.0, FishmouthCope, new SquareEndCut(), leftCope, EndProfile.Constant,
            leftCleanSpanMm: 0, rightCleanSpanMm: 450);

        Job tailJob = CreatePipeJob(
            new[] { new PartRequest(body, 1), new PartRequest(tail, 1) },
            stockLengthMm: 1200,
            startGapMm: 0,
            interPartGapMm: 3,
            kerfMm: 1,
            rightClampDeadzoneMm: 200,
            allowCommonCuts: false,
            allowClampTailRecovery: true);

        NestOutcome tailOut = Nester.Nest(tailJob, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(tailOut.IsSuccess, tailOut.UnsupportedReason);
        StockResult tailStock = Assert.Single(tailOut.Result!.Stocks);
        Placement[] tOrdered = tailStock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(2, tOrdered.Length);
        Assert.True(tOrdered[1].IsTailPiece);
        Assert.Null(tOrdered[1].CommonCut);
        Assert.Equal(700.0, tOrdered[1].StartXMm, 6);
        Assert.Equal(1200.0, tOrdered[1].StartXMm + 500.0, 6); // rear end flush at stock end
        double tailRollDelta = Math.Abs(tOrdered[1].RollDegrees - tOrdered[0].RollDegrees) % 180.0;
        Assert.Equal(90.0, tailRollDelta, 6);
        Assert.Empty(NestPlanValidator.Validate(tailJob, tailOut.Result));

        // 3. A tail piece whose front cope cut would extend INTO the right clamp deadzone must NEVER be accepted.
        //    Stock = 1200, deadzone = 200 -> RightClampStart = 1000.
        //    Short tail = 210 mm -> StartX = 990, front cope reaches 990 + 16 = 1006 > 1000 -> illegal as tail!
        ImportedPartDefinition shortTail = PipePart("STAIL", 210.0, FishmouthCope, new SquareEndCut(), leftCope, EndProfile.Constant,
            leftCleanSpanMm: 0, rightCleanSpanMm: 194);
        Job noClampIntrudeJob = CreatePipeJob(
            new[] { new PartRequest(body, 1), new PartRequest(shortTail, 1) },
            stockLengthMm: 1200,
            startGapMm: 0,
            interPartGapMm: 3,
            kerfMm: 1,
            rightClampDeadzoneMm: 200,
            allowCommonCuts: false,
            allowClampTailRecovery: true);
        NestOutcome noClampOut = Nester.Nest(noClampIntrudeJob);
        Assert.True(noClampOut.IsSuccess);
        Assert.All(noClampOut.Result!.Stocks.SelectMany(s => s.Placements), p => Assert.False(p.IsTailPiece));
        Assert.Empty(NestPlanValidator.Validate(noClampIntrudeJob, noClampOut.Result));
    }

    [Fact]
    public void NestPlanValidator_rejects_spoofed_negative_advance_and_wrong_roll()
    {
        EndProfile leftCope = FishmouthLeft();
        EndProfile rightCope = FishmouthRight();
        ImportedPartDefinition p3 = PipePart("P3", 500.0, FishmouthCope, FishmouthCope, leftCope, rightCope);
        Job job = CreatePipeJob(new[] { new PartRequest(p3, 2) }, interPartGapMm: 3, kerfMm: 1, allowCommonCuts: false);

        double tuckedStart = 500.0 + ExpectedFishmouthTuckMm + 4.0; // valid ONLY when rolled 90°!

        // 1. Forged plan: places P3#2 at the tucked station WITHOUT rolling 90° (actual reqAdv at roll 0° is 0 mm!).
        var wrongRollPlan = new NestResult(job.Id, new[]
        {
            new StockResult(1, new[]
            {
                new Placement(job.Instances[0].Id, PlacementTransform.StockFrame(0, 500, false, 0), startXMm: 0, rollDegrees: 0),
                new Placement(job.Instances[1].Id, PlacementTransform.StockFrame(tuckedStart, 500, false, 0), startXMm: tuckedStart, rollDegrees: 0),
            }, stockLengthMm: 6000),
        });
        Assert.Contains(NestPlanValidator.Validate(job, wrongRollPlan),
            v => v.Contains("gap violation", StringComparison.OrdinalIgnoreCase));

        // 2. Forged plan: rolls 90° properly, but cheats 1 mm deeper than real RequiredProfileAdvance + SeparationMm.
        double tooDeepStart = tuckedStart - 1.0;
        var tooDeepPlan = new NestResult(job.Id, new[]
        {
            new StockResult(1, new[]
            {
                new Placement(job.Instances[0].Id, PlacementTransform.StockFrame(0, 500, false, 0), startXMm: 0, rollDegrees: 0),
                new Placement(job.Instances[1].Id, PlacementTransform.StockFrame(tooDeepStart, 500, false, 90), startXMm: tooDeepStart, rollDegrees: 90),
            }, stockLengthMm: 6000),
        });
        Assert.Contains(NestPlanValidator.Validate(job, tooDeepPlan),
            v => v.Contains("gap violation", StringComparison.OrdinalIgnoreCase));

        // 3. Legitimate tucked plan at roll 90° passes with zero violations.
        var validPlan = new NestResult(job.Id, new[]
        {
            new StockResult(1, new[]
            {
                new Placement(job.Instances[0].Id, PlacementTransform.StockFrame(0, 500, false, 0), startXMm: 0, rollDegrees: 0),
                new Placement(job.Instances[1].Id, PlacementTransform.StockFrame(tuckedStart, 500, false, 90), startXMm: tuckedStart, rollDegrees: 90),
            }, stockLengthMm: 6000),
        });
        Assert.Empty(NestPlanValidator.Validate(job, validPlan));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Bar_fits_one_more_part_thanks_to_tucks_and_rescues_unplaced_on_finite_stock(bool allowCommonCuts)
    {
        // Four 500 mm P3 copes, gap = 3, kerf = 1 (SeparationMm = 4):
        //   Untucked 4 parts = 4*500 + 3*4 = 2012 mm  > 1990 mm -> TubePlan fits only 3 parts (1508 mm) on 1 bar!
        //   Tucked   4 parts = 4*500 + 3*(-9.3726 + 4) = 1983.882 mm <= 1990 mm -> ALL 4 fit on 1 bar!
        EndProfile leftCope = FishmouthLeft();
        EndProfile rightCope = FishmouthRight();
        ImportedPartDefinition p3 = PipePart("P3", 500.0, FishmouthCope, FishmouthCope, leftCope, rightCope);

        // Unlimited stock: collapses from 2 bars down to 1 bar.
        Job unlimitedJob = CreatePipeJob(
            new[] { new PartRequest(p3, 4) },
            stockLengthMm: 1990,
            interPartGapMm: 3,
            kerfMm: 1,
            allowCommonCuts: allowCommonCuts);
        NestOutcome unlimitedOut = Nester.Nest(unlimitedJob, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(unlimitedOut.IsSuccess, unlimitedOut.UnsupportedReason);
        Assert.Empty(unlimitedOut.Unplaced);
        StockResult singleBar = Assert.Single(unlimitedOut.Result!.Stocks);
        Assert.Equal(4, singleBar.Placements.Length);
        Assert.All(singleBar.Placements, p => Assert.Null(p.CommonCut));
        Assert.Empty(NestPlanValidator.Validate(unlimitedJob, unlimitedOut.Result));

        // Finite stock (1 × 1990 mm bar): rescues the 4th part that TubePlan left unplaced!
        Job finiteJob = CreatePipeJob(
            new[] { new PartRequest(p3, 4) },
            stockLengthMm: 1990,
            interPartGapMm: 3,
            kerfMm: 1,
            allowCommonCuts: allowCommonCuts,
            inventory: StockInventory.Of(new StockBatch(1990, 1)));
        NestOutcome finiteOut = Nester.Nest(finiteJob, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(finiteOut.IsSuccess, finiteOut.UnsupportedReason);
        Assert.Empty(finiteOut.Unplaced);
        StockResult rescuedBar = Assert.Single(finiteOut.Result!.Stocks);
        Assert.Equal(4, rescuedBar.Placements.Length);
        Assert.Empty(NestPlanValidator.Validate(finiteJob, finiteOut.Result));
    }

    [Fact]
    public void CommonCutMerger_preserves_tucked_slot_with_null_CommonCut_and_negative_ProfileAdvanceMm_alongside_shared_cut()
    {
        EndProfile leftCope = FishmouthLeft();
        EndProfile rightCope = FishmouthRight();
        var roundAllowed = EndProfileMath.AllowedOrientations(Pipe32x2);

        var id0 = new PartInstanceId("A#1"); // [Sq | Cope]
        var id1 = new PartInstanceId("B#1"); // [Cope | Sq] rolled 90° -> tucked into A#1
        var id2 = new PartInstanceId("C#1"); // [Sq | Sq] -> shared cut with B#1

        var ends = new Dictionary<PartInstanceId, (EndCut, EndCut, EndProfile, EndProfile, IReadOnlyList<PartAxialOrientation>)>
        {
            [id0] = (new SquareEndCut(), FishmouthCope, EndProfile.Constant, rightCope, roundAllowed),
            [id1] = (FishmouthCope, new SquareEndCut(), leftCope, EndProfile.Constant, roundAllowed),
            [id2] = (new SquareEndCut(), new SquareEndCut(), EndProfile.Constant, EndProfile.Constant, roundAllowed),
        };

        double tuckSep = ExpectedFishmouthTuckMm + 4.0; // gap=3 + kerf=1
        double s1 = 500.0 + tuckSep;
        double s2 = s1 + 400.0 + 4.0;
        var input = new[]
        {
            new MergeSlot(id0, 0.0, 500.0, RollDegrees: 0),
            new MergeSlot(id1, s1, 400.0, RollDegrees: 90),
            new MergeSlot(id2, s2, 300.0, RollDegrees: 0),
        };

        var merged = CommonCutMerger.Merge(input, ends, kerfMm: 1.0, startGapMm: 0.0);

        Assert.Equal(3, merged.Length);
        // Boundary 0->1: tucked non-shared cut preserved intact with negative ProfileAdvanceMm.
        Assert.Null(merged[1].CommonCut);
        Assert.Equal(s1, merged[1].StartMm, 6);
        Assert.Equal(90.0, merged[1].RollDegrees, 6);
        Assert.Equal(ExpectedFishmouthTuckMm, merged[1].ProfileAdvanceMm, 3);

        // Boundary 1->2: square/square shared cut still merges to kerf (1.0 mm).
        Assert.NotNull(merged[2].CommonCut);
        Assert.Equal(id1, merged[2].CommonCut!.PartnerId);
        Assert.Equal(s1 + 400.0 + 1.0, merged[2].StartMm, 6);
        Assert.Equal(0.0, merged[2].ProfileAdvanceMm, 6);
    }

    [Fact]
    public void Greedy_and_local_search_path_above_DP_limit_also_tucks_copes_optimally()
    {
        // 12 identical P3 copes (> ExactDpPartLimit = 10) exercise TrySolveGreedyAndLocalSearch.
        EndProfile leftCope = FishmouthLeft();
        EndProfile rightCope = FishmouthRight();
        ImportedPartDefinition p3 = PipePart("P3", 400.0, FishmouthCope, FishmouthCope, leftCope, rightCope);

        Job job = CreatePipeJob(new[] { new PartRequest(p3, 12) }, stockLengthMm: 6000, interPartGapMm: 3, kerfMm: 1, allowCommonCuts: true);
        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess, outcome.UnsupportedReason);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(12, ordered.Length);
        Assert.All(ordered, p => Assert.Null(p.CommonCut));

        for (int i = 1; i < ordered.Length; i++)
        {
            double sep = ordered[i].StartXMm - (ordered[i - 1].StartXMm + 400.0);
            Assert.Equal(ExpectedFishmouthTuckMm + 4.0, sep, 3);
        }

        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Arbitrary_azimuth_pipe_copes_discover_exact_non_cardinal_tuck_roll()
    {
        // Pipe A has right fishmouth at azimuth 0°; Pipe B has left fishmouth at azimuth 37°.
        // Optimal tuck aligns B's trough to A's ear: roll = (90 - 37) = 53° (or 233°), NOT any cardinal roll!
        EndProfile right0 = FishmouthRight(azimuthDeg: 0.0);
        EndProfile left37 = FishmouthLeft(azimuthDeg: 37.0);

        ImportedPartDefinition pipeA = PipePart("PA", 500.0, new SquareEndCut(), FishmouthCope, EndProfile.Constant, right0);
        ImportedPartDefinition pipeB = PipePart("PB", 400.0, FishmouthCope, new SquareEndCut(), left37, EndProfile.Constant);

        Job job = CreatePipeJob(new[] { new PartRequest(pipeA, 1), new PartRequest(pipeB, 1) }, interPartGapMm: 3, kerfMm: 1, allowCommonCuts: true);
        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess, outcome.UnsupportedReason);
        Placement[] ordered = Assert.Single(outcome.Result!.Stocks).Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(2, ordered.Length);
        Assert.Null(ordered[1].CommonCut);

        double sep = ordered[1].StartXMm - (ordered[0].StartXMm + 500.0);
        Assert.Equal(ExpectedFishmouthTuckMm + 4.0, sep, 2);
        Assert.True(
            ordered[1].RollDegrees is 53.0 or 233.0 || ordered[0].RollDegrees is 307.0 or 127.0,
            $"Expected non-cardinal optimal tuck roll (53°/233°), got ({ordered[0].RollDegrees}°, {ordered[1].RollDegrees}°)");
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }
}
