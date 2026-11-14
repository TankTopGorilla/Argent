using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

/// <summary>
/// Gap 3: the rack. A job no longer assumes an unlimited supply of one stock length: it plans
/// against a <see cref="StockInventory"/> (finite counts per length), consumes the shortest bar
/// that fits first, and reports each bar's leftover as a reusable remnant or as waste.
/// <see cref="StockInventory.Unlimited"/> is the compatibility constructor: every test here that
/// compares "no inventory given" against <c>Unlimited(6000)</c> is the guard that the existing
/// single-length plans did not move.
/// </summary>
public class StockInventoryTests
{
    [Fact]
    public void StockBatch_rejects_a_non_positive_length_or_count()
    {
        Assert.Throws<ArgumentException>(() => new StockBatch(0, 1));
        Assert.Throws<ArgumentException>(() => new StockBatch(-6000, 1));
        Assert.Throws<ArgumentException>(() => new StockBatch(double.NaN, 1));
        Assert.Throws<ArgumentException>(() => new StockBatch(6000, 0));
        Assert.Throws<ArgumentException>(() => new StockBatch(6000, -1));

        var batch = new StockBatch(6000, 4);
        Assert.Equal(6000, batch.LengthMm);
        Assert.Equal(4, batch.Count);
        Assert.False(batch.IsUnlimited);
    }

    [Fact]
    public void An_inventory_rejects_an_empty_or_duplicated_rack()
    {
        // An empty rack is legal (nothing can be placed) but never "unlimited".
        Assert.True(StockInventory.Of().IsEmpty);
        Assert.True(StockInventory.Empty.IsEmpty);
        Assert.False(StockInventory.Empty.IsUnlimited);
        Assert.Equal(0, StockInventory.Empty.LongestMm);
        Assert.Throws<ArgumentException>(() => StockInventory.Of(
            new StockBatch(6000, 1), new StockBatch(6000, 2)));

        StockInventory rack = StockInventory.Of(new StockBatch(6000, 4), new StockBatch(12000, 2));
        Assert.False(rack.IsEmpty);
        Assert.False(rack.IsUnlimited);
        Assert.Equal(12000, rack.LongestMm);
        Assert.Equal("4 × 6000 mm, 2 × 12000 mm", rack.Describe());
        Assert.Equal("4 bars of 6000 mm and 2 of 12000 mm are fully used", rack.DescribeExhausted());
    }

    [Fact]
    public void StockInventory_Unlimited_is_the_single_unbounded_batch()
    {
        StockInventory unlimited = StockInventory.Unlimited(6000);

        Assert.True(unlimited.IsUnlimited);
        Assert.False(unlimited.IsEmpty);
        Assert.Equal(6000, unlimited.LongestMm);
        Assert.Equal("unlimited × 6000 mm", unlimited.Describe());

        StockBatch batch = Assert.Single(unlimited.Batches);
        Assert.True(batch.IsUnlimited);
        Assert.Equal(int.MaxValue, batch.Count);
    }

    [Fact]
    public void JobSettings_without_an_inventory_is_unlimited_at_its_stock_length()
    {
        var settings = new JobSettings(stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 0);

        Assert.True(settings.Inventory.IsUnlimited);
        Assert.Equal(6000, settings.Inventory.LongestMm);
        Assert.Equal(300, settings.RemnantThresholdMm);
        Assert.Equal(6000, settings.UsableLengthFor(6000));
        Assert.Equal(settings.UsableLengthMm, settings.UsableLengthFor(settings.StockLengthMm));
        Assert.Equal(settings.RightClampStartMm, settings.RightClampStartFor(settings.StockLengthMm));
    }

