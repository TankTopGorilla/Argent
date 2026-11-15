using System.Globalization;
using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

/// <summary>
/// A2: the start-gap + right-clamp rule was validated against one stock length only, so a rack
/// could hold a short bar with no usable span at all. The nester then refused every station on it
/// and blamed the part ("does not fit the usable stock span") for a bar that should never have
/// been opened. The rule now holds for every bar on the rack, and a rack that breaks it is
/// rejected by name before any part is looked at.
/// </summary>
public class RackUsableSpanTests
{
    [Fact]
    public void TryGetUsableLength_accepts_a_bar_with_a_positive_span()
    {
        var settings = new JobSettings(stockLengthMm: 6000, startGapMm: 100, interPartGapMm: 3, rightClampDeadzoneMm: 500);

        Assert.True(settings.TryGetUsableLength(6000, out double usableMm, out string? reason));
        Assert.Equal(5400, usableMm);
        Assert.Null(reason);
    }

    [Fact]
    public void TryGetUsableLength_rejects_a_span_of_exactly_zero_and_states_the_arithmetic()
    {
        var settings = new JobSettings(stockLengthMm: 12000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 6000);

        Assert.False(settings.TryGetUsableLength(6000, out double usableMm, out string? reason));
        Assert.Equal(0, usableMm);
        // The one sentence a machinist needs, and nothing the domain cannot know: it never claims a
        // part does not fit, because it has not seen a part.
        Assert.Equal(
            "a 6000 mm bar cannot be used: start gap 0 mm + right clamp 6000 mm leave 0 mm of usable length",
            reason);
    }

