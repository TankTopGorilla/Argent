using System.Collections.Immutable;
using Argent.Domain;

namespace Argent.Domain.Tests;

/// <summary>
/// Regression tests for Cluster A domain nesting &amp; end-profile remediation:
/// 1. Round-pipe non-cardinal interlock roll caching across duplicate part instances;
/// 2. Strict weak ordering (transitivity) of <see cref="BarSequencer"/> tuck comparison;
/// 3. <see cref="ClampTailOptimizer"/> cardinal-first roll selection and realized-only non-shared ProfileAdvanceMm;
/// 4. <see cref="EndProfileMath.TryCheckMiterMating"/> sub-resolution positive residue clamping.
/// </summary>
public class InterlockRemediationTests
{
    private const int Samples = 360;
    private const double PipeRadiusMm = 16.0; // Ø32x2

    private static readonly ComplexEndCut FishmouthCope = new(new[]
    {
        new CutFaceRegion(45.0, 95.0),
        new CutFaceRegion(45.0, 95.0),
    });

    private static readonly CrossSectionIdentity Pipe32x2 = new(
        SectionShape.RoundPipe,
        new PipeProfileDimensions(32m, 2m),
        new ContourProof.Closed(TestSupport.ContourPipe269));

    private static readonly CrossSectionIdentity Square40 = new(
        SectionShape.RectangularTube,
        new TubeProfileDimensions(40m, 40m, 4m),
        TestSupport.SqContour!);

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
            new ProfileData(new MeasuredProfile(Square40.Shape, Square40.Dimensions), null, ProfileValidationStatus.Verified),
            leftEnd,
            rightEnd,
            Square40.Contour,
            lengthMm,
            leftProfile,
            rightProfile);

    [Fact]
    public void Four_identical_TWIST20_55_round_pipes_share_cached_interlock_rolls_and_fit_on_one_bar()
    {
        // Ø32x2, L=500, Left fishmouth@20°, Right fishmouth@55°, gap=3, kerf=1, allowCommonCuts=false.
        // Previously, seenInterlockPairs skipped instances #2..#4 (i >= 1), leaving them with cardinal-only
        // rolls and requiring > 1988 mm (2 bars). With cachedInterlockRolls, all instances receive the
        // non-cardinal interlock roll candidates and all 4 fit on 1 bar <= 1988 mm.
        EndProfile left20 = FishmouthLeft(PipeRadiusMm, azimuthDeg: 20.0);
        EndProfile right55 = FishmouthRight(PipeRadiusMm, azimuthDeg: 55.0);
        ImportedPartDefinition twist = PipePart("TWIST20_55", 500.0, FishmouthCope, FishmouthCope, left20, right55);

        var settings = new JobSettings(
            stockLengthMm: 1988.0,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: false,
            kerfMm: 1);
        Job job = Job.Create(new JobId("TWIST-REMEDIATION"), Pipe32x2, settings, new[] { new PartRequest(twist, 4) });

        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess, outcome.UnsupportedReason);
        Assert.Empty(outcome.Unplaced);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(4, ordered.Length);
        Assert.All(ordered, p => Assert.Null(p.CommonCut));

        double totalSpanMm = ordered[^1].StartXMm + 500.0;
        Assert.True(totalSpanMm <= 1988.0 + LengthMath.EpsilonMm, $"Expected 4x TWIST20_55 to fit <= 1988 mm, got {totalSpanMm:F3} mm");

        // Verify duplicate instances (i >= 1) actually receive non-cardinal rolls (not just #1).
        static bool IsNonCardinal(double rollDeg)
        {
            double mod90 = ((rollDeg % 90.0) + 90.0) % 90.0;
            return mod90 > 1e-6 && 90.0 - mod90 > 1e-6;
        }

        Assert.True(
            ordered.Count(p => IsNonCardinal(p.RollDegrees)) >= 2,
            $"Expected multiple instances to use non-cardinal interlock rolls, got: [{string.Join(", ", ordered.Select(p => $"{p.InstanceId}:{(p.IsReversed ? "F" : "U")}@{p.RollDegrees:F1}°"))}]");
        Assert.Contains(ordered, p => p.InstanceId.Value != "TWIST20_55#1" && IsNonCardinal(p.RollDegrees));
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void CompareTuck_bucket_quantization_is_transitive_and_DP_agrees_with_Greedy_and_LocalSearch()
    {
        // Construct a Condorcet-cycle trap for the old intransitive |a-b| >= 50µm comparator:
        // Against A.Right (ear at 0°, -20 elsewhere):
        //   B in Id     (Pen 0) -> reqAdv = -10.000 mm (10000 µm -> bucket 200)
        //   B in Flip   (Pen 1) -> reqAdv = -10.040 mm (10040 µm -> bucket 201)
        //   B in Roll90 (Pen 2) -> reqAdv = -10.080 mm (10080 µm -> bucket 202)
        // Strict weak ordering puts Roll90 > Flip > Id deterministically in BOTH DP (n=2) and
        // Greedy+LocalSearch (n=11), independent of arrival order and without oscillation.
        var aRightSamples = Enumerable.Repeat(-20.0, Samples).ToArray();
        aRightSamples[0] = 0.0;
        EndProfile profARight = EndProfile.FromSamples(aRightSamples);

        var bLeftSamples = new double[Samples];
        bLeftSamples[0] = 10.000;   // Id (false, 0): effL(0°) = bLeft(0°) = 10.000
        bLeftSamples[270] = 10.080; // Roll90 (false, 90): effL(0°) = bLeft(270°) = 10.080
        EndProfile profBLeft = EndProfile.FromSamples(bLeftSamples);

        var bRightSamples = new double[Samples];
        bRightSamples[180] = -10.040; // Flip (true, 0): effL(0°) = -bRight(180°) = 10.040
        EndProfile profBRight = EndProfile.FromSamples(bRightSamples);

        // Sanity-check the three exact RequiredProfileAdvance values.
        Assert.Equal(-10.000, EndProfileMath.RequiredProfileAdvance(profARight, profBLeft), 6);
        (_, _, EndProfile flippedLeft, _) = EndProfileMath.TransformEnds(
            FishmouthCope, FishmouthCope, profBLeft, profBRight, isReversed: true, rollDegrees: 0);
        Assert.Equal(-10.040, EndProfileMath.RequiredProfileAdvance(profARight, flippedLeft), 6);
        (_, _, EndProfile rolled90Left, _) = EndProfileMath.TransformEnds(
            FishmouthCope, FishmouthCope, profBLeft, profBRight, isReversed: false, rollDegrees: 90);
        Assert.Equal(-10.080, EndProfileMath.RequiredProfileAdvance(profARight, rolled90Left), 6);

        var settings = new JobSettings(
            stockLengthMm: 6000.0,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: false,
            kerfMm: 1);

        var idA = new PartInstanceId("A#1");
        var idB = new PartInstanceId("B#1");
        var ends = new Dictionary<PartInstanceId, (EndCut, EndCut, EndProfile, EndProfile)>
        {
            [idA] = (new SquareEndCut(), FishmouthCope, EndProfile.Constant, profARight),
            [idB] = (FishmouthCope, FishmouthCope, profBLeft, profBRight),
        };

        // 1. Exact DP (n = 2): both arrival orders [A, B] and [B, A] pick A(Id) -> B(Roll90).
        var dpForward = BarSequencer.Sequence(
            new[] { new MergeSlot(idA, 0, 300), new MergeSlot(idB, 304, 300) },
            6000.0, settings, Square40, ends);
        var dpReverse = BarSequencer.Sequence(
            new[] { new MergeSlot(idB, 0, 300), new MergeSlot(idA, 304, 300) },
            6000.0, settings, Square40, ends);

        BarSequencer.SequencedBarSlot dpBForward = Assert.Single(dpForward, s => s.InstanceId == idB);
        BarSequencer.SequencedBarSlot dpBReverse = Assert.Single(dpReverse, s => s.InstanceId == idB);
        Assert.False(dpBForward.IsReversed);
        Assert.Equal(90.0, dpBForward.RollDegrees, 6);
        Assert.Equal(dpBForward.IsReversed, dpBReverse.IsReversed);
        Assert.Equal(dpBForward.RollDegrees, dpBReverse.RollDegrees, 6);

        // 2. Greedy + LocalSearch (n = 11 > ExactDpPartLimit = 10): add 9 square spacers.
        var slots11Forward = new List<MergeSlot>
        {
            new(idA, 0, 300),
            new(idB, 304, 300),
        };
        for (int k = 1; k <= 9; k++)
        {
            var idS = new PartInstanceId($"S#{k}");
            ends[idS] = (new SquareEndCut(), new SquareEndCut(), EndProfile.Constant, EndProfile.Constant);
            slots11Forward.Add(new MergeSlot(idS, 304 + k * 304, 300));
        }

        var slots11Reverse = new List<MergeSlot>();
        double cursor = 0;
        for (int k = 9; k >= 1; k--)
        {
            slots11Reverse.Add(new MergeSlot(new PartInstanceId($"S#{k}"), cursor, 300));
            cursor += 304;
        }
        slots11Reverse.Add(new MergeSlot(idB, cursor, 300));
        slots11Reverse.Add(new MergeSlot(idA, cursor + 304, 300));

        var greedyForward = BarSequencer.Sequence(slots11Forward, 6000.0, settings, Square40, ends);
        var greedyReverse = BarSequencer.Sequence(slots11Reverse, 6000.0, settings, Square40, ends);

        BarSequencer.SequencedBarSlot greedyBForward = Assert.Single(greedyForward, s => s.InstanceId == idB);
        BarSequencer.SequencedBarSlot greedyBReverse = Assert.Single(greedyReverse, s => s.InstanceId == idB);

        // DP (n=2) and Greedy+LocalSearch (n=11) agree deterministically on B = Roll90 (false, 90°).
        Assert.Equal(dpBForward.IsReversed, greedyBForward.IsReversed);
        Assert.Equal(dpBForward.RollDegrees, greedyBForward.RollDegrees, 6);
        Assert.Equal(dpBForward.IsReversed, greedyBReverse.IsReversed);
        Assert.Equal(dpBForward.RollDegrees, greedyBReverse.RollDegrees, 6);

        // Also validate end-to-end through Nester for both n=2 and n=11.
        ImportedPartDefinition partA = SquarePart("A", 300, new SquareEndCut(), FishmouthCope, EndProfile.Constant, profARight);
        ImportedPartDefinition partB = SquarePart("B", 300, FishmouthCope, FishmouthCope, profBLeft, profBRight);
        ImportedPartDefinition partS = SquarePart("S", 300, new SquareEndCut(), new SquareEndCut(), EndProfile.Constant, EndProfile.Constant);

        Job job2 = Job.Create(new JobId("TRANS-2"), Square40, settings, new[] { new PartRequest(partA, 1), new PartRequest(partB, 1) });
        Job job11 = Job.Create(new JobId("TRANS-11"), Square40, settings, new[] { new PartRequest(partA, 1), new PartRequest(partB, 1), new PartRequest(partS, 9) });

        NestOutcome out2 = Nester.Nest(job2);
        NestOutcome out11 = Nester.Nest(job11);
        Assert.True(out2.IsSuccess);
        Assert.True(out11.IsSuccess);

        Placement pB2 = Assert.Single(out2.Result!.Stocks[0].Placements, p => p.InstanceId.Value == "B#1");
        Placement pB11 = Assert.Single(out11.Result!.Stocks[0].Placements, p => p.InstanceId.Value == "B#1");
        Assert.False(pB2.IsReversed);
        Assert.Equal(90.0, pB2.RollDegrees, 6);
        Assert.Equal(pB2.IsReversed, pB11.IsReversed);
        Assert.Equal(pB2.RollDegrees, pB11.RollDegrees, 6);
        Assert.Empty(NestPlanValidator.Validate(job2, out2.Result));
        Assert.Empty(NestPlanValidator.Validate(job11, out11.Result));
    }

    [Fact]
    public void ClampTailOptimizer_with_AllowCommonCuts_true_picks_clean_90_deg_and_realized_advance()
    {
        // Ø32x2 BODY+TAIL: Stock=1200, deadzone=200, gap=3, kerf=1, allowCommonCuts=true.
        // Body ends at 705, tail sits flush at [700..1200] -> actualGap = -5.0 mm.
        // Previously AllowCommonCuts=true scanned 1..359° and settled on 72° (first clearing roll with
        // EffortPenalty=2). Expanded bestKey must prefer clean cardinal 90° and report realized overlap
        // max(-9.3726, -5.0 - 4.0) = -9.0 mm (not the full unrealized -9.3726 mm).
        EndProfile leftCope = FishmouthLeft();
        EndProfile rightCope = FishmouthRight();

        ImportedPartDefinition body = PipePart("BODY", 705.0, new SquareEndCut(), FishmouthCope, EndProfile.Constant, rightCope,
            leftCleanSpanMm: 500, rightCleanSpanMm: 0);
        ImportedPartDefinition tail = PipePart("TAIL", 500.0, FishmouthCope, new SquareEndCut(), leftCope, EndProfile.Constant,
            leftCleanSpanMm: 0, rightCleanSpanMm: 450);

        var settings = new JobSettings(
            stockLengthMm: 1200.0,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 200,
            allowCommonCuts: true,
            kerfMm: 1,
            allowClampTailRecovery: true);

        // Direct ClampTailOptimizer.TryAttachTail check.
        IReadOnlyList<PartAxialOrientation> roundAllowed = EndProfileMath.AllowedOrientations(Pipe32x2);
        var bodyId = new PartInstanceId("BODY#1");
        var tailId = new PartInstanceId("TAIL#1");
        var endInfos = new Dictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo>
        {
            [bodyId] = new(new SquareEndCut(), FishmouthCope, EndProfile.Constant, rightCope, roundAllowed, 500, 0),
            [tailId] = new(FishmouthCope, new SquareEndCut(), leftCope, EndProfile.Constant, roundAllowed, 0, 450),
        };
        var bodySlots = ImmutableArray.Create(new MergeSlot(bodyId, 0.0, 705.0));

        bool attached = ClampTailOptimizer.TryAttachTail(bodySlots, tailId, 500.0, 1200.0, settings, endInfos, out MergeSlot tailSlot);
        Assert.True(attached);
        Assert.True(tailSlot.IsTailPiece);
        Assert.Null(tailSlot.CommonCut);
        Assert.False(tailSlot.IsReversed);
        Assert.Equal(90.0, tailSlot.RollDegrees, 6);
        Assert.Equal(700.0, tailSlot.StartMm, 6);
        Assert.Equal(-9.0, tailSlot.ProfileAdvanceMm, 6);

        // End-to-end Nester check.
        Job job = Job.Create(new JobId("TAIL-CC-TRUE"), Pipe32x2, settings, new[]
        {
            new PartRequest(body, 1),
            new PartRequest(tail, 1),
        });
        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess, outcome.UnsupportedReason);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement placedTail = stock.Placements.OrderBy(p => p.StartXMm).Last();
        Assert.True(placedTail.IsTailPiece);
        Assert.Null(placedTail.CommonCut);
        Assert.Equal(90.0, placedTail.RollDegrees, 6);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClampTailOptimizer_wide_intermediate_scrap_gap_tail_emits_zero_ProfileAdvanceMm(bool allowCommonCuts)
    {
        // Stock = 1500, deadzone = 200, gap = 3, kerf = 1 -> SeparationMm = 4.
        // Body [0..700], Tail flush at [1000..1500] -> actualGap = +300 mm >> SeparationMm.
        // Even though the facing copes COULD interlock if pushed together, no tuck overlap is
        // realized across a +300 mm scrap gap, so ProfileAdvanceMm must be 0.
        EndProfile leftCope = FishmouthLeft();
        EndProfile rightCope = FishmouthRight();
        IReadOnlyList<PartAxialOrientation> roundAllowed = EndProfileMath.AllowedOrientations(Pipe32x2);

        var settings = new JobSettings(
            stockLengthMm: 1500.0,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 200,
            allowCommonCuts: allowCommonCuts,
            kerfMm: 1,
            allowClampTailRecovery: true);

        var bodyId = new PartInstanceId("BODY#1");
        var tailId = new PartInstanceId("TAIL#1");
        var endInfos = new Dictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo>
        {
            [bodyId] = new(new SquareEndCut(), FishmouthCope, EndProfile.Constant, rightCope, roundAllowed, 500, 0),
            [tailId] = new(FishmouthCope, new SquareEndCut(), leftCope, EndProfile.Constant, roundAllowed, 0, 450),
        };
        var bodySlots = ImmutableArray.Create(new MergeSlot(bodyId, 0.0, 700.0));

        bool attached = ClampTailOptimizer.TryAttachTail(bodySlots, tailId, 500.0, 1500.0, settings, endInfos, out MergeSlot tailSlot);
        Assert.True(attached);
        Assert.True(tailSlot.IsTailPiece);
        Assert.Null(tailSlot.CommonCut);
        Assert.Equal(1000.0, tailSlot.StartMm, 6);
        Assert.Equal(0.0, tailSlot.ProfileAdvanceMm, 6);
    }

    [Fact]
    public void TryCheckMiterMating_clamps_positive_sub_resolution_residue_to_zero()
    {
        // Build a matching 45° planar miter pair where right(i) - left(i) has sub-resolution
        // positive tessellation residue (+2e-4 mm in (0, ResolutionMm = 1e-3)).
        double amp = PipeRadiusMm; // tan(45°) = 1
        var leftSamples = new double[Samples];
        var rightSamples = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double th = 2.0 * Math.PI * i / Samples;
            double slope = amp * Math.Cos(th);
            // Zero-overlap parallel planes plus +2e-4 mm positive residue at θ = 0.
            leftSamples[i] = amp + slope;
            rightSamples[i] = amp + slope + (i == 0 ? 2e-4 : 0.0);
        }

        EndProfile leftProf = EndProfile.FromSamples(leftSamples);
        EndProfile rightProf = EndProfile.FromSamples(rightSamples);
        var miter45 = new SimpleEndCut(45.0);

        MiterMatingResult residueResult = EndProfileMath.TryCheckMiterMating(
            miter45, rightProf, miter45, leftProf, kerfMm: 1.0);
        Assert.True(residueResult.CanMate);
        Assert.Equal(0.0, residueResult.ProfileAdvanceMm, 9);

        // Protrusion >= ResolutionMm (e.g. +0.005 mm, still within 0.5 mm flatness) must NOT be clamped.
        rightSamples[0] = leftSamples[0] + 0.005;
        EndProfile realProtrusionRight = EndProfile.FromSamples(rightSamples);
        MiterMatingResult realResult = EndProfileMath.TryCheckMiterMating(
            miter45, realProtrusionRight, miter45, leftProf, kerfMm: 1.0);
        Assert.True(realResult.CanMate);
        Assert.Equal(0.005, realResult.ProfileAdvanceMm, 6);

        // Negative miter overlap must remain untouched.
        var overlapRightSamples = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double th = 2.0 * Math.PI * i / Samples;
            overlapRightSamples[i] = -amp + amp * Math.Cos(th);
        }

        MiterMatingResult overlapResult = EndProfileMath.TryCheckMiterMating(
            miter45, EndProfile.FromSamples(overlapRightSamples), miter45, leftProf, kerfMm: 1.0);
        Assert.True(overlapResult.CanMate);
        Assert.Equal(-2.0 * amp, overlapResult.ProfileAdvanceMm, 6);
    }
}
