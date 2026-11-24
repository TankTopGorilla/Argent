using System.Collections.Immutable;
using TPNA_V2.Application;
using TPNA_V2.Cli;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Cli.Tests;

[Collection("RecognitionCache")]
public class PrototypeRunnerTests
{
    [Fact]
    public async Task An_invalid_stock_length_fails_before_the_parts_directory_or_the_worker_is_touched()
    {
        // Every path is deliberately absent and the worker does not exist: the only way this can
        // report the stock length is if the settings check runs before discovery.
        string missing = Path.Combine(Path.GetTempPath(), "tpna-f11-" + Guid.NewGuid().ToString("N"));
        var options = new PrototypeOptions(
            PartsDirectory: Path.Combine(missing, "parts"),
            StockLengthMm: 0,
            StartGapMm: 0,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 0,
            Strategy: "best-fit",
            Format: "STEP",
            WorkerPath: Path.Combine(missing, "worker.exe"),
            Timeout: TimeSpan.FromSeconds(5),
            OutputDirectory: Path.Combine(missing, "out"));

        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => PrototypeRunner.RunAsync(options, CancellationToken.None));

        Assert.Contains("Stock length", error.Message, StringComparison.Ordinal);
        Assert.Equal("stockLengthMm", error.ParamName);
    }

    [Theory]
    [InlineData("auto", NestStrategy.AutoBest)]
    [InlineData("AUTO", NestStrategy.AutoBest)]
    [InlineData("autobest", NestStrategy.AutoBest)]
    [InlineData("auto-best", NestStrategy.AutoBest)]
    public void ParseStrategy_accepts_auto_variants(string raw, NestStrategy expected)
    {
        Assert.Equal(expected, PrototypeRunner.ParseStrategy(raw));
    }

    [Fact]
    public void ResolveJobSettings_uses_matching_profile_rack_case_insensitively_and_preserves_other_settings()
    {
        var baseSettings = new JobSettings(
            stockLengthMm: 6000,
            startGapMm: 15,
            interPartGapMm: 4,
            rightClampDeadzoneMm: 60,
            allowCommonCuts: true,
            kerfMm: 2.5,
            inventory: null,
            remnantThresholdMm: 450);

        var racks = ImmutableArray.Create(
            new ProfileStockRack(
                "square 40x40x4",
                ImmutableArray.Create(new StockBatch(3000, 5), new StockBatch(4500, 2))));

        JobSettings matched = PrototypeRunner.ResolveJobSettings(baseSettings, "Square 40x40x4", racks);
        JobSettings unmatched = PrototypeRunner.ResolveJobSettings(baseSettings, "Pipe 60x3", racks);

        Assert.Same(baseSettings, unmatched);
        Assert.NotSame(baseSettings, matched);
        Assert.Equal(4500, matched.StockLengthMm);
        Assert.Equal(2, matched.Inventory.Batches.Length);
        Assert.Equal(new StockBatch(3000, 5), matched.Inventory.Batches[0]);
        Assert.Equal(new StockBatch(4500, 2), matched.Inventory.Batches[1]);

        // All non-inventory machine settings must carry over identically.
        Assert.Equal(baseSettings.StartGapMm, matched.StartGapMm);
        Assert.Equal(baseSettings.InterPartGapMm, matched.InterPartGapMm);
        Assert.Equal(baseSettings.RightClampDeadzoneMm, matched.RightClampDeadzoneMm);
        Assert.Equal(baseSettings.AllowCommonCuts, matched.AllowCommonCuts);
        Assert.Equal(baseSettings.KerfMm, matched.KerfMm);
        Assert.Equal(baseSettings.RemnantThresholdMm, matched.RemnantThresholdMm);
    }

    [Fact]
    public async Task RunAsync_applies_per_profile_stock_racks_and_populates_strategy_comparisons()
    {
        string dir = Directory.CreateTempSubdirectory("tpna-per-profile-").FullName;
        RecognitionCache.Clear();
        try
        {
            string worker = Path.Combine(dir, "worker.exe");
            File.WriteAllText(worker, "fake-worker");

            string sqPart = Path.Combine(dir, "Square40.step");
            string rectPart = Path.Combine(dir, "Rect60x40.step");
            File.WriteAllText(sqPart, "ISO-10303-21;square");
            File.WriteAllText(rectPart, "ISO-10303-21;rect");

            RecognitionCache.Set(worker, sqPart, MakeTubeOutcome(sqPart, "Square40", "Square40", "SQUARE", 40, 40, 4, 1200));
            RecognitionCache.Set(worker, rectPart, MakeTubeOutcome(rectPart, "Rect60x40", "Rect60x40", "RECTANGULAR", 60, 40, 4, 1500));

            var options = new PrototypeOptions(
                PartsDirectory: dir,
                StockLengthMm: 6000,
                StartGapMm: 0,
                InterPartGapMm: 3,
                RightClampDeadzoneMm: 0,
                Strategy: "auto",
                Format: "STEP",
                WorkerPath: worker,
                Timeout: TimeSpan.FromSeconds(5),
                OutputDirectory: Path.Combine(dir, "out"),
                Quantities: ImmutableArray.Create(new PartQuantity("Square40", 2), new PartQuantity("Rect60x40", 2)),
                Objective: NestObjective.MaximizeLongestRemnant,
                ProfileStockRacks: ImmutableArray.Create(
                    new ProfileStockRack(
                        "rectangulartube 40x40x4",
                        ImmutableArray.Create(new StockBatch(3000, 4)))));

            PrototypeResult result = await PrototypeRunner.RunAsync(options, CancellationToken.None);

            Assert.Equal(NestObjective.MaximizeLongestRemnant, result.Settings.Objective);
            Assert.Equal("auto", result.Settings.Strategy);
            Assert.Equal(2, result.Jobs.Length);

            JobReport squareJob = result.Jobs.Single(j => j.CrossSection.Equals("RectangularTube 40x40x4", StringComparison.OrdinalIgnoreCase));
            JobReport rectJob = result.Jobs.Single(j => j.CrossSection.Equals("RectangularTube 60x40x4", StringComparison.OrdinalIgnoreCase));

            // Square job must have used its 3000 mm per-profile rack and populated nominal area.
            Assert.Single(squareJob.Stocks);
            Assert.Equal(3000, squareJob.Stocks[0].StockLengthMm);
            Assert.NotNull(squareJob.CrossSectionAreaMm2);
            Assert.Equal(576.0, squareJob.CrossSectionAreaMm2!.Value, 6);

            // Rectangular job had no override so it fell back to the default 6000 mm stock.
            Assert.Single(rectJob.Stocks);
            Assert.Equal(6000, rectJob.Stocks[0].StockLengthMm);
            Assert.NotNull(rectJob.CrossSectionAreaMm2);
            Assert.Equal(736.0, rectJob.CrossSectionAreaMm2!.Value, 6);

            // Both jobs must carry 3 strategy comparison rows with exactly one marked IsSelected.
            foreach (JobReport job in result.Jobs)
            {
                Assert.Equal(3, job.StrategyComparisons.Length);
                Assert.Equal(1, job.StrategyComparisons.Count(s => s.IsSelected));
                Assert.Equal(
                    new[] { "ffd", "best-fit", "random" },
                    job.StrategyComparisons.Select(s => s.StrategyKey).ToArray());
            }
        }
        finally
        {
            RecognitionCache.Clear();
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    private static RecognitionOutcome MakeTubeOutcome(
        string sourcePath,
        string definitionId,
        string name,
        string shape,
        double widthMm,
        double heightMm,
        double wallMm,
        double lengthMm)
    {
        double[] outer = Enumerable.Repeat(widthMm, 360).ToArray();
        double[] inner = Enumerable.Repeat(widthMm - 2 * wallMm, 360).ToArray();

        var raw = new PartObservation(
            sourcePath,
            "STEP",
            RecognitionStatus.Observed,
            FailureReason: null,
            Section: new SectionObservation(shape, widthMm, heightMm, wallMm, wallMm, 0, outer, inner, lengthMm / 2),
            EndA: new EndObservation("SQUARE", null, ImmutableArray<CutFaceRegion>.Empty, "square"),
            EndB: new EndObservation("SQUARE", null, ImmutableArray<CutFaceRegion>.Empty, "square"),
            ContourSampleValid: true,
            Contour: null,
            LengthMm: lengthMm,
            Evidence: ImmutableArray<string>.Empty);

        PartObservation assigned = ContourEvidence.Assign(new[] { raw })[0];
        return DomainMapper.ToOutcome(assigned, new PartDefinitionId(definitionId), name);
    }
}
