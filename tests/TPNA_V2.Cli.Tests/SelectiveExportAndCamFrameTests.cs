using System.Collections.Immutable;
using TPNA_V2.Application;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Cli.Tests;

/// <summary>
/// Phase 7A unit tests for selective stock export, CAM frame convention forwarding in
/// <see cref="ExportService.BuildRequest"/>, and <c>--frame</c> / <c>--stock</c> parsing in
/// <see cref="ExportCommand"/>.
/// </summary>
public sealed class SelectiveExportAndCamFrameTests
{
    private static ExportPlan SamplePlan()
    {
        string srcA = Path.Combine(Path.GetTempPath(), "partA.step");
        string srcB = Path.Combine(Path.GetTempPath(), "partB.step");

        var definitions = ImmutableArray.Create(
            new PlanDefinition("A", "PartA", 3, srcA, PlacementReady: true),
            new PlanDefinition("B", "PartB", 2, srcB, PlacementReady: true));

        var job1 = new PlanJob("JOB_SQ40", ImmutableArray.Create(
            new PlanStock(1, ImmutableArray.Create(new PlanPlacement("A#1", "A", 500, 0)), 6000),
            new PlanStock(2, ImmutableArray.Create(new PlanPlacement("A#2", "A", 500, 0)), 6000)));

        var job2 = new PlanJob("JOB_R60x40", ImmutableArray.Create(
            new PlanStock(1, ImmutableArray.Create(new PlanPlacement("B#1", "B", 800, 0)), 6000)));

        return new ExportPlan(
            Strategy: "BFD",
            Format: "STEP",
            StockLengthMm: 6000,
            StartGapMm: 0,
            InterPartGapMm: 0,
            RightClampDeadzoneMm: 0,
            Definitions: definitions,
            Jobs: ImmutableArray.Create(job1, job2));
    }

    [Fact]
    public void BuildRequest_filters_selected_stocks_and_forwards_frame_convention()
    {
        ExportPlan plan = SamplePlan();
        var selected = new HashSet<(string JobId, int StockIndex)>
        {
            ("JOB_SQ40", 2),
            ("JOB_R60x40", 1),
        };

        ExportRequest request = ExportService.BuildRequest(
            plan,
            Path.GetTempPath(),
            emitPreviewMesh: true,
            frameConvention: ExportProtocol.FramePlusZStart,
            selectedStocks: selected);

        Assert.Equal(ExportProtocol.FramePlusZStart, request.FrameConvention);
        Assert.True(request.EmitPreviewMesh);
        Assert.Equal(2, request.Stocks.Length);
        Assert.Equal(("JOB_SQ40", 2), (request.Stocks[0].JobId, request.Stocks[0].Index));
        Assert.Equal(("JOB_R60x40", 1), (request.Stocks[1].JobId, request.Stocks[1].Index));
    }

    [Fact]
    public void BuildRequest_throws_when_selected_stocks_match_nothing()
    {
        ExportPlan plan = SamplePlan();
        var selected = new HashSet<(string JobId, int StockIndex)>
        {
            ("NON_EXISTENT", 99),
        };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            ExportService.BuildRequest(plan, Path.GetTempPath(), selectedStocks: selected));

        Assert.Equal("no stocks selected for export", ex.Message);
    }

    [Fact]
    public void ExportCommand_parses_frame_and_repeatable_stock_flags()
    {
        string[] args =
        {
            "--plan", "plan.json",
            "--out", "out_dir",
            "--frame", "PLUS-Z-START",
            "--stock", "JOB_SQ40:1",
            "--stock", "JOB_R60x40:2",
        };

        ExportCommand.Parse(
            args,
            out _,
            out _,
            out _,
            out _,
            out _,
            out string? frame,
            out IReadOnlySet<(string JobId, int StockIndex)>? stocks);

        Assert.Equal(ExportProtocol.FramePlusZStart, frame);
        Assert.NotNull(stocks);
        Assert.Equal(2, stocks!.Count);
        Assert.Contains(("JOB_SQ40", 1), stocks);
        Assert.Contains(("JOB_R60x40", 2), stocks);
    }

    [Theory]
    [InlineData("plus-x-start", ExportProtocol.FramePlusXStart)]
    [InlineData("plus-x-end", ExportProtocol.FramePlusXEnd)]
    [InlineData("plus-z-start", ExportProtocol.FramePlusZStart)]
    public void ExportCommand_parses_all_supported_frame_conventions(string cliArg, string expected)
    {
        ExportCommand.Parse(
            new[] { "--plan", "plan.json", "--out", "out_dir", "--frame", cliArg },
            out _, out _, out _, out _, out _,
            out string? frame,
            out IReadOnlySet<(string JobId, int StockIndex)>? stocks);

        Assert.Equal(expected, frame);
        Assert.Null(stocks);
    }

    [Theory]
    [InlineData("--frame", "invalid-frame")]
    [InlineData("--stock", "JOB_NO_COLON")]
    [InlineData("--stock", ":1")]
    [InlineData("--stock", "JOB:notanumber")]
    [InlineData("--stock", "JOB:-1")]
    public void ExportCommand_rejects_invalid_frame_or_stock_arguments(string flag, string value)
    {
        Assert.Throws<ArgumentException>(() => ExportCommand.Parse(
            new[] { "--plan", "plan.json", "--out", "out_dir", flag, value },
            out _, out _, out _, out _, out _, out _, out _));
    }
}
