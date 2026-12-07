using System.Collections.Immutable;
using Argent.Application;
using Argent.Domain;

namespace Argent.Cli.Tests;

public sealed class RemnantInventoryStoreTests
{
    private static string NewTempDirectory() =>
        Path.Combine(Path.GetTempPath(), "argent-remnants-" + Guid.NewGuid().ToString("N"));

    private static PrototypeResult BuildSampleResult()
    {
        var settings = new PrototypeRunSettings(
            Strategy: "best-fit",
            StockLengthMm: 6000,
            StartGapMm: 0,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 0,
            Format: "STEP",
            KerfMm: 0,
            RemnantThresholdMm: 300);

        var job1 = new JobReport(
            JobId: "Square-50x50x3#1",
            CrossSection: "Square 50x50x3",
            Stocks: ImmutableArray.Create(
                new StockRow(1, ImmutableArray<PlacedRow>.Empty, WasteMm: 1250.5, CommonCutCount: 0, RemnantMm: 1250.5, StockLengthMm: 6000),
                new StockRow(2, ImmutableArray<PlacedRow>.Empty, WasteMm: 180.0, CommonCutCount: 0, RemnantMm: 0, StockLengthMm: 6000),
                new StockRow(3, ImmutableArray<PlacedRow>.Empty, WasteMm: 800.0, CommonCutCount: 0, RemnantMm: 800.0, StockLengthMm: 6000),
                new StockRow(4, ImmutableArray<PlacedRow>.Empty, WasteMm: 500.0, CommonCutCount: 0, RemnantMm: null, StockLengthMm: 6000)),
            Unplaced: ImmutableArray<UnplacedPart>.Empty,
            Utilization: 0.8);

        var job2 = new JobReport(
            JobId: "Pipe-60x3#2",
            CrossSection: "Pipe 60x3",
            Stocks: ImmutableArray.Create(
                new StockRow(1, ImmutableArray<PlacedRow>.Empty, WasteMm: 2100.0, CommonCutCount: 0, RemnantMm: 2100.0, StockLengthMm: 6000)),
            Unplaced: ImmutableArray<UnplacedPart>.Empty,
            Utilization: 0.65);

        return new PrototypeResult(
            Settings: settings,
            Definitions: ImmutableArray<DefinitionReport>.Empty,
            Jobs: ImmutableArray.Create(job1, job2),
            Blocked: ImmutableArray<BlockedDefinition>.Empty,
            Warnings: ImmutableArray<string>.Empty);
    }

