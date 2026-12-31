using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Argent.Application;
using Argent.Cli;
using Argent.Recognition.Isolation.Export;
using Argent.Domain;

namespace Argent.Cli.Tests;

/// <summary>
/// The plan reader is the export command's only input: it must accept exactly what
/// <c>argent nest</c> writes, and it must reject a plan that predates the export provenance
/// (or any plan whose placements cannot be trusted) with a message an operator can act on.
/// Every test writes its own temp plan — nothing here depends on <c>out/</c>.
/// </summary>
[Collection("RecognitionCache")]
public class PlanDocumentTests : IDisposable
{
    private static readonly string SourceA = Path.GetFullPath(Path.Combine("parts", "A.step"));
    private static readonly string SourceB = Path.GetFullPath(Path.Combine("parts", "B.step"));
    private readonly List<string> _tempDirectories = new();

    public void Dispose()
    {
        foreach (string directory in _tempDirectories)
        {
            if (Directory.Exists(directory))
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    [Fact]
    public void A_minimal_plan_loads_with_its_settings_definitions_and_placements()
    {
        string path = WritePlan($$"""
        {
          "settings": {
            "units": "mm",
            "axis": "+X",
            "strategy": "best-fit",
            "stockLengthMm": 6000,
            "startGapMm": 0,
            "interPartGapMm": 3,
            "rightClampDeadzoneMm": 0,
            "format": "STEP"
          },
          "totals": { "stocks": 1, "unplaced": 0, "blocked": 0, "definitionsNotReady": 0 },
          "definitions": [
            {
              "id": "A", "name": "A", "quantity": 2,
              "measuredLengthMm": 1000,
              "placementReady": true, "sourcePath": {{JsonSerializer.Serialize(SourceA)}},
              "failures": [], "warnings": []
            },
            {
              "id": "B", "name": "B", "quantity": 1,
              "measuredLengthMm": 1000,
              "placementReady": true, "sourcePath": {{JsonSerializer.Serialize(SourceB)}},
              "failures": [], "warnings": []
            }
          ],
          "blocked": [],
          "jobs": [
            {
              "id": "J1", "crossSection": "RectangularTube 40x40x4", "utilization": 0.33,
              "stocks": [
                {
                  "index": 1,
                  "wasteMm": 3997,
                  "placements": [
                    { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 },
                    { "instanceId": "A#2", "definitionId": "A", "lengthMm": 1000, "startMm": 1003, "endMm": 2003 }
                  ]
                }
              ],
              "unplaced": []
            }
          ],
          "warnings": []
        }
        """);

        ExportPlan plan = PlanDocument.Load(path);

        Assert.Equal("best-fit", plan.Strategy);
        Assert.Equal("STEP", plan.Format);
        Assert.Equal(6000, plan.StockLengthMm);
        Assert.Equal(2, plan.Definitions.Length);

        Assert.Equal("A", plan.Definitions[0].Id);
        Assert.Equal(2, plan.Definitions[0].Quantity);
        Assert.True(plan.Definitions[0].PlacementReady);
        Assert.Equal(SourceA, plan.Definitions[0].SourcePath);
        Assert.Equal(SourceB, plan.Definitions[1].SourcePath);

        PlanJob job = Assert.Single(plan.Jobs);
        Assert.Equal("J1", job.Id);
        PlanStock stock = Assert.Single(job.Stocks);
        Assert.Equal(1, stock.Index);
        Assert.Equal(2, stock.Placements.Length);
        Assert.Equal("A#1", stock.Placements[0].InstanceId);
        Assert.Equal("A", stock.Placements[0].DefinitionId);
        Assert.Equal(1000, stock.Placements[0].LengthMm);
        Assert.Equal(0, stock.Placements[0].StartMm);
        Assert.Equal(1003, stock.Placements[1].StartMm);
    }

    [Fact]
    public void A_placement_referencing_an_unknown_definition_is_rejected_naming_the_instance()
    {
        string path = WritePlan(MinimalJson(placements: """
            { "instanceId": "A#9", "definitionId": "ZZ", "lengthMm": 1000, "startMm": 0, "endMm": 1000 }
            """));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#9", ex.Message);
        Assert.Contains("ZZ", ex.Message);
    }

    [Fact]
    public void A_placement_ready_definition_without_a_source_path_is_rejected()
    {
        // The shape `argent nest` wrote BEFORE export support existed: no sourcePath at all.
        string path = WritePlan($$"""
        {
          "settings": { "strategy": "best-fit", "format": "STEP", "stockLengthMm": 6000 },
          "definitions": [
            { "id": "A", "name": "A", "quantity": 1, "placementReady": true }
          ],
          "jobs": [
            {
              "id": "J1",
              "stocks": [
                {
                  "index": 1,
                  "placements": [
                    { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0 }
                  ]
                }
              ]
            }
          ]
        }
        """);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("sourcePath", ex.Message);
        Assert.Contains("A", ex.Message);
    }

    [Fact]
    public void A_placement_ending_beyond_the_stock_length_is_rejected()
    {
        string path = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 5500, "endMm": 6500 }
            """,
            stockLengthMm: 6000));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#1", ex.Message);
        Assert.Contains("6000", ex.Message);
    }

    [Fact]
    public void A_job_with_no_stocks_is_skipped_with_a_warning()
    {
        // A job with an empty 'stocks' array is a normal outcome: every one of its parts was
        // too long to fit, so nothing was placed. It must not make the whole plan unexportable.
        string path = WritePlan($$"""
        {
          "settings": { "strategy": "best-fit", "format": "STEP", "stockLengthMm": 6000 },
          "definitions": [
            {
              "id": "A", "name": "A", "quantity": 1,
              "placementReady": true, "sourcePath": {{JsonSerializer.Serialize(SourceA)}}
            }
          ],
          "jobs": [
            { "id": "J-empty", "crossSection": "RectangularTube 60x40x4", "stocks": [], "unplaced": [] },
            {
              "id": "J1",
              "stocks": [
                {
                  "index": 1,
                  "placements": [
                    { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 }
                  ]
                }
              ]
            }
          ]
        }
        """);

        TextWriter originalError = Console.Error;
        var captured = new StringWriter();
        Console.SetError(captured);
        ExportPlan plan;
        try
        {
            plan = PlanDocument.Load(path);
        }
        finally
        {
            Console.SetError(originalError);
        }

        PlanJob job = Assert.Single(plan.Jobs);
        Assert.Equal("J1", job.Id);
        Assert.Single(job.Stocks);
        Assert.Contains("warning: job 'J-empty' has no stocks; skipped", captured.ToString());
    }

    [Fact]
    public void A_plan_whose_every_job_has_no_stocks_is_still_rejected()
    {
        string path = WritePlan($$"""
        {
          "settings": { "strategy": "best-fit", "format": "STEP", "stockLengthMm": 6000 },
          "definitions": [
            {
              "id": "A", "name": "A", "quantity": 1,
              "placementReady": true, "sourcePath": {{JsonSerializer.Serialize(SourceA)}}
            }
          ],
          "jobs": [
            { "id": "J-empty-1", "stocks": [], "unplaced": [] },
            { "id": "J-empty-2", "stocks": [], "unplaced": [] }
          ]
        }
        """);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("no stock", ex.Message);
    }

    [Fact]
    public void A_placement_starting_inside_the_start_gap_is_rejected()
    {
        string path = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 2, "endMm": 1002 }
            """,
            extraSettings: """ , "startGapMm": 5"""));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#1", ex.Message);
        Assert.Contains("start gap", ex.Message);
    }

    [Fact]
    public void A_placement_ending_inside_the_right_clamp_deadzone_is_rejected()
    {
        string path = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 980, "startMm": 5000, "endMm": 5980 }
            """,
            extraSettings: """ , "rightClampDeadzoneMm": 50"""));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#1", ex.Message);
        Assert.Contains("5950", ex.Message);
        Assert.Contains("deadzone", ex.Message);
    }

    [Fact]
    public void Overlapping_placements_in_one_stock_are_rejected()
    {
        string path = WritePlan(MinimalJson(placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 },
            { "instanceId": "A#2", "definitionId": "A", "lengthMm": 1000, "startMm": 500, "endMm": 1500 }
            """));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#2", ex.Message);
        Assert.Contains("starts -500.000000 mm after the previous part", ex.Message);
    }

    [Fact]
    public void A_placement_closer_than_the_inter_part_gap_is_rejected()
    {
        // 0.5 mm between the two, where the settings require 3 mm.
        string path = WritePlan(MinimalJson(placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 },
            { "instanceId": "A#2", "definitionId": "A", "lengthMm": 1000, "startMm": 1000.5, "endMm": 2000.5 }
            """,
            extraSettings: """ , "interPartGapMm": 3"""));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#2", ex.Message);
        Assert.Contains("3", ex.Message);
    }

    [Fact]
    public void A_stock_repeating_an_instance_id_is_rejected()
    {
        string path = WritePlan(MinimalJson(placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 },
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 1003, "endMm": 2003 }
            """,
            extraSettings: """ , "interPartGapMm": 3"""));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#1", ex.Message);
        Assert.Contains("more than once", ex.Message);
    }

    [Fact]
    public void A_valid_plan_with_a_start_gap_and_a_clamp_deadzone_still_loads()
    {
        string path = WritePlan(MinimalJson(placements: """
            { "instanceId": "A#2", "definitionId": "A", "lengthMm": 1000, "startMm": 1013, "endMm": 2013 },
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 10, "endMm": 1010 }
            """,
            extraSettings: """ , "startGapMm": 10, "interPartGapMm": 3, "rightClampDeadzoneMm": 20"""));

        ExportPlan plan = PlanDocument.Load(path);

        Assert.Equal(10, plan.StartGapMm);
        Assert.Equal(3, plan.InterPartGapMm);
        Assert.Equal(20, plan.RightClampDeadzoneMm);

        PlanStock stock = Assert.Single(Assert.Single(plan.Jobs).Stocks);
        Assert.Equal(2, stock.Placements.Length);
        // Sorted by start, so the export sees them in machine order whatever the file's order was.
        Assert.Equal("A#1", stock.Placements[0].InstanceId);
        Assert.Equal(10, stock.Placements[0].StartMm);
        Assert.Equal("A#2", stock.Placements[1].InstanceId);
    }

    [Fact]
    public void A_separation_of_gap_plus_kerf_loads()
    {
        // gap 3 + kerf 2 = 5 mm between two separately cut neighbours.
        string path = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 },
            { "instanceId": "A#2", "definitionId": "A", "lengthMm": 1000, "startMm": 1005, "endMm": 2005 }
            """,
            extraSettings: """ , "interPartGapMm": 3, "kerfMm": 2"""));

        ExportPlan plan = PlanDocument.Load(path);

        Assert.Equal(2, plan.KerfMm);
        Assert.Equal(2, Assert.Single(Assert.Single(plan.Jobs).Stocks).Placements.Length);
    }

    [Fact]
    public void A_separation_below_gap_plus_kerf_is_rejected()
    {
        // 3 mm where the settings require one gap plus one kerf: 5 mm.
        string path = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 },
            { "instanceId": "A#2", "definitionId": "A", "lengthMm": 1000, "startMm": 1003, "endMm": 2003 }
            """,
            extraSettings: """ , "interPartGapMm": 3, "kerfMm": 2"""));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#2", ex.Message);
        Assert.Contains("below the required 5.000000 mm", ex.Message);
    }

    [Fact]
    public void A_shared_cut_needs_only_one_kerf()
    {
        // 2 mm is below gap + kerf, but one cut serves both neighbours, so one kerf is enough.
        string path = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 },
            { "instanceId": "A#2", "definitionId": "A", "lengthMm": 1000, "startMm": 1002, "endMm": 2002,
              "commonCutPartnerId": "A#1" }
            """,
            extraSettings: """ , "interPartGapMm": 3, "kerfMm": 2"""));

        ExportPlan plan = PlanDocument.Load(path);

        Assert.Equal(2, Assert.Single(Assert.Single(plan.Jobs).Stocks).Placements.Length);
    }

    [Fact]
    public void A_shared_cut_closer_than_one_kerf_is_rejected()
    {
        string path = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 },
            { "instanceId": "A#2", "definitionId": "A", "lengthMm": 1000, "startMm": 1001, "endMm": 2001,
              "commonCutPartnerId": "A#1" }
            """,
            extraSettings: """ , "interPartGapMm": 3, "kerfMm": 2"""));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#2", ex.Message);
        Assert.Contains("below the required 2.000000 mm", ex.Message);
    }

    [Fact]
    public void A_plan_without_kerf_still_loads_when_the_separations_equal_the_gap()
    {
        // An artefact written before kerf was recorded: no kerfMm key at all.
        string path = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 },
            { "instanceId": "A#2", "definitionId": "A", "lengthMm": 1000, "startMm": 1003, "endMm": 2003 }
            """,
            extraSettings: """ , "interPartGapMm": 3"""));

        ExportPlan plan = PlanDocument.Load(path);

        Assert.Equal(0, plan.KerfMm);
        Assert.Equal(2, Assert.Single(Assert.Single(plan.Jobs).Stocks).Placements.Length);
    }

    [Fact]
    public void A_plan_with_end_cuts_loads_and_projects_the_same_placements_for_export()
    {
        // A real plan, written by the only writer there is, then read back exactly as
        // `argent export` does. The new end-cut keys must not move a station, a length or a
        // source path: export is a projection of the plan, not of the cut schedule.
        var rows = ImmutableArray.Create(
            new PlacedRow("A#1", "A", 1000, 0, null,
                LeftEnd: EndCutDto.From(new SquareEndCut()),
                RightEnd: EndCutDto.From(new SimpleEndCut(35.862))),
            new PlacedRow("A#2", "A", 1000, 1003, null,
                LeftEnd: EndCutDto.From(new SimpleEndCut(35.862)),
                RightEnd: EndCutDto.From(new ComplexEndCut(new[]
                {
                    new CutFaceRegion(54.138, 537.84),
                    new CutFaceRegion(35.862, 317.84),
                }))));

        var job = new JobReport(
            "J1", "RectangularTube 40x40x4",
            ImmutableArray.Create(new StockRow(1, rows, WasteMm: 3997, CommonCutCount: 0)),
            ImmutableArray<UnplacedPart>.Empty, 0.33);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray.Create(new DefinitionReport(
                "A", "A", SourceA, 2, 1000, true,
                ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string directory = Path.Combine(Path.GetTempPath(), "argent-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);

            ExportPlan plan = PlanDocument.Load(Path.Combine(directory, "plan.json"));
            PlanStock stock = Assert.Single(Assert.Single(plan.Jobs).Stocks);
            Assert.Equal(2, stock.Placements.Length);
            Assert.Equal(1003, stock.Placements[1].StartMm);

            ExportRequest request = ExportService.BuildRequest(plan, directory);
            ExportStockDto exportStock = Assert.Single(request.Stocks);
            Assert.Equal(2, exportStock.Items.Length);
            Assert.Equal("A#1", exportStock.Items[0].InstanceId);
            Assert.Equal(0, exportStock.Items[0].StartMm);
            Assert.Equal(1000, exportStock.Items[0].ExpectedLengthMm);
            Assert.Equal(SourceA, exportStock.Items[0].SourcePath);
            Assert.Equal(1003, exportStock.Items[1].StartMm);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_plan_with_inventory_and_remnant_keys_still_loads_for_export()
    {
        // Gap 3 adds stockInventory/remnantThresholdMm/consumed/leftoverMm/remnantMm to plan.json.
        // `argent export` reads placements and source paths only, so the new keys must be ignored —
        // proven here against a plan the only writer actually produced, not a hand-written one.
        var rows = ImmutableArray.Create(
            new PlacedRow("A#1", "A", 1000, 0),
            new PlacedRow("A#2", "A", 1000, 1003));
        var job = new JobReport(
            "J1", "RectangularTube 40x40x4",
            ImmutableArray.Create(new StockRow(
                1, rows, WasteMm: 3997, CommonCutCount: 0, RemnantMm: 3997, StockLengthMm: 6000)),
            ImmutableArray<UnplacedPart>.Empty,
            0.33,
            ImmutableArray.Create(new StockConsumption(6000, 1)));
        var result = new PrototypeResult(
            new PrototypeRunSettings(
                "best-fit", 6000, 0, 3, 0, "STEP", 0,
                Inventory: StockInventory.Of(new StockBatch(6000, 2), new StockBatch(12000, 1)),
                RemnantThresholdMm: 300),
            ImmutableArray.Create(new DefinitionReport(
                "A", "A", SourceA, 2, 1000, true,
                ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string directory = Path.Combine(Path.GetTempPath(), "argent-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);
            string json = File.ReadAllText(Path.Combine(directory, "plan.json"));
            Assert.Contains("\"count\": 2", json);

            ExportPlan plan = PlanDocument.Load(Path.Combine(directory, "plan.json"));
            PlanStock stock = Assert.Single(Assert.Single(plan.Jobs).Stocks);
            Assert.Equal(2, stock.Placements.Length);
            Assert.Equal(1003, stock.Placements[1].StartMm);

            ExportRequest request = ExportService.BuildRequest(plan, directory);
            ExportStockDto exportStock = Assert.Single(request.Stocks);
            Assert.Equal(2, exportStock.Items.Length);
            Assert.Equal(SourceA, exportStock.Items[0].SourcePath);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_mixed_length_plan_loads_per_stock_lengths_and_export_request_passes_each_bars_actual_length()
    {
        var stock1Rows = ImmutableArray.Create(new PlacedRow("A#1", "A", 2500, 0));
        var stock2Rows = ImmutableArray.Create(new PlacedRow("B#1", "B", 5000, 0));

        var job = new JobReport(
            "J1", "RectangularTube 40x40x4",
            ImmutableArray.Create(
                new StockRow(1, stock1Rows, WasteMm: 500, CommonCutCount: 0, RemnantMm: 500, StockLengthMm: 3000),
                new StockRow(2, stock2Rows, WasteMm: 1000, CommonCutCount: 0, RemnantMm: 1000, StockLengthMm: 6000)),
            ImmutableArray<UnplacedPart>.Empty,
            7500.0 / 9000.0,
            ImmutableArray.Create(new StockConsumption(3000, 1), new StockConsumption(6000, 1)));

        var result = new PrototypeResult(
            new PrototypeRunSettings(
                "best-fit", 6000, 0, 3, 0, "STEP", 0,
                Inventory: StockInventory.Of(new StockBatch(3000, 1), new StockBatch(6000, 2)),
                RemnantThresholdMm: 300),
            ImmutableArray.Create(
                new DefinitionReport(
                    "A", "A", SourceA, 1, 2500, true,
                    ImmutableArray<string>.Empty, ImmutableArray<string>.Empty),
                new DefinitionReport(
                    "B", "B", SourceB, 1, 5000, true,
                    ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string directory = Path.Combine(Path.GetTempPath(), "argent-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);

            ExportPlan plan = PlanDocument.Load(Path.Combine(directory, "plan.json"));
            PlanJob loadedJob = Assert.Single(plan.Jobs);
            Assert.Equal(2, loadedJob.Stocks.Length);
            Assert.Equal(3000, loadedJob.Stocks[0].StockLengthMm);
            Assert.Equal(6000, loadedJob.Stocks[1].StockLengthMm);

            ExportRequest request = ExportService.BuildRequest(plan, directory);
            Assert.Equal(2, request.Stocks.Length);
            Assert.Equal(3000, request.Stocks[0].StockLengthMm);
            Assert.Equal(6000, request.Stocks[1].StockLengthMm);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_placement_exceeding_its_own_short_stock_length_is_rejected_even_when_settings_stock_length_is_longer()
    {
        string path = WritePlan($$"""
        {
          "settings": { "strategy": "best-fit", "format": "STEP", "stockLengthMm": 6000 },
          "definitions": [
            {
              "id": "A", "name": "A", "quantity": 1,
              "placementReady": true, "sourcePath": {{JsonSerializer.Serialize(SourceA)}}
            }
          ],
          "jobs": [
            {
              "id": "J1",
              "stocks": [
                {
                  "index": 1,
                  "stockLengthMm": 3000,
                  "placements": [
                    { "instanceId": "A#1", "definitionId": "A", "lengthMm": 3500, "startMm": 0, "endMm": 3500 }
                  ]
                }
              ]
            }
          ]
        }
        """);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#1", ex.Message);
        Assert.Contains("3000", ex.Message);
    }

    [Fact]
    public void A_non_positive_per_stock_length_is_rejected_naming_the_stock()
    {
        string path = WritePlan($$"""
        {
          "settings": { "strategy": "best-fit", "format": "STEP", "stockLengthMm": 6000 },
          "definitions": [
            {
              "id": "A", "name": "A", "quantity": 1,
              "placementReady": true, "sourcePath": {{JsonSerializer.Serialize(SourceA)}}
            }
          ],
          "jobs": [
            {
              "id": "J1",
              "stocks": [
                {
                  "index": 2,
                  "stockLengthMm": 0,
                  "placements": [
                    { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 }
                  ]
                }
              ]
            }
          ]
        }
        """);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("stock 2", ex.Message);
        Assert.Contains("stockLengthMm", ex.Message);
    }

    [Fact]
    public void A_legacy_plan_without_per_stock_length_falls_back_to_settings_stock_length()
    {
        string path = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 }
            """,
            stockLengthMm: 6000));

        ExportPlan plan = PlanDocument.Load(path);
        PlanStock stock = Assert.Single(Assert.Single(plan.Jobs).Stocks);
        Assert.Equal(6000, stock.StockLengthMm);

        ExportRequest request = ExportService.BuildRequest(plan, Path.GetDirectoryName(path)!);
        ExportStockDto exportStock = Assert.Single(request.Stocks);
        Assert.Equal(6000, exportStock.StockLengthMm);
    }

    [Fact]
    public void A_miter_common_cut_plan_round_trips_reversed_and_profileAdvanceMm_and_forwards_to_export()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("M#1", "M", 500, 0, null,
                LeftEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                RightEnd: EndCutDto.From(new SimpleEndCut(45.0))),
            new PlacedRow("M#2", "M", 500, 462.828, "M#1",
                LeftEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                RightEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                IsReversed: true,
                ProfileAdvanceMm: -40.0));

        var job = new JobReport(
            "J-MITER", "RectangularTube 40x40x4",
            ImmutableArray.Create(new StockRow(1, rows, WasteMm: 5037.172, CommonCutCount: 1, RemnantMm: 5037.172, StockLengthMm: 6000)),
            ImmutableArray<UnplacedPart>.Empty,
            962.828 / 6000.0);
        var result = new PrototypeResult(
            new PrototypeRunSettings("ffd", 6000, 0, 3, 0, "STEP", 2),
            ImmutableArray.Create(new DefinitionReport(
                "M", "M", SourceA, 2, 500, true,
                ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string directory = Path.Combine(Path.GetTempPath(), "argent-miter-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);

            string json = File.ReadAllText(Path.Combine(directory, "plan.json"));
            Assert.Contains("\"reversed\": true", json);
            Assert.Contains("\"profileAdvanceMm\": -40", json);

            string markdown = File.ReadAllText(Path.Combine(directory, "report.md"));
            Assert.Contains("M#2 (flipped 180°)", markdown);

            ExportPlan plan = PlanDocument.Load(Path.Combine(directory, "plan.json"));
            PlanStock stock = Assert.Single(Assert.Single(plan.Jobs).Stocks);
            Assert.False(stock.Placements[0].IsReversed);
            Assert.Equal(0, stock.Placements[0].ProfileAdvanceMm);
            Assert.True(stock.Placements[1].IsReversed);
            Assert.Equal(-40.0, stock.Placements[1].ProfileAdvanceMm, 6);

            ExportRequest request = ExportService.BuildRequest(plan, directory);
            Assert.Empty(ExportValidator.Validate(request));
            ExportStockDto exportStock = Assert.Single(request.Stocks);
            Assert.False(exportStock.Items[0].IsReversed);
            Assert.Equal(0, exportStock.Items[0].AllowedOverlapBeforeMm);
            Assert.True(exportStock.Items[1].IsReversed);
            Assert.Equal(40.0, exportStock.Items[1].AllowedOverlapBeforeMm, 6);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Non_reversed_square_plans_omit_reversed_and_profileAdvanceMm_from_plan_json()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("A#1", "A", 1000, 0),
            new PlacedRow("A#2", "A", 1000, 1002, "A#1"));
        var job = new JobReport(
            "J1", "RectangularTube 40x40x4",
            ImmutableArray.Create(new StockRow(1, rows, WasteMm: 3998, CommonCutCount: 1)),
            ImmutableArray<UnplacedPart>.Empty, 0.33);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 2),
            ImmutableArray.Create(new DefinitionReport(
                "A", "A", SourceA, 2, 1000, true,
                ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string directory = Path.Combine(Path.GetTempPath(), "argent-sq-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);
            string json = File.ReadAllText(Path.Combine(directory, "plan.json"));
            Assert.DoesNotContain("\"reversed\"", json);
            Assert.DoesNotContain("\"profileAdvanceMm\"", json);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ProfileAdvanceMm_without_commonCutPartnerId_still_requires_gap_plus_kerf_beyond_the_advance()
    {
        // A separately cut interlock ("tuck") may close the spans by -profileAdvanceMm, but the
        // two separate cuts still need the inter-part gap + kerf on top: -40 + 3 + 2 = -35 mm.
        string path = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 500, "startMm": 0, "endMm": 500 },
            { "instanceId": "A#2", "definitionId": "A", "lengthMm": 500, "startMm": 460, "endMm": 960,
              "profileAdvanceMm": -40 }
            """,
            extraSettings: """ , "interPartGapMm": 3, "kerfMm": 2"""));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#2", ex.Message);
        Assert.Contains("below the required -35.000000 mm", ex.Message);
    }

    [Fact]
    public void RollDegrees_round_trips_through_plan_json_and_export_and_is_omitted_when_zero()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("A#1", "A", 500, 0, null,
                LeftEnd: EndCutDto.From(new SquareEndCut()),
                RightEnd: EndCutDto.From(new SimpleEndCut(45.0))),
            new PlacedRow("A#2", "A", 500, 462.828, "A#1",
                LeftEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                RightEnd: EndCutDto.From(new SquareEndCut()),
                IsReversed: true,
                ProfileAdvanceMm: -40.0,
                RollDegrees: 90.0));

        var job = new JobReport(
            "J-ROLL", "RectangularTube 40x40x4",
            ImmutableArray.Create(new StockRow(1, rows, WasteMm: 5037.172, CommonCutCount: 1, RemnantMm: 5037.172, StockLengthMm: 6000)),
            ImmutableArray<UnplacedPart>.Empty,
            962.828 / 6000.0);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 2),
            ImmutableArray.Create(new DefinitionReport(
                "A", "A", SourceA, 2, 500, true,
                ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string directory = Path.Combine(Path.GetTempPath(), "argent-roll-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);

            string json = File.ReadAllText(Path.Combine(directory, "plan.json"));
            Assert.Contains("\"rollDegrees\": 90", json);
            Assert.DoesNotContain("\"rollDegrees\": 0", json);

            string markdown = File.ReadAllText(Path.Combine(directory, "report.md"));
            Assert.Contains("A#2 (flipped 180°, rolled 90°)", markdown);

            ExportPlan plan = PlanDocument.Load(Path.Combine(directory, "plan.json"));
            PlanStock stock = Assert.Single(Assert.Single(plan.Jobs).Stocks);
            Assert.Equal(0.0, stock.Placements[0].RollDegrees);
            Assert.Equal(90.0, stock.Placements[1].RollDegrees, 6);

            ExportRequest request = ExportService.BuildRequest(plan, directory);
            Assert.Empty(ExportValidator.Validate(request));
            ExportStockDto exportStock = Assert.Single(request.Stocks);
            Assert.Equal(0.0, exportStock.Items[0].RollDegrees);
            Assert.Equal(90.0, exportStock.Items[1].RollDegrees, 6);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Legacy_plan_without_headTrimMm_defaults_to_zero_and_new_plan_enforces_EffectiveStartMm()
    {
        // Legacy plan without headTrimMm key still loads with HeadTrimMm = 0 even when kerf > 0.
        string legacyPath = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 10, "endMm": 1010 }
            """,
            extraSettings: """ , "startGapMm": 10, "kerfMm": 2"""));
        try
        {
            ExportPlan legacy = PlanDocument.Load(legacyPath);
            Assert.Equal(0.0, legacy.HeadTrimMm);
            Assert.Equal(10.0, legacy.EffectiveStartMm);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(legacyPath)!, recursive: true);
        }

        // New plan with headTrimMm = 15, kerfMm = 2, startGapMm = 10 => EffectiveStartMm = 27.
        string okPath = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 27, "endMm": 1027 }
            """,
            extraSettings: """ , "startGapMm": 10, "kerfMm": 2, "headTrimMm": 15"""));
        try
        {
            ExportPlan ok = PlanDocument.Load(okPath);
            Assert.Equal(15.0, ok.HeadTrimMm);
            Assert.Equal(17.0, ok.HeadTrimConsumedMm);
            Assert.Equal(27.0, ok.EffectiveStartMm);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(okPath)!, recursive: true);
        }

        // Placement at 20 mm clears startGapMm=10 but violates EffectiveStartMm=27 -> rejected.
        string badStartPath = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 20, "endMm": 1020 }
            """,
            extraSettings: """ , "startGapMm": 10, "kerfMm": 2, "headTrimMm": 15"""));
        try
        {
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(badStartPath));
            Assert.Contains("head trim", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("27.000000", ex.Message);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(badStartPath)!, recursive: true);
        }

        // Negative headTrimMm is rejected.
        string negPath = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0, "endMm": 1000 }
            """,
            extraSettings: """ , "headTrimMm": -5"""));
        try
        {
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(negPath));
            Assert.Contains("headTrimMm", ex.Message);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(negPath)!, recursive: true);
        }
    }

    [Fact]
    public void Chained_submicron_miter_shared_cuts_survive_ReportWriter_to_PlanDocument_and_ExportValidator()
    {
        // Reproduces 40x40x2 IGES chassis rounding where chained 45 deg miter advance values have
        // fractional sub-micron drift across StartMm, LengthMm, and ProfileAdvanceMm.
        const double start1 = 2083.0001834;
        const double len1 = 640.0;
        const double adv2 = -39.9999594;
        const double start2 = start1 + len1 + adv2; // 2683.0002240 -> 6-dec rounding hits 1 nm skew

        var rows = ImmutableArray.Create(
            new PlacedRow("P1#1", "A", len1, start1, RightEnd: EndCutDto.From(new SimpleEndCut(45.0))),
            new PlacedRow(
                "P1#2", "A", 640.0, start2,
                CommonCutPartnerId: "P1#1",
                RollDegrees: 180.0,
                ProfileAdvanceMm: adv2,
                LeftEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                RightEnd: EndCutDto.From(new SimpleEndCut(45.0))));

        var job = new JobReport(
            "J1", "RectangularTube 40x40x2",
            ImmutableArray.Create(new StockRow(1, rows, WasteMm: 2676.999776, CommonCutCount: 1)),
            ImmutableArray<UnplacedPart>.Empty, 0.21);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray.Create(new DefinitionReport(
                "A", "A", SourceA, 2, 640.0, true,
                ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string directory = Path.Combine(Path.GetTempPath(), "argent-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);

            ExportPlan plan = PlanDocument.Load(Path.Combine(directory, "plan.json"));
            PlanStock stock = Assert.Single(Assert.Single(plan.Jobs).Stocks);
            Assert.Equal(2, stock.Placements.Length);

            ExportRequest request = ExportService.BuildRequest(plan, directory);
            Assert.Empty(ExportValidator.Validate(request));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Legacy_round6_plan_with_1nm_miter_rounding_drift_loads_and_validates()
    {
        // Exact pre-Round9 boundary values from a Round6 plan.json:
        // actual = 2683.000223 - (2083.000183 + 640) = -39.999960 vs required = -39.999959.
        string path = WritePlan(MinimalJson(
            placements: """
            { "instanceId": "A#1", "definitionId": "A", "lengthMm": 640, "startMm": 2083.000183, "endMm": 2723.000183 },
            { "instanceId": "A#2", "definitionId": "A", "lengthMm": 640, "startMm": 2683.000223, "endMm": 3323.000223, "commonCutPartnerId": "A#1", "profileAdvanceMm": -39.999959 }
            """));
        try
        {
            ExportPlan plan = PlanDocument.Load(path);
            ExportRequest request = ExportService.BuildRequest(plan, Path.GetDirectoryName(path)!);
            Assert.Empty(ExportValidator.Validate(request));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    /// <summary>
    /// A one-definition, one-job, one-stock plan with one or more (replaceable) placements and
    /// optional extra settings (each fragment must carry its own leading comma).
    /// </summary>
    private static string MinimalJson(
        string placements, double stockLengthMm = 6000, string extraSettings = "") => $$"""
    {
      "settings": { "strategy": "best-fit", "format": "STEP", "stockLengthMm": {{stockLengthMm}}{{extraSettings}} },
      "definitions": [
        {
          "id": "A", "name": "A", "quantity": 1,
          "placementReady": true, "sourcePath": {{JsonSerializer.Serialize(SourceA)}}
        }
      ],
      "jobs": [
        {
          "id": "J1",
          "stocks": [
            { "index": 1, "placements": [ {{placements}} ] }
          ]
        }
      ]
    }
    """;

    private string WritePlan(string json)
    {
        string directory = Path.Combine(Path.GetTempPath(), "argent-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        _tempDirectories.Add(directory);
        string path = Path.Combine(directory, "plan.json");
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }
}
