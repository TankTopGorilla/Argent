using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class AssemblyIntervalTests
{
    [Fact]
    public void An_empty_tube_has_one_gap_spanning_the_usable_length()
    {
        var tube = new TubePlan(usableStartMm: 0, usableEndMm: 6000, interPartGapMm: 5);

        FreeGap gap = Assert.Single(tube.FreeGaps());
        Assert.Equal(0, gap.LowerEdgeMm);
        Assert.Equal(6000, gap.UpperEdgeMm);
        Assert.False(gap.HasLeftNeighbour);
        Assert.False(gap.HasRightNeighbour);
    }

    [Fact]
    public void A_part_that_exactly_fills_the_usable_span_fits_at_zero()
    {
        var tube = new TubePlan(0, 6000, 0);

        Assert.True(tube.TryFindStart(6000, FitMode.FirstFit, out double start, out double residual));
        Assert.Equal(0, start);
        Assert.Equal(0, residual);
    }

    [Fact]
    public void One_epsilon_over_the_usable_span_still_fits()
    {
        var tube = new TubePlan(0, 6000, 0);

        // 6000 + 1e-6 is inside the 1e-6 comparison band, exactly as TubesT's FloatLess.
        Assert.True(tube.TryFindStart(6000 + 1e-6, FitMode.FirstFit, out _, out _));
        Assert.False(tube.TryFindStart(6000 + 1e-3, FitMode.FirstFit, out _, out _));
    }

    [Fact]
    public void A_bounded_gap_pays_a_gap_on_both_sides()
    {
        var tube = new TubePlan(0, 700, 5);
        tube.Add(startMm: 0, partLengthMm: 300);       // occupies [0, 300]
        tube.Add(startMm: 400, partLengthMm: 300);     // occupies [400, 700]
        // The only useful free gap is [300, 400], bounded on both sides: it pays 5 mm each side.

        // start = 300 + 5 = 305; consumed = 305 + 90 + 5 = 400 <= 400 fits exactly.
        Assert.True(tube.TryFindStart(90, FitMode.BestFit, out double start, out double residual));
        Assert.Equal(305, start, 9);
        Assert.Equal(0, residual, 9);

        // One more millimetre does not fit — and there is no open end left to escape to.
        var probe = new TubePlan(0, 700, 5);
        probe.Add(0, 300);
        probe.Add(400, 300);
        Assert.False(probe.TryFindStart(91, FitMode.BestFit, out _, out _));
    }

    [Fact]
    public void First_fit_takes_the_earliest_gap_best_fit_takes_the_tightest()
    {
        var tube = new TubePlan(0, 6000, 5);
        tube.Add(startMm: 5000, partLengthMm: 500);    // gaps: [0,5000] and [5500,6000]

        Assert.True(tube.TryFindStart(100, FitMode.FirstFit, out double firstStart, out _));
        Assert.True(tube.TryFindStart(100, FitMode.BestFit, out double bestStart, out _));

        // First-fit: [0,5000] at 0 (residual 4895). Best-fit: the tight gap at 5500 + 5 = 5505.
        Assert.Equal(0, firstStart, 9);
        Assert.Equal(5505, bestStart, 9);
    }

    [Fact]
    public void Adding_an_overlapping_slot_is_rejected()
    {
        var tube = new TubePlan(0, 6000, 0);
        tube.Add(1000, 1000);

        Assert.Throws<InvalidOperationException>(() => tube.Add(1500, 500));
    }

    [Fact]
    public void Adding_a_slot_outside_the_usable_span_is_rejected()
    {
        var tube = new TubePlan(0, 6000, 0);

        Assert.Throws<InvalidOperationException>(() => tube.Add(5900, 200));
    }

    [Fact]
    public void Waste_counts_gaps_as_consumed_span()
    {
        var tube = new TubePlan(0, 6000, 5);
        tube.Add(0, 2000);
        tube.Add(2005, 2000);

        Assert.Equal(1995, tube.WasteMm, 9);
    }

    [Fact]
    public void The_usable_window_starts_at_the_start_gap()
    {
        var tube = new TubePlan(usableStartMm: 50, usableEndMm: 5900, interPartGapMm: 5);

        Assert.True(tube.TryFindStart(1000, FitMode.FirstFit, out double start, out _));
        Assert.Equal(50, start, 9);
    }

    [Fact]
    public void A_slot_before_the_usable_start_is_rejected()
    {
        var tube = new TubePlan(50, 5900, 5);

        Assert.Throws<InvalidOperationException>(() => tube.Add(0, 100));
    }

    [Fact]
    public void Kerf_increases_the_separation_between_parts()
    {
        var tube = new TubePlan(0, 1000, interPartGapMm: 3, kerfMm: 2);
        Assert.True(tube.TryFindStart(400, FitMode.FirstFit, out double first, out _));
        Assert.Equal(0, first);
        tube.Add(first, 400);

        Assert.True(tube.TryFindStart(400, FitMode.FirstFit, out double second, out _));
        Assert.Equal(405, second);
        tube.Add(second, 400);

        Assert.Equal(195, tube.WasteMm);
    }

    [Fact]
    public void Two_400_mm_parts_do_not_fit_a_804_mm_span_with_5_mm_separation()
    {
        var tube = new TubePlan(0, 804, interPartGapMm: 3, kerfMm: 2);
        Assert.True(tube.TryFindStart(400, FitMode.FirstFit, out double first, out _));
        tube.Add(first, 400);
        Assert.False(tube.TryFindStart(400, FitMode.FirstFit, out _, out _));
    }
}
