using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class HeadTrimTests
{
    private static readonly CrossSectionIdentity Sq40 = new(
        SectionShape.RectangularTube, new TubeProfileDimensions(40, 40, 4), TestSupport.SqContour);

    private static Job SquareJob(JobSettings settings, params (string Id, double Length, int Qty)[] parts)
    {
        ProfileData profile = TestSupport.Verified(SectionShape.RectangularTube, 40, 40, 4);
        return Job.Create(
            new JobId("HEAD-TRIM"),
            Sq40,
            settings,
            parts.Select(p => new PartRequest(
                TestSupport.Def(p.Id, p.Id, profile, contour: TestSupport.SqContour, lengthMm: p.Length),
                p.Qty)));
    }

    [Fact]
    public void Zero_head_trim_consumes_nothing_even_with_positive_kerf_and_preserves_station_and_warning_parity()
    {
        var baselineSettings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 10, interPartGapMm: 3, rightClampDeadzoneMm: 50,
            allowCommonCuts: true, kerfMm: 2);
        var explicitZeroSettings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 10, interPartGapMm: 3, rightClampDeadzoneMm: 50,
            allowCommonCuts: true, kerfMm: 2, headTrimMm: 0);

        Assert.Equal(0.0, explicitZeroSettings.HeadTrimMm);
        Assert.Equal(0.0, explicitZeroSettings.HeadTrimConsumedMm);
        Assert.Equal(10.0, explicitZeroSettings.EffectiveStartMm);
        Assert.Equal(baselineSettings.UsableLengthMm, explicitZeroSettings.UsableLengthMm);

        NestOutcome baseline = Nester.Nest(SquareJob(baselineSettings, ("A", 1000, 2), ("B", 500, 1)));
        NestOutcome explicitZero = Nester.Nest(SquareJob(explicitZeroSettings, ("A", 1000, 2), ("B", 500, 1)));

        Assert.True(baseline.IsSuccess);
        Assert.True(explicitZero.IsSuccess);
        Assert.Equal(
            baseline.Result!.Stocks.Single().Placements.Select(p => (p.InstanceId, p.StartXMm)),
            explicitZero.Result!.Stocks.Single().Placements.Select(p => (p.InstanceId, p.StartXMm)));
        Assert.Equal(baseline.Result.Stocks.Single().LeftoverMm, explicitZero.Result.Stocks.Single().LeftoverMm);
        Assert.Equal(baseline.Warnings.ToArray(), explicitZero.Warnings.ToArray());
        Assert.Contains(explicitZero.Warnings, w => w.Contains("stock ends are assumed square (no end trim)"));
    }

    [Fact]
    public void Positive_head_trim_consumes_head_trim_plus_kerf_at_bar_start()
    {
        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 10, interPartGapMm: 3, rightClampDeadzoneMm: 50,
            allowCommonCuts: false, kerfMm: 2, headTrimMm: 15);

        Assert.Equal(15.0, settings.HeadTrimMm);
        Assert.Equal(17.0, settings.HeadTrimConsumedMm);
        Assert.Equal(27.0, settings.EffectiveStartMm);
        Assert.Equal(6000.0 - 27.0 - 50.0, settings.UsableLengthMm);

        NestOutcome outcome = Nester.Nest(SquareJob(settings, ("A", 1000, 2)));

        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Assert.Equal(27.0, stock.Placements[0].StartXMm, 6);
        Assert.Equal(1032.0, stock.Placements[1].StartXMm, 6);
        // Usable = 5923, used = 1000 + 5 + 1000 = 2005 -> leftover = 3918.
        Assert.Equal(3918.0, stock.LeftoverMm, 6);
        Assert.DoesNotContain(outcome.Warnings, w => w.Contains("no end trim"));
        Assert.Contains(outcome.Warnings, w => w.Contains("15 mm + 2 mm kerf = 17 mm"));
    }

    [Fact]
    public void Head_trim_causes_overflow_to_two_stocks_or_unplaced_at_usable_span_boundary()
    {
        // Stock 2000 mm, gap 0, kerf 2, clamp 0.
        // Without head trim: two 1000 mm parts don't fit (need 2002), wait — two 995 mm parts need 1992 <= 2000 -> 1 stock.
        // With headTrim 10 (+ kerf 2 = 12): usable = 1988 < 1992 -> 2 stocks!
        var noTrim = new JobSettings(2000, 0, 0, 0, kerfMm: 2, headTrimMm: 0);
        var withTrim = new JobSettings(2000, 0, 0, 0, kerfMm: 2, headTrimMm: 10);

        NestOutcome oneStock = Nester.Nest(SquareJob(noTrim, ("A", 995, 2)));
        NestOutcome twoStocks = Nester.Nest(SquareJob(withTrim, ("A", 995, 2)));

        Assert.Single(oneStock.Result!.Stocks);
        Assert.Equal(2, twoStocks.Result!.Stocks.Length);
        Assert.Equal(12.0, twoStocks.Result.Stocks[0].Placements[0].StartXMm, 6);
        Assert.Equal(12.0, twoStocks.Result.Stocks[1].Placements[0].StartXMm, 6);

        // Single part of length 1990 fits usable 2000 when headTrim=0, but exceeds usable 1988 when headTrim=10 -> unplaced.
        NestOutcome fitsNoTrim = Nester.Nest(SquareJob(noTrim, ("L", 1990, 1)));
        NestOutcome unplacedWithTrim = Nester.Nest(SquareJob(withTrim, ("L", 1990, 1)));

        Assert.Single(fitsNoTrim.Result!.Stocks);
        Assert.Empty(fitsNoTrim.Unplaced);
        Assert.Empty(unplacedWithTrim.Result!.Stocks);
        Assert.Single(unplacedWithTrim.Unplaced);
        Assert.Contains("1988.000 mm", unplacedWithTrim.Unplaced[0].Reason);
    }

    [Fact]
    public void BarSequencer_and_common_cut_merging_respect_EffectiveStartMm()
    {
        ProfileData profile = TestSupport.Verified(SectionShape.RectangularTube, 40, 40, 4);
        var settings = new JobSettings(
            stockLengthMm: 6000,
            startGapMm: 10,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 50,
            allowCommonCuts: true,
            kerfMm: 2,
            headTrimMm: 20);

        // EffectiveStartMm = 10 + (20 + 2) = 32 mm.
        // Put a miter-left/square-right part BEFORE a square/square part so BarSequencer must reorder
        // (placing the square-start part at station 0) and CommonCutMerger merges the shared boundary.
        var miterFirst = TestSupport.Def(
            "M", "M", profile,
            left: new SimpleEndCut(45), right: new SquareEndCut(),
            contour: TestSupport.SqContour, lengthMm: 500);
        var squareSecond = TestSupport.Def(
            "S", "S", profile,
            left: new SquareEndCut(), right: new SquareEndCut(),
            contour: TestSupport.SqContour, lengthMm: 500);

        Job job = Job.Create(
            new JobId("SEQ-HT"),
            Sq40,
            settings,
            new[] { new PartRequest(miterFirst, 1), new PartRequest(squareSecond, 1) });

        NestOutcome outcome = Nester.Nest(job);

        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Assert.Equal(2, stock.Placements.Length);
        Assert.Equal(32.0, stock.Placements[0].StartXMm, 6);
        Assert.Equal(534.0, stock.Placements[1].StartXMm, 6);
        Assert.NotNull(stock.Placements[1].CommonCut);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void NestPlanValidator_rejects_placement_violating_EffectiveStartMm_with_head_trim()
    {
        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 10, interPartGapMm: 3, rightClampDeadzoneMm: 0,
            kerfMm: 2, headTrimMm: 20); // EffectiveStartMm = 32 mm.

        Job job = SquareJob(settings, ("A", 1000, 1));
        PartInstanceId id = job.Instances[0].Id;

        // Starts at 10 mm (clears StartGapMm, violates EffectiveStartMm = 32 mm).
        var badResult = new NestResult(job.Id, new[]
        {
            new StockResult(1, new[] { new Placement(id, PlacementTransform.StockFrame(10), startXMm: 10) }),
        });

        ImmutableArray<string> violations = NestPlanValidator.Validate(job, badResult);
        string violation = Assert.Single(violations);
        Assert.Contains("before the start clearance 32.000 mm", violation);
        Assert.Contains("head trim 20.000 mm", violation);

        // Starts at 32 mm: valid.
        var okResult = new NestResult(job.Id, new[]
        {
            new StockResult(1, new[] { new Placement(id, PlacementTransform.StockFrame(32), startXMm: 32) }),
        });
        Assert.Empty(NestPlanValidator.Validate(job, okResult));
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(-0.001)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Invalid_head_trim_values_are_rejected(double badHeadTrim)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() =>
            new JobSettings(6000, 0, 3, 0, kerfMm: 2, headTrimMm: badHeadTrim));

        Assert.Equal("headTrimMm", ex.ParamName);
    }

    [Fact]
    public void Head_trim_plus_kerf_exhausting_single_bar_or_rack_bar_is_rejected()
    {
        // 1000 mm bar: startGap 100 + headTrim 398 + kerf 2 + clamp 500 = 1000 >= 1000 -> rejected.
        ArgumentException singleEx = Assert.Throws<ArgumentException>(() =>
            new JobSettings(1000, startGapMm: 100, interPartGapMm: 3, rightClampDeadzoneMm: 500, kerfMm: 2, headTrimMm: 398));
        Assert.Contains("head trim", singleEx.Message, StringComparison.OrdinalIgnoreCase);

        // Just inside: 100 + 397 + 2 + 500 = 999 < 1000 -> 1 mm usable.
        var ok = new JobSettings(1000, startGapMm: 100, interPartGapMm: 3, rightClampDeadzoneMm: 500, kerfMm: 2, headTrimMm: 397);
        Assert.Equal(1.0, ok.UsableLengthMm, 6);

        // Multi-length rack: 6000 mm ok, 500 mm bar exhausted by head trim (450 + 2 kerf + 50 clamp = 502 > 500).
        ArgumentException rackEx = Assert.Throws<ArgumentException>(() =>
            new JobSettings(
                stockLengthMm: 6000,
                startGapMm: 0,
                interPartGapMm: 3,
                rightClampDeadzoneMm: 50,
                kerfMm: 2,
                inventory: StockInventory.Of(new StockBatch(6000, 1), new StockBatch(500, 1)),
                headTrimMm: 450));
        Assert.Equal("inventory", rackEx.ParamName);
        Assert.Contains("a 500 mm bar cannot be used", rackEx.Message);
        Assert.Contains("head trim 450 mm", rackEx.Message);
    }
}
