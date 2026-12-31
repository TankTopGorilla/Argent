using System.Globalization;
using Argent.Domain;

namespace Argent.Domain.Tests;

public class CrossBarCompactionTests
{
    private const int Samples = 360;

    private static readonly CrossSectionIdentity Sq40 = new(
        SectionShape.RectangularTube,
        new TubeProfileDimensions(40m, 40m, 4m),
        new ContourProof.Closed(TestSupport.SqContour));

    private static readonly CrossSectionIdentity Pipe32 = new(
        SectionShape.RoundPipe,
        new PipeProfileDimensions(32m, 2m),
        new ContourProof.Closed(TestSupport.ContourPipe269));

    private static readonly ComplexEndCut TwoRegionCope = new(new[]
    {
        new CutFaceRegion(35.0, 120.0),
        new CutFaceRegion(55.0, 140.0),
    });

    private static EndProfile PlanarMiter(bool isLeft, double angleDeg, double azimuthDeg = 0.0, double radiusMm = 20.0)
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

    private static ImportedPartDefinition SquarePart(
        string id,
        double lengthMm,
        EndCut? leftEnd = null,
        EndCut? rightEnd = null,
        EndProfile? leftProfile = null,
        EndProfile? rightProfile = null) =>
        new(
            new PartDefinitionId(id),
            id,
            id + ".step",
            TestSupport.Verified(SectionShape.RectangularTube, 40m, 40m, 4m),
            leftEnd ?? new SquareEndCut(),
            rightEnd ?? new SquareEndCut(),
            new ContourProof.Closed(TestSupport.SqContour),
            lengthMm,
            leftProfile ?? EndProfile.Constant,
            rightProfile ?? EndProfile.Constant);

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

