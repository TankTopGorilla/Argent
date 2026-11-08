using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class NestingKernelTests
{
    [Fact]
    public void Two_half_bars_share_one_stock_when_the_gap_allows_it()
    {
        Job job = TestSupport.LengthJob(6000, interPartGapMm: 0, ("A", 3000, 2));

        NestOutcome outcome = Nester.Nest(job);

        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Assert.Equal(new[] { 0.0, 3000.0 }, stock.Placements.Select(p => p.StartXMm).OrderBy(x => x));
        Assert.Empty(outcome.Result.UnplacedInstanceIds);
        Assert.Empty(outcome.Unplaced);
    }

    [Fact]
    public void The_inter_part_gap_can_force_a_second_stock()
    {
        Job job = TestSupport.LengthJob(6000, interPartGapMm: 5, ("A", 3000, 2));

        NestOutcome outcome = Nester.Nest(job);

        Assert.Equal(2, outcome.Result!.Stocks.Length);
    }

    [Fact]
    public void An_exact_eps_boundary_still_shares_one_stock()
    {
        Job job = TestSupport.LengthJob(6000, interPartGapMm: 5, ("A", 2997.5, 2));

        NestOutcome outcome = Nester.Nest(job);

        Assert.Single(outcome.Result!.Stocks);
    }

    [Fact]
    public void An_oversized_part_is_explicitly_unplaced_with_a_reason()
    {
        Job job = TestSupport.LengthJob(6000, 0, ("A", 6001, 1));

        NestOutcome outcome = Nester.Nest(job);

        Assert.True(outcome.IsSuccess);
        Assert.Empty(outcome.Result!.Stocks);
        Assert.Equal(new[] { "A#1" }, outcome.Result.UnplacedInstanceIds.Select(i => i.Value));
        UnplacedPart unplaced = Assert.Single(outcome.Unplaced);
        Assert.Contains("does not fit", unplaced.Reason);
    }

    [Fact]
    public void Common_cuts_are_unsupported_not_silently_ignored()
    {
        Job job = TestSupport.LengthJobAllowCommonCuts(6000, interPartGapMm: 0, ("A", 1000, 2));

        NestOutcome outcome = Nester.Nest(job);

        Assert.False(outcome.IsSuccess);
        Assert.Contains("common cuts", outcome.UnsupportedReason);
    }

    [Fact]
    public void A_missing_measured_length_is_unsupported_and_names_the_definition()
    {
        Job job = TestSupport.LengthJob(6000, 0, ("A", null, 1));

        NestOutcome outcome = Nester.Nest(job);

        Assert.False(outcome.IsSuccess);
        Assert.Contains("A", outcome.UnsupportedReason);
    }

    [Fact]
    public void Nesting_is_deterministic()
    {
        Job job = TestSupport.LengthJob(6000, interPartGapMm: 3, ("A", 1840, 2), ("B", 1320, 4), ("C", 500, 4));

        NestOutcome first = Nester.Nest(job);
        NestOutcome second = Nester.Nest(job);

        Assert.Equal(
            Describe(first),
            Describe(second));
    }

    [Fact]
    public void Placements_start_at_the_start_clearance_and_respect_the_gap()
    {
        Job job = TestSupport.LengthJobInWindow(6000, startGapMm: 50, interPartGapMm: 5, rightClampDeadzoneMm: 100,
            ("A", 1000, 2));

        NestOutcome outcome = Nester.Nest(job);

        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Assert.Equal(new[] { 50.0, 1055.0 }, stock.Placements.Select(p => p.StartXMm).OrderBy(x => x));
    }

    private static string Describe(NestOutcome outcome) =>
        string.Join("|", outcome.Result!.Stocks.Select(s =>
            s.Index + ":" + string.Join(",", s.Placements
                .OrderBy(p => p.StartXMm)
                .Select(p => p.InstanceId.Value + "@" + p.StartXMm.ToString("F3")))));
}