    [Fact]
    public void An_inventory_of_three_6000_bars_places_five_4000_mm_parts_only_three_times()
    {
        // Four bars' worth of material but only three bars on the rack: the shortage must be a
        // named fact, not a fourth bar in the plan.
        Job job = Rack(StockInventory.Of(new StockBatch(6000, 3)), ("A", 4000, 5));

        NestOutcome outcome = Nester.Nest(job);

        Assert.True(outcome.IsSuccess);
        Assert.Equal(3, outcome.Result!.Stocks.Length);
        Assert.Equal(3, outcome.Result.Stocks.Sum(s => s.Placements.Length));
        Assert.Equal(2, outcome.Result.UnplacedInstanceIds.Length);
        Assert.All(outcome.Unplaced, u => Assert.StartsWith("no stock available:", u.Reason, StringComparison.Ordinal));
        Assert.Contains("3 bars of 6000 mm", outcome.Unplaced[0].Reason, StringComparison.Ordinal);
        Assert.Contains("fully used", outcome.Unplaced[0].Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void The_shortest_batch_that_fits_is_consumed_first()
    {
        // Declared long-bar-first on purpose: a real rack wants the offcut used before a new
        // 12 m bar is cut, so declaration order must not decide.
        Job job = Rack(
            StockInventory.Of(new StockBatch(12000, 1), new StockBatch(6000, 2)),
            ("A", 5000, 4));

        NestOutcome outcome = Nester.Nest(job);

        Assert.Equal(new[] { 6000.0, 6000.0, 12000.0 }, outcome.Result!.Stocks.Select(s => s.StockLengthMm));
        Assert.Empty(outcome.Result.UnplacedInstanceIds);
        Assert.Equal(
            new[] { (6000.0, 2), (12000.0, 1) },
            outcome.Result.ConsumedByLength.Select(c => (c.LengthMm, c.Count)));
    }

    [Fact]
    public void A_part_longer_than_every_batch_names_the_longest_available_stock()
    {
        Job job = Rack(
            StockInventory.Of(new StockBatch(6000, 2), new StockBatch(12000, 1)),
            ("A", 13000, 1));

        NestOutcome outcome = Nester.Nest(job);

        Assert.True(outcome.IsSuccess);
        Assert.Empty(outcome.Result!.Stocks);
        UnplacedPart unplaced = Assert.Single(outcome.Unplaced);
        Assert.Contains("does not fit", unplaced.Reason, StringComparison.Ordinal);
        Assert.Contains("13000.000", unplaced.Reason, StringComparison.Ordinal);
        Assert.Contains("longest", unplaced.Reason, StringComparison.Ordinal);
        Assert.Contains("12000", unplaced.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Unlimited_6000_reproduces_the_single_length_plan_exactly()
    {
        Job plain = SqJob(settings: new JobSettings(6000, 0, 3, 0));
        Job unlimited = SqJob(settings: new JobSettings(
            6000, 0, 3, 0, inventory: StockInventory.Unlimited(6000)));

        NestOutcome withoutInventory = Nester.Nest(plain);
        NestOutcome withInventory = Nester.Nest(unlimited);

        Assert.Equal(4, withoutInventory.Result!.Stocks.Length);
        Assert.Equal(Shape(withoutInventory.Result), Shape(withInventory.Result!));
        Assert.Equal(
            withoutInventory.Result.Stocks.Select(s => s.StockLengthMm),
            withInventory.Result!.Stocks.Select(s => s.StockLengthMm));
    }

    [Fact]
    public void A_leftover_at_or_above_the_threshold_is_a_remnant_and_below_it_is_waste()
    {
        StockResult remnant = Assert.Single(
            Nester.Nest(Rack(StockInventory.Unlimited(6000), ("A", 5600, 1))).Result!.Stocks);
        Assert.Equal(400, remnant.LeftoverMm, 6);
        Assert.Equal(400, remnant.RemnantMm, 6);
        Assert.Equal(0, remnant.WasteMm, 6);

        StockResult waste = Assert.Single(
            Nester.Nest(Rack(StockInventory.Unlimited(6000), ("A", 5900, 1))).Result!.Stocks);
        Assert.Equal(100, waste.LeftoverMm, 6);
        Assert.Equal(0, waste.RemnantMm, 6);
        Assert.Equal(100, waste.WasteMm, 6);

        // The threshold is inclusive: exactly 300 mm left is still reusable.
        StockResult boundary = Assert.Single(
            Nester.Nest(Rack(StockInventory.Unlimited(6000), ("A", 5700, 1))).Result!.Stocks);
        Assert.Equal(300, boundary.RemnantMm, 6);
        Assert.Equal(0, boundary.WasteMm, 6);
    }

    [Fact]
    public void Bars_used_per_length_equal_the_inventory_consumption()
    {
        Job job = Rack(
            StockInventory.Of(new StockBatch(6000, 2), new StockBatch(12000, 1)),
            ("A", 5000, 4));

        NestResult result = Nester.Nest(job).Result!;

        // One stock row is one consumed bar: the total cannot double count.
        Assert.Equal(result.Stocks.Length, result.ConsumedByLength.Sum(c => c.Count));
        Assert.Equal(
            result.Stocks.GroupBy(s => s.StockLengthMm).Select(g => (g.Key, g.Count())),
            result.ConsumedByLength.Select(c => (c.LengthMm, c.Count)));
        Assert.All(result.ConsumedByLength, c =>
            Assert.True(c.Count <= job.Settings.Inventory.Batches.Single(b => b.LengthMm == c.LengthMm).Count));
    }

    [Fact]
    public void An_exhausted_inventory_never_opens_a_bar_beyond_the_declared_count()
    {
        Job job = Rack(StockInventory.Of(new StockBatch(6000, 1)), ("A", 4000, 3));

        NestOutcome outcome = Nester.Nest(job);

        Assert.Single(outcome.Result!.Stocks);
        Assert.Equal(2, outcome.Result.UnplacedInstanceIds.Length);
        Assert.All(outcome.Unplaced, u =>
            Assert.Equal("no stock available: 1 bar of 6000 mm is fully used", u.Reason));
    }

    /// <summary>
    /// A job against an explicit rack. Gap 0 keeps the arithmetic exact; one verified synthetic
    /// section for every definition, as <see cref="TestSupport.LengthJob"/> does.
    /// </summary>
    private static Job Rack(
        StockInventory inventory,
        params (string Id, double Length, int Qty)[] parts) =>
        Rack(inventory, remnantThresholdMm: 300, parts);

    private static Job Rack(
        StockInventory inventory,
        double remnantThresholdMm,
        params (string Id, double Length, int Qty)[] parts)
    {
        ProfileData profile = TestSupport.Verified(SectionShape.RectangularTube, 40, 40, 4);
        return Job.Create(
            new JobId("RACK"),
            new CrossSectionIdentity(
                SectionShape.RectangularTube, new TubeProfileDimensions(40, 40, 4), TestSupport.SqContour),
            new JobSettings(
                stockLengthMm: inventory.LongestMm,
                startGapMm: 0,
                interPartGapMm: 0,
                rightClampDeadzoneMm: 0,
                inventory: inventory,
                remnantThresholdMm: remnantThresholdMm),
            parts.Select(p => new PartRequest(
                TestSupport.Def(p.Id, p.Id, profile, contour: TestSupport.SqContour, lengthMm: p.Length),
                p.Qty)));
    }

    /// <summary>
    /// The owner's real SQ list with the lengths the CAD pass measures (the fixture's 19
    /// instances: 260×2, 1840×2, 1320×4, 1040×2, 960×4, 1760×1, 500×4). Stock 6000 / gap 3 puts
    /// this on four bars, which is the fixture's own answer.
    /// </summary>
    private static Job SqJob(JobSettings settings)
    {
        ProfileData profile = TestSupport.Verified(SectionShape.RectangularTube, 40, 40, 4);
        var rows = new (string Id, double Length, int Qty)[]
        {
            ("P1", 260, 2), ("P2", 1840, 2), ("P3", 1320, 4), ("P4", 1040, 2),
            ("P5", 960, 4), ("P6", 1760, 1), ("P7", 500, 4),
        };

        return Job.Create(
            new JobId("SQ"),
            new CrossSectionIdentity(
                SectionShape.RectangularTube, new TubeProfileDimensions(40, 40, 4), TestSupport.SqContour),
            settings,
            rows.Select(r => new PartRequest(
                TestSupport.Def(r.Id, r.Id, profile, contour: TestSupport.SqContour, lengthMm: r.Length),
                r.Qty)));
    }

    /// <summary>Stock index, bar length and every station: the whole plan geometry as one string.</summary>
    private static string Shape(NestResult result) =>
        string.Join(
            "|",
            result.Stocks.Select(s =>
                $"{s.Index}@{s.StockLengthMm}:" +
                string.Join(",", s.Placements
                    .OrderBy(p => p.StartXMm)
                    .Select(p => $"{p.InstanceId.Value}@{p.StartXMm.ToString("F6", System.Globalization.CultureInfo.InvariantCulture)}"))));
}