    [Fact]
    public void PassA_rescues_unplaced_square_part_onto_finite_single_bar_via_shared_cut_savings()
    {
        // Finite rack: 1 × 1000 mm bar, interPartGap = 3, kerf = 2 (unmerged sep = 5 mm, shared = 2 mm).
        // Two 499 mm square parts need 499 + 5 + 499 = 1003 mm unmerged -> second part is initially unplaced!
        // With shared square cut: 499 + 2 + 499 = 1000 mm <= 1000 mm -> Pass A rescues it cleanly.
        var settings = new JobSettings(
            stockLengthMm: 1000,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: true,
            kerfMm: 2,
            inventory: StockInventory.Of(new StockBatch(1000, 1)));

        Job job = Job.Create(
            new JobId("PASS-A-SQ"),
            Sq40,
            settings,
            new[] { new PartRequest(SquarePart("S", 499), 2) });

        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess);
        Assert.Empty(outcome.Unplaced);
        Assert.Empty(outcome.Result!.UnplacedInstanceIds);
        StockResult stock = Assert.Single(outcome.Result.Stocks);
        Assert.Equal(2, stock.Placements.Length);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(0.0, ordered[0].StartXMm, 6);
        Assert.Equal(501.0, ordered[1].StartXMm, 6);
        Assert.NotNull(ordered[1].CommonCut);
        Assert.Equal(0.0, stock.LeftoverMm, 6);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void PassA_rescues_unplaced_miter_part_by_resequencing_and_flipping_for_overlap_recovery()
    {
        // Finite rack: 1 × 1000 mm bar, interPartGap = 3, kerf = 2.
        // Part A: [Sq | 45°] len 520 (azimuth 0)
        // Part B: [Sq | 45°] len 510 (azimuth 180) — must flip 180° to [45° | Sq] to mate with A!
        // Unmerged: 520 + 5 + 510 = 1035 mm > 1000 mm -> B is initially unplaced.
        // Merged (40 mm overlap minus axial kerf 2/cos(45°)=2.8284 mm):
        //   520 + 510 - 40 + 2.8284 = 992.8284 mm <= 1000 mm -> Pass A rescues B!
        EndProfile rightMiter0 = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 0.0);
        EndProfile rightMiter180 = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 180.0);

        ImportedPartDefinition partA = SquarePart("MA", 520, new SquareEndCut(), new SimpleEndCut(45.0), EndProfile.Constant, rightMiter0);
        ImportedPartDefinition partB = SquarePart("MB", 510, new SquareEndCut(), new SimpleEndCut(45.0), EndProfile.Constant, rightMiter180);

        var settings = new JobSettings(
            stockLengthMm: 1000,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: true,
            kerfMm: 2,
            inventory: StockInventory.Of(new StockBatch(1000, 1)));

        Job job = Job.Create(
            new JobId("PASS-A-MITER"),
            Sq40,
            settings,
            new[] { new PartRequest(partA, 1), new PartRequest(partB, 1) });

        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.BestFitDecreasing });

        Assert.True(outcome.IsSuccess);
        Assert.Empty(outcome.Unplaced);
        Assert.Empty(outcome.Result!.UnplacedInstanceIds);
        StockResult stock = Assert.Single(outcome.Result.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(2, ordered.Length);
        Assert.NotNull(ordered[1].CommonCut);
        Assert.True(ordered[1].StartXMm < 520.0, $"Expected miter overlap recovery, got StartXMm={ordered[1].StartXMm}");
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void PassA_rescues_unplaced_complementary_cope_part_on_round_pipe_via_cyclic_roll()
    {
        // Finite rack: 1 × 1000 mm pipe bar, gap = 3, kerf = 2.
        // Concave right cope (depth 16 mm at 0°) + convex left cope (depth 16 mm at 37°).
        // Lengths 505 + 505 = 1010 mm > 1000 mm unmerged -> second pipe is initially unplaced.
        // Merged after cyclic roll: 505 + 505 - 16 + 2 = 996 mm <= 1000 mm -> Pass A rescues it!
        const double depth = 16.0;
        ImportedPartDefinition pipeA = PipePart("PA", 505, new SquareEndCut(), TwoRegionCope, EndProfile.Constant, ConcaveCopeRight(depth, 0.0));
        ImportedPartDefinition pipeB = PipePart("PB", 505, TwoRegionCope, new SquareEndCut(), ConvexCopeLeft(depth, 37.0), EndProfile.Constant);

        var settings = new JobSettings(
            stockLengthMm: 1000,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: true,
            kerfMm: 2,
            inventory: StockInventory.Of(new StockBatch(1000, 1)));

        Job job = Job.Create(
            new JobId("PASS-A-COPE"),
            Pipe32,
            settings,
            new[] { new PartRequest(pipeA, 1), new PartRequest(pipeB, 1) });

        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess);
        Assert.Empty(outcome.Unplaced);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(2, ordered.Length);
        Assert.NotNull(ordered[1].CommonCut);
        Assert.Equal(505.0 - depth + 2.0, ordered[1].StartXMm, 6);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void PassB_eliminates_trailing_bar_using_shared_cut_savings_and_restores_batch_supply()
    {
        // Finite rack: 3 × 2000 mm bars, gap = 3, kerf = 2 (unmerged sep = 5 mm, shared sq = 2 mm).
        // Four 498 mm square parts + one 497 mm square part:
        // Wait: 4 * 498 + 3 * 5 = 2007 mm > 2000 mm unmerged -> bar 1 takes 3 parts (1504 mm), bar 2 takes 1 part (498 mm).
        // With shared square cuts: 4 * 498 + 3 * 2 = 1998 mm <= 2000 mm!
        // Pass B eliminates bar 2 completely, leaving 1 bar consumed (restoring 1 bar to the finite batch).
        var settings = new JobSettings(
            stockLengthMm: 2000,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: true,
            kerfMm: 2,
            inventory: StockInventory.Of(new StockBatch(2000, 3)));

        Job job = Job.Create(
            new JobId("PASS-B-ELIM"),
            Sq40,
            settings,
            new[] { new PartRequest(SquarePart("Q", 498), 4) });

        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess);
        Assert.Empty(outcome.Unplaced);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Assert.Equal(4, stock.Placements.Length);
        Assert.Equal(3, stock.Placements.Count(p => p.CommonCut is not null));
        Assert.Equal(2.0, stock.LeftoverMm, 6);
        StockConsumption consumed = Assert.Single(outcome.Result.ConsumedByLength);
        Assert.Equal(2000.0, consumed.LengthMm);
        Assert.Equal(1, consumed.Count);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void PassB_eliminates_bar_via_miter_overlap_and_rolls_back_atomically_when_partial_move_fails()
    {
        // Stock 1500 mm, gap = 3, kerf = 2.
        // Parts:
        //   P1: [Sq | 45°] 520 mm
        //   P2: [45° | 45°] 520 mm (parallel miters, flare 40 mm)
        //   P3: [45° | Sq] 520 mm
        // Unmerged total = 1560 + 10 = 1570 mm > 1500 mm -> 2 bars initially!
        // Merged total (two 45° miter shared cuts): 1560 - 80 + 2 * 2/cos(45°) = 1485.657 mm <= 1500 mm -> 1 bar!
        EndProfile miterL = PlanarMiter(isLeft: true, angleDeg: 45.0, azimuthDeg: 0.0);
        EndProfile miterR = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 0.0);

        ImportedPartDefinition p1 = SquarePart("P1", 520, new SquareEndCut(), new SimpleEndCut(45.0), EndProfile.Constant, miterR);
        ImportedPartDefinition p2 = SquarePart("P2", 520, new SimpleEndCut(45.0), new SimpleEndCut(45.0), miterL, miterR);
        ImportedPartDefinition p3 = SquarePart("P3", 520, new SimpleEndCut(45.0), new SquareEndCut(), miterL, EndProfile.Constant);

        var settings = new JobSettings(
            stockLengthMm: 1500,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: true,
            kerfMm: 2);

        Job eliminableJob = Job.Create(
            new JobId("PASS-B-MITER"),
            Sq40,
            settings,
            new[] { new PartRequest(p1, 1), new PartRequest(p2, 1), new PartRequest(p3, 1) });

        NestOutcome eliminated = Nester.Nest(eliminableJob, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(eliminated.IsSuccess);
        StockResult singleStock = Assert.Single(eliminated.Result!.Stocks);
        Assert.Equal(3, singleStock.Placements.Length);
        Assert.Equal(2, singleStock.Placements.Count(p => p.CommonCut is not null));
        Assert.Empty(NestPlanValidator.Validate(eliminableJob, eliminated.Result));

        // Now add a 4th square part P4 (400 mm) so bar 2 has [P3, P4] (only P3 can fit on bar 1, NOT P4).
        // Atomic rollback must keep bar 2 intact (total 2 bars, all 4 parts placed, zero violations).
        ImportedPartDefinition p4 = SquarePart("P4", 400);
        Job partialJob = Job.Create(
            new JobId("PASS-B-ROLLBACK"),
            Sq40,
            settings,
            new[] { new PartRequest(p1, 1), new PartRequest(p2, 1), new PartRequest(p3, 1), new PartRequest(p4, 1) });

        NestOutcome rolledBack = Nester.Nest(partialJob, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(rolledBack.IsSuccess);
        Assert.Equal(2, rolledBack.Result!.Stocks.Length);
        Assert.Equal(4, rolledBack.Result.Stocks.Sum(s => s.Placements.Length));
        Assert.Empty(NestPlanValidator.Validate(partialJob, rolledBack.Result));
    }

    [Fact]
    public void PassC_downsizes_bar_to_shorter_available_batch_after_compaction_and_respects_finite_counts()
    {
        // Finite mixed rack: 6000 × 2, 3000 × 2; gap = 3, kerf = 2 (unmerged sep = 5 mm, shared sq = 2 mm).
        // Parts (descending):
        //   B1 = 1518 [Sq | 45°] -> opens 3000 #1 (3000 rem = 1)
        //   B2 = 1518 [45° | Sq] -> 1518+5+1518 = 3041 > 3000 -> opens 3000 #2 (3000 rem = 0)
        //   A1 = 1500 [Sq | Sq]  -> 3000 exhausted -> opens 6000 #1 (6000 rem = 1)
        //   A2 = 1498 [Sq | Sq]  -> fits 6000 #1 unmerged (1500+5+1498 = 3003 <= 6000)
        // Combined merged length of all 4 parts = 1500 + 2 + 1498 + 2 + 1518 - 40 + 2.828 + 1518 = 6000.828 > 6000,
        // so all 4 parts cannot collapse onto a single 6000 bar.
        // Compaction:
        //   - Pass B relocates B2 onto 3000 #1 (1518 + 1518 - 40 + 2.828 = 2998.828 <= 3000),
        //     eliminating 3000 #2 and crediting remaining[3000] from 0 -> 1.
        //   - Pass C downsizes 6000 #1 ([A1, A2], merged = 1500 + 2 + 1498 = 3000 <= 3000) onto the freed 3000 batch!
        // Final consumption: 2 × 3000 mm, 0 × 6000 mm!
        EndProfile miterL = PlanarMiter(isLeft: true, angleDeg: 45.0, azimuthDeg: 0.0);
        EndProfile miterR = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 0.0);

        ImportedPartDefinition a1 = SquarePart("A1", 1500);
        ImportedPartDefinition a2 = SquarePart("A2", 1498);
        ImportedPartDefinition b1 = SquarePart("B1", 1518, new SquareEndCut(), new SimpleEndCut(45.0), EndProfile.Constant, miterR);
        ImportedPartDefinition b2 = SquarePart("B2", 1518, new SimpleEndCut(45.0), new SquareEndCut(), miterL, EndProfile.Constant);

        StockInventory rack = StockInventory.Of(new StockBatch(6000, 2), new StockBatch(3000, 2));
        var commonCutSettings = new JobSettings(
            stockLengthMm: 6000,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: true,
            kerfMm: 2,
            inventory: rack);

        Job job = Job.Create(
            new JobId("PASS-C-DOWNSIZE"),
            Sq40,
            commonCutSettings,
            new[]
            {
                new PartRequest(a1, 1),
                new PartRequest(a2, 1),
                new PartRequest(b1, 1),
                new PartRequest(b2, 1),
            });

        NestOutcome compacted = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(compacted.IsSuccess);
        Assert.Empty(compacted.Unplaced);
        Assert.Equal(2, compacted.Result!.Stocks.Length);
        Assert.All(compacted.Result.Stocks, s => Assert.Equal(3000.0, s.StockLengthMm));
        StockConsumption consumed = Assert.Single(compacted.Result.ConsumedByLength);
        Assert.Equal(3000.0, consumed.LengthMm);
        Assert.Equal(2, consumed.Count);
        Assert.Empty(NestPlanValidator.Validate(job, compacted.Result));

        // Verify inventory limit is strictly respected when only ONE 3000 mm bar exists:
        // Rack = [6000 × 2, 3000 × 1] -> cannot use two 3000 mm bars; must keep one 3000 and one 6000!
        StockInventory tightRack = StockInventory.Of(new StockBatch(6000, 2), new StockBatch(3000, 1));
        Job tightJob = job.WithSettings(new JobSettings(
            stockLengthMm: 6000,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: true,
            kerfMm: 2,
            inventory: tightRack));

        NestOutcome tightOutcome = Nester.Nest(tightJob, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(tightOutcome.IsSuccess);
        Assert.Empty(tightOutcome.Unplaced);
        Assert.Equal(2, tightOutcome.Result!.Stocks.Length);
        Assert.Equal(
            new[] { (3000.0, 1), (6000.0, 1) },
            tightOutcome.Result.ConsumedByLength.Select(c => (c.LengthMm, c.Count)));
        Assert.Empty(NestPlanValidator.Validate(tightJob, tightOutcome.Result));
    }

    [Fact]
    public void AllowCommonCuts_false_leaves_allocation_uncompacted()
    {
        // Same scenarios as Pass A / Pass B / Pass C with AllowCommonCuts == false:
        // 1) Finite 1 × 1000 mm bar with two 499 mm square parts (gap=3, kerf=2): 1 placed, 1 unplaced.
        var noCommonSingle = new JobSettings(
            stockLengthMm: 1000,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: false,
            kerfMm: 2,
            inventory: StockInventory.Of(new StockBatch(1000, 1)));
        Job jobA = Job.Create(new JobId("NO-CC-A"), Sq40, noCommonSingle, new[] { new PartRequest(SquarePart("S", 499), 2) });
        NestOutcome outA = Nester.Nest(jobA, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(outA.IsSuccess);
        Assert.Single(outA.Result!.Stocks);
        Assert.Single(outA.Unplaced);
        Assert.Empty(NestPlanValidator.Validate(jobA, outA.Result));

        // 2) Unlimited 2000 mm bars with four 498 mm square parts (gap=3, kerf=2): stays on 2 bars!
        var noCommonMulti = new JobSettings(
            stockLengthMm: 2000,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: false,
            kerfMm: 2);
        Job jobB = Job.Create(new JobId("NO-CC-B"), Sq40, noCommonMulti, new[] { new PartRequest(SquarePart("Q", 498), 4) });
        NestOutcome outB = Nester.Nest(jobB, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(outB.IsSuccess);
        Assert.Equal(2, outB.Result!.Stocks.Length);
        Assert.All(outB.Result.Stocks.SelectMany(s => s.Placements), p => Assert.Null(p.CommonCut));
        Assert.Empty(NestPlanValidator.Validate(jobB, outB.Result));

        // 3) Mixed rack [6000×2, 3000×2] with A1=1500, A2=1498, B1=1518, B2=1518:
        //    With AllowCommonCuts == false, no shared cuts are created (every CommonCut == null) so the
        //    job still CANNOT collapse onto 2×3000 mm (A1+A2=3003>3000; B1+B2 tucked = 1518+1518-40+5 = 3001>3000).
        //    Cross-bar compaction now runs for profiled parts to realize non-common-cut tucks, eliminating
        //    one redundant 3000 mm bar (1×3000 + 1×6000 instead of 2×3000 + 1×6000) while keeping 0 common cuts.
        //    (Previously asserted 3 bars because AllowCommonCuts == false skipped CompactAcrossBars completely.)
        EndProfile miterL = PlanarMiter(isLeft: true, angleDeg: 45.0, azimuthDeg: 0.0);
        EndProfile miterR = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 0.0);
        var noCommonRack = new JobSettings(
            stockLengthMm: 6000,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: false,
            kerfMm: 2,
            inventory: StockInventory.Of(new StockBatch(6000, 2), new StockBatch(3000, 2)));
        Job jobC = Job.Create(
            new JobId("NO-CC-C"),
            Sq40,
            noCommonRack,
            new[]
            {
                new PartRequest(SquarePart("A1", 1500), 1),
                new PartRequest(SquarePart("A2", 1498), 1),
                new PartRequest(SquarePart("B1", 1518, new SquareEndCut(), new SimpleEndCut(45.0), EndProfile.Constant, miterR), 1),
                new PartRequest(SquarePart("B2", 1518, new SimpleEndCut(45.0), new SquareEndCut(), miterL, EndProfile.Constant), 1),
            });
        NestOutcome outC = Nester.Nest(jobC, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(outC.IsSuccess);
        Assert.All(outC.Result!.Stocks.SelectMany(s => s.Placements), p => Assert.Null(p.CommonCut));
        Assert.Equal(2, outC.Result.Stocks.Length);
        Assert.Equal(new[] { (3000.0, 1), (6000.0, 1) }, outC.Result.ConsumedByLength.Select(c => (c.LengthMm, c.Count)));
        Assert.Empty(NestPlanValidator.Validate(jobC, outC.Result));
    }

    [Fact]
    public void HeadTrim_positive_with_compaction_respects_EffectiveStartMm_and_usable_span()
    {
        // Stock = 1050 mm, startGap = 10, headTrim = 20, kerf = 2 => EffectiveStartMm = 10 + 20 + 2 = 32 mm.
        // RightClampDeadzone = 18 => RightClampStartMm = 1032 mm => usable span = 1000 mm [32, 1032].
        // Two 499 mm square parts: unmerged = 499 + 5 + 499 = 1003 > 1000 -> 2 bars initially.
        // Merged: [32..531] + [533..1032] = 1000 mm -> fits [32, 1032] cleanly!
        var settings = new JobSettings(
            stockLengthMm: 1050,
            startGapMm: 10,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 18,
            allowCommonCuts: true,
            kerfMm: 2,
            headTrimMm: 20);

        Assert.Equal(32.0, settings.EffectiveStartMm, 6);
        Assert.Equal(1032.0, settings.RightClampStartMm, 6);

        Job fitJob = Job.Create(new JobId("HT-COMPACT-FIT"), Sq40, settings, new[] { new PartRequest(SquarePart("H", 499), 2) });
        NestOutcome fitOutcome = Nester.Nest(fitJob, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(fitOutcome.IsSuccess);
        StockResult stock = Assert.Single(fitOutcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(2, ordered.Length);
        Assert.Equal(32.0, ordered[0].StartXMm, 6);
        Assert.Equal(533.0, ordered[1].StartXMm, 6);
        Assert.NotNull(ordered[1].CommonCut);
        Assert.Empty(NestPlanValidator.Validate(fitJob, fitOutcome.Result));

        // Now make parts 500 mm each: merged = 500 + 2 + 500 = 1002 > 1000 usable -> MUST NOT violate EffectiveStartMm or clamp!
        Job tightJob = Job.Create(new JobId("HT-COMPACT-NOFIT"), Sq40, settings, new[] { new PartRequest(SquarePart("H", 500), 2) });
        NestOutcome tightOutcome = Nester.Nest(tightJob, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(tightOutcome.IsSuccess);
        Assert.Equal(2, tightOutcome.Result!.Stocks.Length);
        Assert.All(tightOutcome.Result.Stocks, s => Assert.Equal(32.0, s.Placements[0].StartXMm, 6));
        Assert.Empty(NestPlanValidator.Validate(tightJob, tightOutcome.Result));
    }

    [Fact]
    public void Cross_bar_compaction_is_deterministic_across_repeated_runs()
    {
        EndProfile miterL = PlanarMiter(isLeft: true, angleDeg: 45.0, azimuthDeg: 0.0);
        EndProfile miterR = PlanarMiter(isLeft: false, angleDeg: 45.0, azimuthDeg: 0.0);

        var settings = new JobSettings(
            stockLengthMm: 6000,
            startGapMm: 5,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 50,
            allowCommonCuts: true,
            kerfMm: 2,
            inventory: StockInventory.Of(new StockBatch(6000, 4), new StockBatch(3000, 4)),
            headTrimMm: 10);

        Job job = Job.Create(
            new JobId("DET-COMPACT"),
            Sq40,
            settings,
            new[]
            {
                new PartRequest(SquarePart("M1", 1500, new SquareEndCut(), new SimpleEndCut(45.0), EndProfile.Constant, miterR), 2),
                new PartRequest(SquarePart("M2", 1450, new SimpleEndCut(45.0), new SquareEndCut(), miterL, EndProfile.Constant), 2),
                new PartRequest(SquarePart("S1", 1460), 2),
                new PartRequest(SquarePart("S2", 1450), 2),
            });

        NestOutcome first = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.AutoBest });
        NestOutcome second = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.AutoBest });

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Empty(NestPlanValidator.Validate(job, first.Result!));
        Assert.Equal(Describe(first.Result!), Describe(second.Result!));
    }

    private static string Describe(NestResult result) =>
        string.Join(
            "|",
            result.Stocks.Select(s =>
                $"{s.Index}@{s.StockLengthMm.ToString("0.###", CultureInfo.InvariantCulture)}:" +
                string.Join(",", s.Placements.OrderBy(p => p.StartXMm).Select(p =>
                    $"{p.InstanceId.Value}@{p.StartXMm.ToString("F6", CultureInfo.InvariantCulture)}" +
                    $":R{(p.IsReversed ? 1 : 0)}:A{p.RollDegrees.ToString("0.###", CultureInfo.InvariantCulture)}" +
                    $":C{p.CommonCut?.PartnerId.Value ?? "-"}"))));
}