    [Fact]
    public void AddFromResult_extracts_reusable_remnants_with_sequential_ids_and_persists_them()
    {
        string directory = NewTempDirectory();
        string path = Path.Combine(directory, "remnants.json");
        try
        {
            PrototypeResult result = BuildSampleResult();

            ImmutableArray<RemnantStockItem> firstAdd = RemnantInventoryStore.AddFromResult(path, result);

            Assert.Equal(3, firstAdd.Length);
            Assert.Equal("REM-SQUARE-50X50X3-001", firstAdd[0].Id);
            Assert.Equal("Square 50x50x3", firstAdd[0].ProfileLabel);
            Assert.Equal(1250.5, firstAdd[0].LengthMm);
            Assert.Equal("Square-50x50x3#1", firstAdd[0].SourceJob);

            Assert.Equal("REM-SQUARE-50X50X3-002", firstAdd[1].Id);
            Assert.Equal(800.0, firstAdd[1].LengthMm);

            Assert.Equal("REM-PIPE-60X3-001", firstAdd[2].Id);
            Assert.Equal("Pipe 60x3", firstAdd[2].ProfileLabel);
            Assert.Equal(2100.0, firstAdd[2].LengthMm);

            // Second call increments sequence numbers cleanly without reusing existing IDs.
            ImmutableArray<RemnantStockItem> secondAdd = RemnantInventoryStore.AddFromResult(path, result);
            Assert.Equal(3, secondAdd.Length);
            Assert.Equal("REM-SQUARE-50X50X3-003", secondAdd[0].Id);
            Assert.Equal("REM-SQUARE-50X50X3-004", secondAdd[1].Id);
            Assert.Equal("REM-PIPE-60X3-002", secondAdd[2].Id);

            // Round-trip load returns all 6 persisted items and atomic save left no temp files.
            ImmutableArray<RemnantStockItem> loaded = RemnantInventoryStore.LoadFrom(path);
            Assert.Equal(6, loaded.Length);
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RemoveById_and_Clear_update_the_persisted_store()
    {
        string directory = NewTempDirectory();
        string path = Path.Combine(directory, "remnants.json");
        try
        {
            ImmutableArray<RemnantStockItem> added = RemnantInventoryStore.AddFromResult(path, BuildSampleResult());
            Assert.Equal(3, added.Length);

            bool removed = RemnantInventoryStore.RemoveById(path, "rem-square-50x50x3-001");
            Assert.True(removed);
            Assert.False(RemnantInventoryStore.RemoveById(path, "REM-NONEXISTENT-999"));

            ImmutableArray<RemnantStockItem> afterRemove = RemnantInventoryStore.LoadFrom(path);
            Assert.Equal(2, afterRemove.Length);
            Assert.DoesNotContain(afterRemove, r => r.Id == "REM-SQUARE-50X50X3-001");

            // Adding again after removing 001 still advances past 002 -> 003 (never collides).
            ImmutableArray<RemnantStockItem> nextAdd = RemnantInventoryStore.AddFromResult(path, BuildSampleResult());
            Assert.Equal("REM-SQUARE-50X50X3-003", nextAdd[0].Id);

            RemnantInventoryStore.Clear(path);
            Assert.Empty(RemnantInventoryStore.LoadFrom(path));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ToStockBatches_filters_by_profile_floors_conservatively_groups_and_sorts_ascending()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var items = new[]
        {
            new RemnantStockItem("REM-1", "Square 50x50x3", 1500.04, now),
            new RemnantStockItem("REM-2", "square 50x50x3", 1499.96, now),
            new RemnantStockItem("REM-3", "Square 50x50x3", 800.5, now),
            new RemnantStockItem("REM-4", "Pipe 60x3", 2200.0, now),
            new RemnantStockItem("REM-5", "Square 50x50x3", 800.52, now),
        };

        // 1499.96 floors to 1499.9 (never rounds up to 1500.0 longer than physical offcut!).
        ImmutableArray<StockBatch> squareBatches = RemnantInventoryStore.ToStockBatches(items, "SQUARE 50X50X3");
        Assert.Equal(3, squareBatches.Length);
        Assert.Equal(new StockBatch(800.5, 2), squareBatches[0]);
        Assert.Equal(new StockBatch(1499.9, 1), squareBatches[1]);
        Assert.Equal(new StockBatch(1500.0, 1), squareBatches[2]);

        ImmutableArray<StockBatch> allBatches = RemnantInventoryStore.ToStockBatches(items);
        Assert.Equal(4, allBatches.Length);
        Assert.Equal(new StockBatch(800.5, 2), allBatches[0]);
        Assert.Equal(new StockBatch(1499.9, 1), allBatches[1]);
        Assert.Equal(new StockBatch(1500.0, 1), allBatches[2]);
        Assert.Equal(new StockBatch(2200.0, 1), allBatches[3]);

        // Resulting batches must always form a valid StockInventory.
        var inventory = new StockInventory(allBatches);
        Assert.Equal(2200.0, inventory.LongestMm);
    }

    [Fact]
    public void Missing_or_corrupt_remnant_file_loads_as_empty()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string missingPath = Path.Combine(directory, "missing.json");
        string corruptPath = Path.Combine(directory, "corrupt.json");

        try
        {
            Assert.Empty(RemnantInventoryStore.LoadFrom(missingPath));

            File.WriteAllText(corruptPath, "{ not valid json");
            Assert.Empty(RemnantInventoryStore.LoadFrom(corruptPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
