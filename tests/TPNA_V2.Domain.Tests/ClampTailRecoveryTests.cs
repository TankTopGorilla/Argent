using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class ClampTailRecoveryTests
{
    private static readonly CrossSectionIdentity Square40 = new(
        SectionShape.RectangularTube, new TubeProfileDimensions(40, 40, 4), TestSupport.SqContour!);

    private static ImportedPartDefinition MakePart(
        string id,
        double lengthMm,
        EndCut? leftEnd = null,
        EndCut? rightEnd = null,
        EndProfile? leftProfile = null,
        EndProfile? rightProfile = null,
        double? leftCleanSpanMm = null,
        double? rightCleanSpanMm = null,
        CrossSectionIdentity? section = null)
    {
        CrossSectionIdentity cs = section ?? Square40;
        var profile = new ProfileData(new MeasuredProfile(cs.Shape, cs.Dimensions), null, ProfileValidationStatus.Verified);
        return new ImportedPartDefinition(
            new PartDefinitionId(id),
            id,
            $"{id}.step",
            profile,
            leftEnd ?? new SquareEndCut(),
            rightEnd ?? new SquareEndCut(),
            cs.Contour,
            lengthMm,
            leftProfile,
            rightProfile,
            leftCleanSpanMm,
            rightCleanSpanMm);
    }

    private static EndProfile MiterLeftProfile45(double widthMm = 40.0)
    {
        // Planar 45° miter at left end: material starts at 0 on one face and recedes inward up to +widthMm on opposite face.
        var samples = new double[360];
        for (int i = 0; i < 360; i++)
        {
            double theta = i * Math.PI / 180.0;
            samples[i] = 0.5 * widthMm * (1.0 - Math.Cos(theta));
        }

        return EndProfile.FromSamples(samples);
    }

    private static EndProfile MiterRightProfile45(double widthMm = 40.0)
    {
        var samples = new double[360];
        for (int i = 0; i < 360; i++)
        {
            double theta = i * Math.PI / 180.0;
            samples[i] = -0.5 * widthMm * (1.0 - Math.Cos(theta));
        }

        return EndProfile.FromSamples(samples);
    }

    [Fact]
    public void Disabled_ProducesNoTailPiece_AndNeedsTwoBars()
    {
        var p1 = MakePart("A", 1750, leftCleanSpanMm: 1750, rightCleanSpanMm: 1750);
        var p2 = MakePart("B", 600, leftCleanSpanMm: 600, rightCleanSpanMm: 600);
        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 250,
            allowCommonCuts: false, kerfMm: 2, allowClampTailRecovery: false);

        var job = Job.Create(new JobId("J1"), Square40, settings, new[]
        {
            new PartRequest(p1, 3),
            new PartRequest(p2, 1),
        });

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        Assert.Equal(2, outcome.Result!.Stocks.Length);
        Assert.All(outcome.Result.Stocks, s => Assert.False(s.HasTailPiece));
    }

    [Fact]
    public void ZeroClampDeadzone_ProducesNoTailPiece()
    {
        var p1 = MakePart("A", 1000, leftCleanSpanMm: 1000, rightCleanSpanMm: 1000);
        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 0,
            allowCommonCuts: false, kerfMm: 2, allowClampTailRecovery: true);

        var job = Job.Create(new JobId("J1"), Square40, settings, new[] { new PartRequest(p1, 2) });
        NestOutcome outcome = Nester.Nest(job);

        Assert.True(outcome.IsSuccess);
        Assert.Single(outcome.Result!.Stocks);
        Assert.False(outcome.Result.Stocks[0].HasTailPiece);
    }

    [Fact]
    public void EliminatesSecondBar_AndCreatesIsolatedIntermediateScrap()
    {
        // 3 × 1750 + 2 × 5 = 5260 mm; usable = 5750 mm (490 mm left) + 250 mm clamp = 740 mm total.
        // 600 mm clean part fits flush at [5400, 6000], leaving 140 mm isolated intermediate scrap (< 300 mm remnant threshold).
        var p1 = MakePart("A", 1750, leftCleanSpanMm: 1750, rightCleanSpanMm: 1750);
        var p2 = MakePart("B", 600, leftCleanSpanMm: 600, rightCleanSpanMm: 600);
        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 250,
            allowCommonCuts: false, kerfMm: 2, remnantThresholdMm: 300, allowClampTailRecovery: true);

        var job = Job.Create(new JobId("J1"), Square40, settings, new[]
        {
            new PartRequest(p1, 3),
            new PartRequest(p2, 1),
        });

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        Assert.Empty(outcome.Unplaced);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Assert.True(stock.HasTailPiece);
        Assert.Equal(250, stock.RecoveredClampMm, 3);

        Placement tail = stock.Placements.OrderBy(p => p.StartXMm).Last();
        Assert.True(tail.IsTailPiece);
        Assert.Equal("B#1", tail.InstanceId.Value);
        Assert.Equal(5400, tail.StartXMm, 3);
        Assert.Equal(5260, stock.IntermediateGapStartMm, 3);
        Assert.Equal(140, stock.IntermediateGapMm, 3);
        Assert.Equal(0, stock.RemnantMm, 3);
        Assert.Equal(140, stock.WasteMm, 3);
    }

    [Fact]
    public void Flips180Degrees_WhenOnlyLeftEndIsCleanSquare()
    {
        // Tail candidate has 90° square clean left end and 45° miter right end -> must flip 180° so square end sits in clamp.
        var p1 = MakePart("A", 1750, leftCleanSpanMm: 1750, rightCleanSpanMm: 1750);
        var p2 = MakePart(
            "B", 600,
            leftEnd: new SquareEndCut(),
            rightEnd: new SimpleEndCut(45),
            leftProfile: EndProfile.Constant,
            rightProfile: MiterRightProfile45(),
            leftCleanSpanMm: 560,
            rightCleanSpanMm: 0);

        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 250,
            allowCommonCuts: false, kerfMm: 2, allowClampTailRecovery: true);

        var job = Job.Create(new JobId("J1"), Square40, settings, new[]
        {
            new PartRequest(p1, 3),
            new PartRequest(p2, 1),
        });

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement tail = stock.Placements.OrderBy(p => p.StartXMm).Last();
        Assert.True(tail.IsTailPiece);
        Assert.Equal("B#1", tail.InstanceId.Value);
        Assert.True(tail.IsReversed);
        Assert.Equal(5400, tail.StartXMm, 3);
    }

    [Fact]
    public void Flips180Degrees_WhenRightEndHasHoleInsideClamp_AndLeftEndIsClean()
    {
        var p1 = MakePart("A", 1750, leftCleanSpanMm: 1750, rightCleanSpanMm: 1750);
        var p2 = MakePart("B", 600, leftCleanSpanMm: 420, rightCleanSpanMm: 120);

        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 250,
            allowCommonCuts: false, kerfMm: 2, allowClampTailRecovery: true);

        var job = Job.Create(new JobId("J1"), Square40, settings, new[]
        {
            new PartRequest(p1, 3),
            new PartRequest(p2, 1),
        });

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement tail = stock.Placements.OrderBy(p => p.StartXMm).Last();
        Assert.True(tail.IsTailPiece);
        Assert.Equal("B#1", tail.InstanceId.Value);
        Assert.True(tail.IsReversed);
    }

    [Fact]
    public void RejectsPart_WhenBothEndsHaveFeaturesInsideClamp_OrUnmeasured()
    {
        var holed = MakePart("H", 600, leftCleanSpanMm: 100, rightCleanSpanMm: 150);
        var unmeasured = MakePart("U", 600, leftCleanSpanMm: null, rightCleanSpanMm: null);
        var body = MakePart("A", 1750, leftCleanSpanMm: 100, rightCleanSpanMm: 100);

        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 250,
            allowCommonCuts: false, kerfMm: 2, allowClampTailRecovery: true);

        var job = Job.Create(new JobId("J1"), Square40, settings, new[]
        {
            new PartRequest(body, 3),
            new PartRequest(holed, 1),
            new PartRequest(unmeasured, 1),
        });

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        Assert.Equal(2, outcome.Result!.Stocks.Length);
        Assert.All(outcome.Result.Stocks, s => Assert.False(s.HasTailPiece));
    }

    [Fact]
    public void RejectsChiralAngleFlip_EvenWhenLeftEndIsCleanSquare()
    {
        var openDims = new OpenProfileDimensions(
            DomainValueFromMm(110), DomainValueFromMm(110), null,
            DomainValueFromMm(9), DomainValueFromMm(0), DomainValueFromMm(101));
        var loop = ImmutableArray.Create(
            (0.0, 0.0), (110.0, 0.0), (110.0, 9.0), (9.0, 9.0), (9.0, 110.0), (0.0, 110.0));
        Assert.True(OpenContourIdentity.TryCreate(ImmutableArray.Create(loop), out OpenContourIdentity? openId, out _));
        var angleSection = new CrossSectionIdentity(SectionShape.Angle, openDims, new ContourProof.Open(openId!));

        var p1 = MakePart("A", 1750, leftEnd: new SimpleEndCut(45), rightEnd: new SimpleEndCut(45),
            leftCleanSpanMm: 0, rightCleanSpanMm: 0, section: angleSection);
        var p2 = MakePart("B", 600, leftEnd: new SquareEndCut(), rightEnd: new SimpleEndCut(45),
            leftCleanSpanMm: 500, rightCleanSpanMm: 0, section: angleSection);

        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 250,
            allowCommonCuts: false, kerfMm: 2, allowClampTailRecovery: true);

        var job = Job.Create(new JobId("J-ANG"), angleSection, settings, new[]
        {
            new PartRequest(p1, 3),
            new PartRequest(p2, 1),
        });

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        Assert.Equal(2, outcome.Result!.Stocks.Length);
        Assert.All(outcome.Result.Stocks, s => Assert.False(s.HasTailPiece));
    }

    [Fact]
    public void RejectsTailPiece_WhenFrontMiterEntersClampDeadzone()
    {
        // Length 270 mm with 45° left miter (40 mm axial reach) -> front cut reaches 5730 + 40 = 5770 > 5750 clamp boundary!
        var shortMiter = MakePart(
            "M", 270,
            leftEnd: new SimpleEndCut(45),
            rightEnd: new SquareEndCut(),
            leftProfile: MiterLeftProfile45(40),
            rightProfile: EndProfile.Constant,
            leftCleanSpanMm: 0,
            rightCleanSpanMm: 260); // even if clean span were artificially high, front profile check rejects it!

        var body = MakePart("A", 1850, leftCleanSpanMm: 100, rightCleanSpanMm: 100);
        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 250,
            allowCommonCuts: false, kerfMm: 2, allowClampTailRecovery: true);

        var job = Job.Create(new JobId("J1"), Square40, settings, new[]
        {
            new PartRequest(body, 3),
            new PartRequest(shortMiter, 1),
        });

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        Assert.Equal(2, outcome.Result!.Stocks.Length);
        Assert.All(outcome.Result.Stocks, s => Assert.False(s.HasTailPiece));
    }

    [Fact]
    public void PlacesSoloPartLongerThanUsableSpan_WhenCleanTailFitsFullBar()
    {
        var longPart = MakePart("L", 5850, leftCleanSpanMm: 5850, rightCleanSpanMm: 5850);
        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 250,
            allowCommonCuts: false, kerfMm: 2, allowClampTailRecovery: true);

        var job = Job.Create(new JobId("J1"), Square40, settings, new[] { new PartRequest(longPart, 1) });
        NestOutcome outcome = Nester.Nest(job);

        Assert.True(outcome.IsSuccess);
        Assert.Empty(outcome.Unplaced);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement tail = Assert.Single(stock.Placements);
        Assert.True(tail.IsTailPiece);
        Assert.Equal(150, tail.StartXMm, 3);
        Assert.Equal(150, stock.IntermediateGapMm, 3);
        Assert.Equal(0, stock.IntermediateGapStartMm, 3);
        Assert.Equal(250, stock.RecoveredClampMm, 3);
    }

    [Fact]
    public void ShiftsCleanPartToTail_ToMakeRoomForDoubleMiterPart_AndEliminateBar()
    {
        // Bar 1 gets A(1750), A(1750), C(1700, clean). Remaining normal space: 5750 - 5210 = 540 mm.
        // Part M(650, double 45° miter) CANNOT go into clamp, so without shift-to-tail it needs Bar 2.
        // Shifting C(1700) to tail [4300, 6000] leaves [0, 4300] -> A+A+M = 1750+5+1750+5+650 = 4160 <= 4295 -> 1 BAR!
        var a = MakePart("A", 1750, leftCleanSpanMm: 100, rightCleanSpanMm: 100);
        var c = MakePart("C", 1700, leftCleanSpanMm: 1700, rightCleanSpanMm: 1700);
        var m = MakePart(
            "M", 650,
            leftEnd: new SimpleEndCut(45),
            rightEnd: new SimpleEndCut(45),
            leftProfile: MiterLeftProfile45(),
            rightProfile: MiterRightProfile45(),
            leftCleanSpanMm: 0,
            rightCleanSpanMm: 0);

        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 250,
            allowCommonCuts: false, kerfMm: 2, allowClampTailRecovery: true);

        var job = Job.Create(new JobId("J1"), Square40, settings, new[]
        {
            new PartRequest(a, 2),
            new PartRequest(c, 1),
            new PartRequest(m, 1),
        });

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement tail = stock.Placements.OrderBy(p => p.StartXMm).Last();
        Assert.True(tail.IsTailPiece);
        Assert.Equal("C#1", tail.InstanceId.Value);
        Assert.Equal(4300, tail.StartXMm, 3);
    }

    [Fact]
    public void ClassifiesLargeIntermediateGap_AsReusableRemnant()
    {
        // Two 1000 mm parts on 6000 mm bar with 250 mm clamp:
        // Classic remnant = 6000 - 250 - 2005 = 3745 mm (250 mm clamp scrapped).
        // With tail recovery: P1 at [0, 1000], P2 at [5000, 6000] -> intermediate gap = 4000 mm reusable remnant (+255 mm)!
        var p = MakePart("P", 1000, leftCleanSpanMm: 1000, rightCleanSpanMm: 1000);
        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 250,
            allowCommonCuts: false, kerfMm: 2, remnantThresholdMm: 300, allowClampTailRecovery: true);

        var job = Job.Create(new JobId("J1"), Square40, settings, new[] { new PartRequest(p, 2) });
        NestOutcome outcome = Nester.Nest(job);

        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Assert.True(stock.HasTailPiece);
        Assert.Equal(1000, stock.IntermediateGapStartMm, 3);
        Assert.Equal(4000, stock.IntermediateGapMm, 3);
        Assert.Equal(4000, stock.RemnantMm, 3);
        Assert.Equal(0, stock.WasteMm, 3);
        Assert.Equal(250, stock.RecoveredClampMm, 3);
    }

    [Fact]
    public void DownsizesToShorterRackBatch_UsingClampTailRecovery()
    {
        var p1 = MakePart("A", 1400, leftCleanSpanMm: 1400, rightCleanSpanMm: 1400);
        var p2 = MakePart("B", 1450, leftCleanSpanMm: 1450, rightCleanSpanMm: 1450);
        var inventory = new StockInventory(new[] { new StockBatch(3000, 2), new StockBatch(6000, 2) });
        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 250,
            allowCommonCuts: false, kerfMm: 2, inventory: inventory, allowClampTailRecovery: true);

        var job = Job.Create(new JobId("J1"), Square40, settings, new[]
        {
            new PartRequest(p1, 1),
            new PartRequest(p2, 1),
        });

        NestOutcome outcome = Nester.Nest(job);
        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Assert.Equal(3000, stock.StockLengthMm, 3);
        Assert.True(stock.HasTailPiece);
    }

    [Fact]
    public void Validator_RejectsIllegalTailPlacements()
    {
        var clean = MakePart("C", 600, leftCleanSpanMm: 600, rightCleanSpanMm: 600);
        var holed = MakePart("H", 600, leftCleanSpanMm: 100, rightCleanSpanMm: 100);
        var settingsDisabled = new JobSettings(6000, 0, 3, 250, allowClampTailRecovery: false);
        var settingsEnabled = new JobSettings(6000, 0, 3, 250, allowClampTailRecovery: true);

        // 1. Tail piece when disabled
        var jobDisabled = Job.Create(new JobId("J1"), Square40, settingsDisabled, new[] { new PartRequest(clean, 1) });
        var badRes1 = new NestResult(jobDisabled.Id, new[]
        {
            new StockResult(1, new[]
            {
                new Placement(jobDisabled.Instances[0].Id, PlacementTransform.StockFrame(5400, 600, false), startXMm: 5400, isTailPiece: true),
            }, stockLengthMm: 6000),
        });
        Assert.NotEmpty(NestPlanValidator.Validate(jobDisabled, badRes1));

        // 2. Tail piece not flush at stock end
        var jobEnabled = Job.Create(new JobId("J2"), Square40, settingsEnabled, new[] { new PartRequest(clean, 1) });
        var badRes2 = new NestResult(jobEnabled.Id, new[]
        {
            new StockResult(1, new[]
            {
                new Placement(jobEnabled.Instances[0].Id, PlacementTransform.StockFrame(5390, 600, false), startXMm: 5390, isTailPiece: true),
            }, stockLengthMm: 6000),
        });
        Assert.Contains(NestPlanValidator.Validate(jobEnabled, badRes2), v => v.Contains("not flush", StringComparison.OrdinalIgnoreCase));

        // 3. Tail piece with insufficient clean span
        var jobHoled = Job.Create(new JobId("J3"), Square40, settingsEnabled, new[] { new PartRequest(holed, 1) });
        var badRes3 = new NestResult(jobHoled.Id, new[]
        {
            new StockResult(1, new[]
            {
                new Placement(jobHoled.Instances[0].Id, PlacementTransform.StockFrame(5400, 600, false), startXMm: 5400, isTailPiece: true),
            }, stockLengthMm: 6000),
        });
        Assert.Contains(NestPlanValidator.Validate(jobHoled, badRes3), v => v.Contains("clean rear span", StringComparison.OrdinalIgnoreCase));
    }

    private static decimal DomainValueFromMm(double mm) => decimal.Round((decimal)mm, 6, MidpointRounding.AwayFromZero);
}