    [Fact]
    public void TryGetUsableLength_rejects_a_negative_span()
    {
        // The reference length is legal, so the constructor passes; a much shorter bar of the same
        // rack is where the clamp overruns the bar. 3000 − 100 − 6000 = −3100 mm.
        var settings = new JobSettings(stockLengthMm: 12000, startGapMm: 100, interPartGapMm: 3, rightClampDeadzoneMm: 6000);

        Assert.False(settings.TryGetUsableLength(3000, out double usableMm, out string? reason));
        Assert.Equal(-3100, usableMm);
        Assert.Contains("a 3000 mm bar", reason, StringComparison.Ordinal);
        Assert.Contains("leave -3100 mm", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void The_boundary_is_strictly_positive_a_zero_span_is_refused_and_one_millimetre_is_accepted()
    {
        // A legal 12 m reference bar, so the single-length rule passes; the question is only what a
        // given bar length leaves. 6001 mm leaves exactly 1 mm (accepted), 6000 mm leaves exactly
        // 0 mm (refused), 5999.5 mm leaves −0.5 mm.
        var settings = new JobSettings(stockLengthMm: 12000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 6000);

        Assert.False(settings.TryGetUsableLength(5999.5, out double short_0_5, out string? _));
        Assert.Equal(-0.5, short_0_5);

        Assert.False(settings.TryGetUsableLength(6000, out double zero, out string? atZero));
        Assert.Equal(0, zero);
        Assert.NotNull(atZero);

        Assert.True(settings.TryGetUsableLength(6001, out double oneMm, out string? atOne));
        Assert.Equal(1, oneMm);
        Assert.Null(atOne);
    }

    /// <summary>
    /// The rejection must cost milliseconds, not a batch. <see cref="JobSettings"/> is constructed at
    /// <c>PrototypeRunner.cs:32</c> — before the cutting list is even loaded (<c>:42</c>) and long
    /// before the isolated worker is started (<c>:56</c>) — so throwing here is what makes a bad rack
    /// fail before recognition. This test proves the plan can never be built at all: the bad rack
    /// never reaches <see cref="Nester"/>.
    /// </summary>
    [Fact]
    public void A_bad_rack_cannot_reach_the_nester_because_the_settings_refuse_it_first()
    {
        StockInventory badRack = StockInventory.Of(new StockBatch(12000, 1), new StockBatch(3000, 1));

        Assert.Throws<ArgumentException>(() => SqJob(new JobSettings(
            stockLengthMm: 12000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 3200,
            inventory: badRack)));

        // And the same arithmetic on a bar set that is entirely usable builds a job and nests it,
        // so the throw above is the rack and not the job shape.
        Job good = SqJob(new JobSettings(
            stockLengthMm: 12000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 3200,
            inventory: StockInventory.Of(new StockBatch(12000, 4), new StockBatch(6000, 1))));
        Assert.True(Nester.Nest(good).IsSuccess);
    }

    [Fact]
    public void A_rack_with_a_bar_that_cannot_hold_the_gap_and_clamp_is_rejected_naming_the_bar()
    {
        // 12 m bar: 12000 − 0 − 6000 = 6000 mm usable. 6 m bar: 6000 − 0 − 6000 = 0 mm — the
        // clamp alone consumes the bar. The 12 m reference length passes the single-length rule,
        // which is exactly how the short bar used to get onto a plan.
        ArgumentException error = Assert.Throws<ArgumentException>(() =>
            new JobSettings(
                stockLengthMm: 12000,
                startGapMm: 0,
                interPartGapMm: 3,
                rightClampDeadzoneMm: 6000,
                inventory: StockInventory.Of(new StockBatch(12000, 1), new StockBatch(6000, 1))));

        Assert.Equal("inventory", error.ParamName);
        Assert.Contains("a 6000 mm bar cannot be used", error.Message, StringComparison.Ordinal);
        Assert.Contains("start gap 0 mm + right clamp 6000 mm leave 0 mm", error.Message, StringComparison.Ordinal);
        Assert.Contains("1 × 6000 mm, 1 × 12000 mm", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("a 12000 mm bar cannot be used", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_bar_that_cannot_hold_the_clamp_is_named_in_the_rejection()
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() =>
            new JobSettings(
                stockLengthMm: 12000,
                startGapMm: 0,
                interPartGapMm: 3,
                rightClampDeadzoneMm: 6000,
                inventory: StockInventory.Of(new StockBatch(12000, 1), new StockBatch(6000, 2))));

        Assert.StartsWith(
            "a 6000 mm bar cannot be used: start gap 0 mm + right clamp 6000 mm leave 0 mm of usable length",
            error.Message,
            StringComparison.Ordinal);
        Assert.Contains("2 × 6000 mm, 1 × 12000 mm", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Guard against behaviour drift for a rack that is entirely usable: the plan must be the same
    /// bytes as the single-length plan, because a valid rack is not a new nesting rule.
    /// </summary>
    [Fact]
    public void A_rack_where_every_bar_is_usable_plans_identically_to_the_single_length()
    {
        Job plain = SqJob(new JobSettings(6000, 0, 3, 0));
        Job rack = SqJob(new JobSettings(6000, 0, 3, 0, inventory: StockInventory.Of(new StockBatch(6000, 4))));

        NestOutcome withoutInventory = Nester.Nest(plain);
        NestOutcome withRack = Nester.Nest(rack);

        Assert.Equal(4, withoutInventory.Result!.Stocks.Length);
        Assert.Equal(4, withRack.Result!.Stocks.Length);
        Assert.Equal(Shape(withoutInventory.Result), Shape(withRack.Result));
        Assert.Equal(
            withoutInventory.Result.Stocks.Select(s => s.LeftoverMm),
            withRack.Result.Stocks.Select(s => s.LeftoverMm));
        Assert.Equal(
            new[] { (6000.0, 4) },
            withRack.Result.ConsumedByLength.Select(c => (c.LengthMm, c.Count)));
    }

    /// <summary>
    /// The single-length path must be untouched: same exception, same <c>ParamName</c> (none) and
    /// the same sentence, with no mention of a rack the caller never declared.
    /// </summary>
    [Fact]
    public void The_single_length_path_keeps_its_original_message_and_never_mentions_the_rack()
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() =>
            new JobSettings(stockLengthMm: 6000, startGapMm: 5500, interPartGapMm: 0, rightClampDeadzoneMm: 500));

        Assert.Equal(
            "Start gap + right clamp deadzone must leave a positive usable span (got 5500 + 500 >= 6000).",
            error.Message);
        Assert.Null(error.ParamName);
        Assert.DoesNotContain("stock inventory", error.Message, StringComparison.Ordinal);
    }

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
                    .Select(p => $"{p.InstanceId.Value}@{p.StartXMm.ToString("F6", CultureInfo.InvariantCulture)}"))));
}
