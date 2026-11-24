using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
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
            "def-r", "Rail", null, 3, null, false,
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

    [Fact]
    public void Mixed_length_stocks_scale_each_bar_and_compute_utilization_against_actual_capacity()
    {
        var shortStock = new StockRow(
            Index: 1,
            Placements: ImmutableArray.Create(new PlacedRow("p-short", "def-1", 1500, 0)),
            WasteMm: 1500,
            CommonCutCount: 0,
            RemnantMm: 1500,
            StockLengthMm: 3000);
        var longStock = new StockRow(
            Index: 2,
            Placements: ImmutableArray.Create(new PlacedRow("p-long", "def-2", 3000, 0)),
            WasteMm: 3000,
            CommonCutCount: 0,
            RemnantMm: 3000,
            StockLengthMm: 6000);

        var result = new PrototypeResult(
            new PrototypeRunSettings("ffd", StockLengthMm: 6000, 0, 0, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(new JobReport(
                "job-mixed",
                "40x40x4",
                ImmutableArray.Create(shortStock, longStock),
                ImmutableArray<UnplacedPart>.Empty,
                0.5)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        ResultsViewModel vm = new(result);

        // Actual capacity is 3000 + 6000 = 9000, used is 1500 + 3000 = 4500 => 50.0%
        // (not 4500 / 12000 = 37.5%).
        Assert.Equal("50.0%", Value(vm, "Utilization"));

        Assert.Equal(2, vm.Stocks.Length);
        Assert.Contains("1500 / 3000 mm used", vm.Stocks[0].Meta);
        Assert.Contains("3000 / 6000 mm used", vm.Stocks[1].Meta);

        // Half-full bars on both stocks must each draw at half of BarWidth (400).
        Assert.Equal(ResultsViewModel.BarWidth * 0.5, vm.Stocks[0].Segments[0].Width, precision: 6);
        Assert.Equal(ResultsViewModel.BarWidth * 0.5, vm.Stocks[1].Segments[0].Width, precision: 6);
    }

    [Fact]
    public void Placement_lines_format_left_and_right_end_cuts()
    {
        var square = EndCutDto.From(new SquareEndCut());
        var miter45 = EndCutDto.From(new SimpleEndCut(45.0));
        var complex = new EndCutDto(
            EndCutDto.ComplexKind,
            null,
            ImmutableArray.Create(new CutFaceDto(30.0, 100.0), new CutFaceDto(60.0, 120.0)),
            null);

        var rows = ImmutableArray.Create(
            new PlacedRow("p1", "d1", 1000, 0, LeftEnd: square, RightEnd: miter45),
            new PlacedRow("p2", "d2", 1000, 1000, LeftEnd: complex, RightEnd: null));

        var stock = new StockRow(1, rows, 4000, 0, RemnantMm: 4000, StockLengthMm: 6000);
        var result = new PrototypeResult(
            new PrototypeRunSettings("ffd", 6000, 0, 0, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(new JobReport(
                "job-cuts", "40x40x4", ImmutableArray.Create(stock), ImmutableArray<UnplacedPart>.Empty, 2000.0 / 6000.0)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        ResultsViewModel vm = new(result);
        ImmutableArray<PlacementLine> placements = vm.Stocks[0].Placements;

        Assert.Equal("Square", placements[0].LeftCut);
        Assert.Equal("45.000°", placements[0].RightCut);
        Assert.Equal("2 regions: 30.000° / 60.000°", placements[1].LeftCut);
        Assert.Equal("—", placements[1].RightCut);
    }

    [Fact]
    public void Remnant_summary_distinguishes_reusable_remnant_scrap_waste_and_unclassified_leftover()
    {
        var reusable = new StockRow(
            1, ImmutableArray.Create(new PlacedRow("p1", "d1", 4550, 0)),
            WasteMm: 1450, CommonCutCount: 0, RemnantMm: 1450, StockLengthMm: 6000);
        var scrap = new StockRow(
            2, ImmutableArray.Create(new PlacedRow("p2", "d1", 5880, 0)),
            WasteMm: 120, CommonCutCount: 0, RemnantMm: 0, StockLengthMm: 6000);
        var unclassified = new StockRow(
            3, ImmutableArray.Create(new PlacedRow("p3", "d1", 5000, 0)),
            WasteMm: 1000, CommonCutCount: 0, RemnantMm: null, StockLengthMm: 6000);

        var result = new PrototypeResult(
            new PrototypeRunSettings("ffd", 6000, 0, 0, 0, "STEP", 0, RemnantThresholdMm: 300),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(new JobReport(
                "job-rem", "40x40x4",
                ImmutableArray.Create(reusable, scrap, unclassified),
                ImmutableArray<UnplacedPart>.Empty,
                0.85)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        ResultsViewModel vm = new(result);

        Assert.Equal("Reusable remnant: 1450 mm (back on rack)", vm.Stocks[0].RemnantSummary);
        Assert.Equal("Scrap waste: 120 mm (below 300 mm min)", vm.Stocks[1].RemnantSummary);
        Assert.Equal("Leftover: 1000 mm", vm.Stocks[2].RemnantSummary);
    }

    [Fact]
    public void OpenHtmlReportCommand_is_enabled_only_when_report_html_exists_and_opens_it()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "tpna-results-html-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var opened = new List<string>();
            PrototypeResult result = ResultsFixture.Create();

            var noDirVm = new ResultsViewModel(result, outputDirectory: null, openFile: opened.Add);
            Assert.False(noDirVm.OpenHtmlReportCommand.CanExecute(null));

            var missingFileVm = new ResultsViewModel(result, outputDirectory: tempDir, openFile: opened.Add);
            Assert.False(missingFileVm.OpenHtmlReportCommand.CanExecute(null));
            missingFileVm.OpenHtmlReportCommand.Execute(null);
            Assert.Empty(opened);

            string htmlPath = Path.Combine(tempDir, "report.html");
            File.WriteAllText(htmlPath, "<html></html>");

            var readyVm = new ResultsViewModel(result, outputDirectory: tempDir, openFile: opened.Add);
            Assert.True(readyVm.OpenHtmlReportCommand.CanExecute(null));
            readyVm.OpenHtmlReportCommand.Execute(null);
            Assert.Equal(htmlPath, Assert.Single(opened));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Bar_zones_scale_start_gap_right_clamp_and_reusable_remnant_per_stock_length()
    {
        var stockWithZones = new StockRow(
            Index: 1,
            Placements: ImmutableArray.Create(new PlacedRow("p1", "d1", 1000, 150)),
            WasteMm: 1500,
            CommonCutCount: 0,
            RemnantMm: 1500,
            StockLengthMm: 3000);
        var stockNoRemnant = new StockRow(
            Index: 2,
            Placements: ImmutableArray.Create(new PlacedRow("p2", "d1", 5500, 150)),
            WasteMm: 50,
            CommonCutCount: 0,
            RemnantMm: 0,
            StockLengthMm: 6000);

        var result = new PrototypeResult(
            new PrototypeRunSettings("ffd", 6000, StartGapMm: 150, InterPartGapMm: 0, RightClampDeadzoneMm: 300, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(new JobReport(
                "job-zones", "40x40x4",
                ImmutableArray.Create(stockWithZones, stockNoRemnant),
                ImmutableArray<UnplacedPart>.Empty,
                0.7)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        ResultsViewModel vm = new(result);

        // Stock 1 (3000 mm): startGap = 150/3000*800 = 40; clamp = 300/3000*800 = 80 at X=720;
        // remnant = 1500/3000*800 = 400 ending at X=720 => RemnantX = 320.
        StockResultView s1 = vm.Stocks[0];
        Assert.Equal(40.0, s1.StartGapWidth, precision: 6);
        Assert.Equal(80.0, s1.RightClampWidth, precision: 6);
        Assert.Equal(720.0, s1.RightClampX, precision: 6);
        Assert.Equal(400.0, s1.RemnantWidth, precision: 6);
        Assert.Equal(320.0, s1.RemnantX, precision: 6);

        // Stock 2 (6000 mm): startGap = 20; clamp = 40 at X=760; remnant = 0.
        StockResultView s2 = vm.Stocks[1];
        Assert.Equal(20.0, s2.StartGapWidth, precision: 6);
        Assert.Equal(40.0, s2.RightClampWidth, precision: 6);
        Assert.Equal(760.0, s2.RightClampX, precision: 6);
        Assert.Equal(0.0, s2.RemnantWidth, precision: 6);
        Assert.Equal(0.0, s2.RemnantX, precision: 6);
    }

    [Fact]
    public void SelectInstanceCommand_syncs_SelectedPlacement_and_SelectedInstanceId()
    {
        ResultsViewModel vm = new(ResultsFixture.Create());
        StockResultView stock = vm.Stocks[0];
        var changed = new List<string?>();
        stock.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        string targetId = stock.Placements[2].InstanceId;
        stock.SelectInstanceCommand.Execute(targetId);

        Assert.Equal(stock.Placements[2], stock.SelectedPlacement);
        Assert.Equal(targetId, stock.SelectedInstanceId);
        Assert.Contains(nameof(StockResultView.SelectedPlacement), changed);
        Assert.Contains(nameof(StockResultView.SelectedInstanceId), changed);

        stock.SelectedPlacement = stock.Placements[0];
        Assert.Equal(stock.Placements[0].InstanceId, stock.SelectedInstanceId);

        stock.SelectInstanceCommand.Execute("unknown-id");
        Assert.Null(stock.SelectedPlacement);
        Assert.Null(stock.SelectedInstanceId);
    }

    [Fact]
    public void InspectStockIn3DCommand_raises_InspectStockIn3DRequested_with_job_and_stock_index()
    {
        ResultsViewModel vm = new(ResultsFixture.Create());
        var requests = new List<(string JobId, int StockIndex)>();
        vm.InspectStockIn3DRequested += (_, target) => requests.Add(target);

        vm.Stocks[1].InspectStockIn3DCommand.Execute(null);
        vm.InspectStockIn3DCommand.Execute(vm.Stocks[2]);

        Assert.Equal(new[] { ("job-1", 2), ("job-1", 3) }, requests);
    }

    [Fact]
    public void SaveRemnantsCommand_persists_remnants_sets_message_and_raises_event()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "tpna-results-rem-" + Guid.NewGuid().ToString("N"));
        string remnantsPath = Path.Combine(tempDir, "remnants.json");
        try
        {
            var noRemnantsVm = new ResultsViewModel(ResultsFixture.Create(), remnantsStorePath: remnantsPath);
            Assert.False(noRemnantsVm.SaveRemnantsCommand.CanExecute(null));
            Assert.False(noRemnantsVm.HasRemnantsSavedMessage);

            var stock1 = new StockRow(
                1, ImmutableArray.Create(new PlacedRow("p1", "d1", 4500, 0)),
                WasteMm: 1500, CommonCutCount: 0, RemnantMm: 1500, StockLengthMm: 6000);
            var stock2 = new StockRow(
                2, ImmutableArray.Create(new PlacedRow("p2", "d1", 4800, 0)),
                WasteMm: 1200, CommonCutCount: 0, RemnantMm: 1200, StockLengthMm: 6000);
            var stock3 = new StockRow(
                3, ImmutableArray.Create(new PlacedRow("p3", "d1", 5900, 0)),
                WasteMm: 100, CommonCutCount: 0, RemnantMm: 0, StockLengthMm: 6000);

            var result = new PrototypeResult(
                new PrototypeRunSettings("best-fit", 6000, 0, 0, 0, "STEP", 0, RemnantThresholdMm: 300),
                ImmutableArray<DefinitionReport>.Empty,
                ImmutableArray.Create(new JobReport(
                    "job-rem", "Square 40x40x4",
                    ImmutableArray.Create(stock1, stock2, stock3),
                    ImmutableArray<UnplacedPart>.Empty,
                    0.85)),
                ImmutableArray<BlockedDefinition>.Empty,
                ImmutableArray<string>.Empty);

            int savedEvents = 0;
            var vm = new ResultsViewModel(result, remnantsStorePath: remnantsPath);
            vm.RemnantsSaved += (_, _) => savedEvents++;

            Assert.True(vm.SaveRemnantsCommand.CanExecute(null));
            vm.SaveRemnantsCommand.Execute(null);

            Assert.Equal(1, savedEvents);
            Assert.True(vm.HasRemnantsSavedMessage);
            Assert.Contains("Saved 2 reusable remnants to rack inventory", vm.RemnantsSavedMessage);
            Assert.Contains("REM-SQUARE-40X40X4-001", vm.RemnantsSavedMessage);
            Assert.Contains("REM-SQUARE-40X40X4-002", vm.RemnantsSavedMessage);

            ImmutableArray<RemnantStockItem> persisted = RemnantInventoryStore.LoadFrom(remnantsPath);
            Assert.Equal(2, persisted.Length);
            Assert.Equal(1500, persisted[0].LengthMm);
            Assert.Equal(1200, persisted[1].LengthMm);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void StrategyComparisons_maps_job_strategy_summaries()
    {
        var plainVm = new ResultsViewModel(ResultsFixture.Create());
        Assert.False(plainVm.HasStrategyComparisons);
        Assert.Empty(plainVm.StrategyComparisons);

        var summaries = ImmutableArray.Create(
            new StrategySummary("ffd", "First fit decreasing", Stocks: 3, Unplaced: 0, Utilization: 0.78, LongestRemnantMm: 900, IsSelected: false),
            new StrategySummary("best-fit", "Best fit decreasing", Stocks: 2, Unplaced: 0, Utilization: 0.91, LongestRemnantMm: 1100, IsSelected: true),
            new StrategySummary("random", "Randomised best fit", Stocks: 2, Unplaced: 0, Utilization: 0.90, LongestRemnantMm: 1050, IsSelected: false));

        var result = new PrototypeResult(
            new PrototypeRunSettings("auto", 6000, 0, 0, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(new JobReport(
                "job-auto",
                "RectangularTube 40x40x4",
                ImmutableArray<StockRow>.Empty,
                ImmutableArray<UnplacedPart>.Empty,
                0.91,
                StrategyComparisons: summaries)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        var vm = new ResultsViewModel(result);

        Assert.True(vm.HasStrategyComparisons);
        StrategyComparisonGroup group = Assert.Single(vm.StrategyComparisons);
        Assert.Equal("job-auto", group.JobId);
        Assert.Equal("RectangularTube 40x40x4", group.CrossSection);
        Assert.Equal(3, group.Rows.Length);
        Assert.Single(group.Rows, r => r.IsSelected && r.StrategyKey == "best-fit");
    }

    private static string Value(ResultsViewModel vm, string label) =>
        vm.Summary.Single(c => c.Label == label).Value;
}
