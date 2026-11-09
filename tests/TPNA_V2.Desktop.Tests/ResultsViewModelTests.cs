using System.Collections.Immutable;
using System.Linq;
using TPNA_V2.Application;
using TPNA_V2.Desktop.ViewModels;
using TPNA_V2.Domain;

namespace TPNA_V2.Desktop.Tests;

public sealed class ResultsViewModelTests
{
    [Fact]
    public void Summary_counts_and_utilization_are_formatted_from_the_result()
    {
        ResultsViewModel vm = new(ResultsFixture.Create());

        Assert.True(vm.HasResult);
        Assert.Equal(
            new[] { "Stocks", "Placed", "Unplaced", "Blocked", "Review", "Utilization", "Shared cuts" },
            vm.Summary.Select(c => c.Label));

        Assert.Equal("4", Value(vm, "Stocks"));
        Assert.Equal("19", Value(vm, "Placed"));
        Assert.Equal("0", Value(vm, "Unplaced"));
        Assert.Equal("0", Value(vm, "Blocked"));
        Assert.Equal("0", Value(vm, "Review"));
        Assert.Equal("79.2%", Value(vm, "Utilization"));
        Assert.Equal("1", Value(vm, "Shared cuts"));
        Assert.Equal("19 parts placed on 4 stock bars.", vm.Headline);
    }

    [Fact]
    public void Detail_and_stock_meta_use_the_singular_for_one_shared_cut()
    {
        ResultsViewModel vm = new(ResultsFixture.Create());

        Assert.Contains("1 common cut", vm.Detail);
        Assert.DoesNotContain("common cuts", vm.Detail);
        Assert.Contains("1 shared cut", vm.Stocks[0].Meta);
        Assert.DoesNotContain("shared cuts", vm.Stocks[0].Meta);
    }

    [Fact]
    public void Every_stock_has_a_bar_and_an_ordered_placements_table()
    {
        ResultsViewModel vm = new(ResultsFixture.Create());

        Assert.Equal(4, vm.Stocks.Length);
        Assert.Equal(new[] { 5, 5, 5, 4 }, vm.Stocks.Select(s => s.Placements.Length));
        Assert.Equal(19, vm.Stocks.Sum(s => s.Segments.Length));

        StockResultView first = vm.Stocks[0];
        Assert.Equal("Stock 1 · job-1", first.Title);
        Assert.Equal(
            new[] { "0", "1000", "2000", "3000", "4000" },
            first.Placements.Select(p => p.Start));
        Assert.Equal(string.Empty, first.Placements[0].SharedCut);
        Assert.Equal("shared", first.Placements[1].SharedCut);
        Assert.True(first.Segments[1].SharedCutBefore);
        Assert.NotNull(first.Segments[1].Stroke);
        Assert.All(vm.Stocks.Skip(1).SelectMany(s => s.Segments), s => Assert.Null(s.Stroke));
    }

    [Fact]
    public void Attention_list_carries_every_reason()
    {
        var unplaced = ImmutableArray.Create(new UnplacedPart(new PartInstanceId("too-long"), 7200, "part exceeds stock"));
        var blocked = ImmutableArray.Create(new BlockedDefinition("def-b", "Bracket", 2, "no source file"));
        var definitions = ImmutableArray.Create(new DefinitionReport(
            "def-r", "Rail", null, 3, null, null, false,
            ImmutableArray.Create("length mismatch"), ImmutableArray<string>.Empty));

        var result = new PrototypeResult(
            new PrototypeRunSettings("ffd", 6000, 0, 0, 0, "STEP", 0),
            definitions,
            ImmutableArray.Create(new JobReport(
                "job-9", "40x40x4", ImmutableArray<StockRow>.Empty, unplaced, 0)),
            blocked,
            ImmutableArray.Create("kerf exceeds gap"));

        ResultsViewModel vm = new(result);
        AttentionItem[] items = vm.Attention.ToArray();

        Assert.Contains(items, i => i.Kind == "Unplaced" && i.Title.Contains("too-long") && i.Reason == "part exceeds stock");
        Assert.Contains(items, i => i.Kind == "Blocked" && i.Reason == "no source file");
        Assert.Contains(items, i => i.Kind == "Review" && i.Reason == "length mismatch");
        Assert.Contains(items, i => i.Kind == "Warning" && i.Title == "kerf exceeds gap");
        Assert.Equal("3", Value(vm, "Review"));
    }

    [Fact]
    public void No_result_renders_empty_state_without_bars()
    {
        ResultsViewModel vm = new(null);

        Assert.False(vm.HasResult);
        Assert.True(vm.IsEmpty);
        Assert.Empty(vm.Summary);
        Assert.Empty(vm.Stocks);
        Assert.Empty(vm.Attention);
        Assert.Equal("No completed run yet.", vm.Headline);
        Assert.Equal(string.Empty, vm.AttentionSummary);
    }

    [Fact]
    public void Result_with_no_stocks_reports_zero_utilization_instead_of_dividing_by_zero()
    {
        var result = new PrototypeResult(
            new PrototypeRunSettings("ffd", 6000, 0, 0, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(new JobReport(
                "job-empty", "40x40x4", ImmutableArray<StockRow>.Empty, ImmutableArray<UnplacedPart>.Empty, 0)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        ResultsViewModel vm = new(result);

        Assert.Empty(vm.Stocks);
        Assert.Equal("0.0%", Value(vm, "Utilization"));
        Assert.Equal("No parts need attention.", vm.AttentionSummary);
    }

    private static string Value(ResultsViewModel vm, string label) =>
        vm.Summary.Single(c => c.Label == label).Value;
}
