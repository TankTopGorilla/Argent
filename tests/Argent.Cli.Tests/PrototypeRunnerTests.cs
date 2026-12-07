using System.Collections.Immutable;
using Argent.Application;
using Argent.Cli;
using Argent.Domain;
using Argent.Geometry.Mapping;
using Argent.Geometry.Recognition;

namespace Argent.Cli.Tests;

[Collection("RecognitionCache")]
public class PrototypeRunnerTests
{
    [Fact]
    public async Task An_invalid_stock_length_fails_before_the_parts_directory_or_the_worker_is_touched()
    {
        // Every path is deliberately absent and the worker does not exist: the only way this can
        // report the stock length is if the settings check runs before discovery.
        string missing = Path.Combine(Path.GetTempPath(), "argent-f11-" + Guid.NewGuid().ToString("N"));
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
    public void ProfileStockRack_BuildProfileLabel_TryParseProfileLabel_and_Matches_handle_all_categories()
    {
        Assert.Equal("RectangularTube 60x40x2", ProfileStockRack.BuildProfileLabel(StockProfileCategory.RectangularTube, "40x60x2"));
        Assert.Equal("RectangularTube 60x40x2", ProfileStockRack.BuildProfileLabel(StockProfileCategory.RectangularTube, "40 x 60 x 2 mm"));
        Assert.Equal("RoundPipe 32x2", ProfileStockRack.BuildProfileLabel(StockProfileCategory.RoundPipe, "Ø32x2"));
        Assert.Equal("RoundPipe 32x2", ProfileStockRack.BuildProfileLabel(StockProfileCategory.RoundPipe, "32x2"));
        Assert.Equal("Channel 80x45x8", ProfileStockRack.BuildProfileLabel(StockProfileCategory.Channel, "80x45x8"));
        Assert.Equal("Angle 110x110x9", ProfileStockRack.BuildProfileLabel(StockProfileCategory.Angle, "110x110x9"));

        Assert.True(ProfileStockRack.TryParseProfileLabel("RectangularTube 60x40x2", out StockProfileCategory tubeCat, out string tubeDims));
        Assert.Equal(StockProfileCategory.RectangularTube, tubeCat);
        Assert.Equal("60x40x2", tubeDims);

        Assert.True(ProfileStockRack.TryParseProfileLabel("RoundPipe 32x2", out StockProfileCategory pipeCat, out string pipeDims));
        Assert.Equal(StockProfileCategory.RoundPipe, pipeCat);
        Assert.Equal("32x2", pipeDims);

        Assert.True(ProfileStockRack.TryParseProfileLabel("Channel 80x45x7.789w5.5", out StockProfileCategory chCat, out string chDims));
        Assert.Equal(StockProfileCategory.Channel, chCat);
        Assert.Equal("80x45x7.789w5.5", chDims);

        Assert.True(ProfileStockRack.TryParseProfileLabel("Angle 110x110x9", out StockProfileCategory angCat, out string angDims));
        Assert.Equal(StockProfileCategory.Angle, angCat);
        Assert.Equal("110x110x9", angDims);

        // Smart dimension matching for tubes: rotated W/H matches, different wall NEVER matches.
        var bareRotated = new ProfileStockRack("40x60x2", default);
        var prefixedRotated = new ProfileStockRack("RectangularTube 40x60x2", default);
        var canonical = new ProfileStockRack("RectangularTube 60x40x2", default, "ss304", StockProfileCategory.RectangularTube);
        Assert.True(bareRotated.Matches("RectangularTube 60x40x2"));
        Assert.True(prefixedRotated.Matches("RectangularTube 60x40x2"));
        Assert.True(canonical.Matches("RectangularTube 60x40x2"));
        Assert.True(bareRotated.Matches("RectangularTube 60.1x39.9x2.05"));

        var wall2 = new ProfileStockRack("40x40x2", default);
        Assert.True(wall2.Matches("RectangularTube 40x40x2"));
        Assert.False(wall2.Matches("RectangularTube 40x40x3"));
        Assert.False(wall2.Matches("Angle 40x40x2"));

        // Pipe matching.
        var pipeRack = new ProfileStockRack("Ø32x2", default);
        Assert.True(pipeRack.Matches("RoundPipe 32x2"));
        Assert.False(pipeRack.Matches("RoundPipe 32x3"));
        Assert.False(pipeRack.Matches("RectangularTube 32x32x2"));

        // Channel matching (0.5 mm tolerance, optional web).
        var channelRack = new ProfileStockRack("Channel 80x45x8", default, "s355", StockProfileCategory.Channel);
        Assert.True(channelRack.Matches("Channel 80x45x7.789w5.5"));
        Assert.False(channelRack.Matches("Channel 100x50x8.5w6"));
        Assert.False(channelRack.Matches("Angle 80x45x8"));

        var channelWithWeb = new ProfileStockRack("Channel 80x45x7.8w5.5", default, "s355", StockProfileCategory.Channel);
        Assert.True(channelWithWeb.Matches("Channel 80x45x7.789w5.5"));
        Assert.False(channelWithWeb.Matches("Channel 80x45x7.789w7.0"));

        // Angle matching and explicit Category enforcement.
        var angleRack = new ProfileStockRack("110x110x9", default, "s235", StockProfileCategory.Angle);
        Assert.True(angleRack.Matches("Angle 110x110x9"));
        Assert.False(angleRack.Matches("RectangularTube 110x110x9"));
    }

    [Fact]
    public void ProfileStockRack_with_material_and_category_round_trips_through_settings_and_job_files()
    {
        string dir = Directory.CreateTempSubdirectory("argent-rack-json-").FullName;
        try
        {
            var racks = ImmutableArray.Create(
                new ProfileStockRack(
                    "RectangularTube 60x40x2",
                    ImmutableArray.Create(new StockBatch(6000, 5)),
                    MaterialKey: "al6061",
                    Category: StockProfileCategory.RectangularTube),
                new ProfileStockRack(
                    "RoundPipe 32x2",
                    ImmutableArray.Create(new StockBatch(3000, 2)),
                    MaterialKey: null,
                    Category: null));

            string settingsPath = Path.Combine(dir, "settings.json");
            var settings = new AppSettings(MaterialKey: "ss304", ProfileStockRacks: racks);
            AppSettingsStore.SaveTo(settingsPath, settings);

            string settingsJson = File.ReadAllText(settingsPath);
            Assert.Contains("\"MaterialKey\": \"al6061\"", settingsJson);
            Assert.Contains("\"Category\": \"RectangularTube\"", settingsJson);

            AppSettings loadedSettings = AppSettingsStore.LoadFrom(settingsPath);
            Assert.Equal(settings, loadedSettings);
            Assert.Equal("al6061", loadedSettings.ProfileStockRacks[0].MaterialKey);
            Assert.Equal(StockProfileCategory.RectangularTube, loadedSettings.ProfileStockRacks[0].Category);
            Assert.Null(loadedSettings.ProfileStockRacks[1].MaterialKey);
            Assert.Null(loadedSettings.ProfileStockRacks[1].Category);

            // Hand-edited integer category and null materialKey parse cleanly.
            File.WriteAllText(
                settingsPath,
                """
                {
                  "profileStockRacks": [
                    { "profileLabel": "Angle 110x110x9", "stockBatches": [ { "lengthMm": 6000, "count": 3 } ], "materialKey": null, "category": 3 }
                  ]
                }
                """);
            AppSettings fromInt = AppSettingsStore.LoadFrom(settingsPath);
            Assert.Single(fromInt.ProfileStockRacks);
            Assert.Equal(StockProfileCategory.Angle, fromInt.ProfileStockRacks[0].Category);
            Assert.Null(fromInt.ProfileStockRacks[0].MaterialKey);

            // JobFileStore round-trip preserves MaterialKey and Category.
            string jobPath = Path.Combine(dir, "job.argent");
            var doc = new JobDocument(ProfileStockRacks: racks, MaterialKey: "ss304");
            JobFileStore.Save(jobPath, doc);
            JobDocument loadedDoc = JobFileStore.Load(jobPath);
            Assert.Equal(doc, loadedDoc);
            Assert.Equal("ss304", loadedDoc.MaterialKey);
            Assert.Equal("al6061", loadedDoc.ProfileStockRacks[0].MaterialKey);
            Assert.Equal(StockProfileCategory.RectangularTube, loadedDoc.ProfileStockRacks[0].Category);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ResolveJobSettings_merges_batches_for_normalized_equivalent_racks_and_rejects_duplicate_lengths()
    {
        var baseSettings = new JobSettings(6000, 0, 3, 0, false, 0, null, 300);
        var racks = ImmutableArray.Create(
            new ProfileStockRack("40x60x2", ImmutableArray.Create(new StockBatch(3000, 2)), "ss304", StockProfileCategory.RectangularTube),
            new ProfileStockRack("RectangularTube 60x40x2", ImmutableArray.Create(new StockBatch(6000, 4))));

        (JobSettings merged, string? material) = PrototypeRunner.ResolveJobSettings(
            baseSettings, "RectangularTube 60x40x2", racks, defaultMaterialKey: "s235");

        Assert.Equal("ss304", material);
        Assert.Equal(6000, merged.StockLengthMm);
        Assert.Equal(2, merged.Inventory.Batches.Length);
        Assert.Contains(new StockBatch(3000, 2), merged.Inventory.Batches);
        Assert.Contains(new StockBatch(6000, 4), merged.Inventory.Batches);

        // Unmatched profile falls back to base settings and default material.
        (JobSettings fallback, string? fallbackMat) = PrototypeRunner.ResolveJobSettings(
            baseSettings, "RoundPipe 32x2", racks, defaultMaterialKey: "galv");
        Assert.Same(baseSettings, fallback);
        Assert.Equal("galv", fallbackMat);

        // Duplicate length across equivalent racks for the same profile must still throw.
        var duplicateRacks = ImmutableArray.Create(
            new ProfileStockRack("40x60x2", ImmutableArray.Create(new StockBatch(6000, 2))),
            new ProfileStockRack("RectangularTube 60x40x2", ImmutableArray.Create(new StockBatch(6000, 3))));

        Assert.Throws<ArgumentException>(() =>
            PrototypeRunner.ResolveJobSettings(baseSettings, "RectangularTube 60x40x2", duplicateRacks, "s235"));
    }

    [Fact]
    public async Task RunAsync_resolves_three_categorized_profiles_with_distinct_materials_and_densities()
    {
        string dir = Directory.CreateTempSubdirectory("argent-cat-three-").FullName;
        RecognitionCache.Clear();
        try
        {
            string worker = Path.Combine(dir, "worker.exe");
            File.WriteAllText(worker, "fake-worker");

            string p40x40x2 = Path.Combine(dir, "Tube40x40x2.step");
            string p40x40x3 = Path.Combine(dir, "Tube40x40x3.step");
            string p40x60x2 = Path.Combine(dir, "Tube40x60x2.step");
            File.WriteAllText(p40x40x2, "ISO-10303-21;40x40x2");
            File.WriteAllText(p40x40x3, "ISO-10303-21;40x40x3");
            File.WriteAllText(p40x60x2, "ISO-10303-21;40x60x2");

            RecognitionCache.Set(worker, p40x40x2, MakeTubeOutcome(p40x40x2, "T40x40x2", "T40x40x2", "SQUARE", 40, 40, 2, 1000));
            RecognitionCache.Set(worker, p40x40x3, MakeTubeOutcome(p40x40x3, "T40x40x3", "T40x40x3", "SQUARE", 40, 40, 3, 1000));
            RecognitionCache.Set(worker, p40x60x2, MakeTubeOutcome(p40x60x2, "T40x60x2", "T40x60x2", "RECTANGULAR", 60, 40, 2, 1000));

            var options = new PrototypeOptions(
                PartsDirectory: dir,
                StockLengthMm: 6000,
                StartGapMm: 0,
                InterPartGapMm: 3,
                RightClampDeadzoneMm: 0,
                Strategy: "best-fit",
                Format: "STEP",
                WorkerPath: worker,
                Timeout: TimeSpan.FromSeconds(5),
                OutputDirectory: Path.Combine(dir, "out"),
                DefaultMaterialKey: "s235",
                ProfileStockRacks: ImmutableArray.Create(
                    new ProfileStockRack(
                        "40x40x2",
                        ImmutableArray.Create(new StockBatch(6000, 4)),
                        MaterialKey: "s235",
                        Category: StockProfileCategory.RectangularTube),
                    new ProfileStockRack(
                        "40x40x3",
                        ImmutableArray.Create(new StockBatch(4000, 1)),
                        MaterialKey: "s235",
                        Category: StockProfileCategory.RectangularTube),
                    new ProfileStockRack(
                        "40x60x2",
                        ImmutableArray.Create(new StockBatch(5000, 5)),
                        MaterialKey: "al6061",
                        Category: StockProfileCategory.RectangularTube)));

            PrototypeResult result = await PrototypeRunner.RunAsync(options, CancellationToken.None);

            Assert.Equal(3, result.Jobs.Length);
            JobReport job40x40x2 = result.Jobs.Single(j => j.CrossSection == "RectangularTube 40x40x2");
            JobReport job40x40x3 = result.Jobs.Single(j => j.CrossSection == "RectangularTube 40x40x3");
            JobReport job60x40x2 = result.Jobs.Single(j => j.CrossSection == "RectangularTube 60x40x2");

            Assert.Equal(6000, Assert.Single(job40x40x2.Stocks).StockLengthMm);
            Assert.Equal("s235", job40x40x2.MaterialKey);

            Assert.Equal(4000, Assert.Single(job40x40x3.Stocks).StockLengthMm);
            Assert.Equal("s235", job40x40x3.MaterialKey);

            // "40x60x2" matched measured "RectangularTube 60x40x2" with its 5000 mm aluminum bars!
            Assert.Equal(5000, Assert.Single(job60x40x2.Stocks).StockLengthMm);
            Assert.Equal("al6061", job60x40x2.MaterialKey);

            MaterialEstimate estimate = MaterialEstimator.Estimate(
                result, new MaterialSpec("s235", 7850.0, MaterialPricingMode.PerKg, 1.0));

            Assert.Equal(3, estimate.PurchasingLines.Length);
            PurchasingLine line40x40x2 = estimate.PurchasingLines.Single(l => l.CrossSection == "RectangularTube 40x40x2");
            PurchasingLine line40x40x3 = estimate.PurchasingLines.Single(l => l.CrossSection == "RectangularTube 40x40x3");
            PurchasingLine line60x40x2 = estimate.PurchasingLines.Single(l => l.CrossSection == "RectangularTube 60x40x2");

            Assert.Equal("S235 / Mild Steel", line40x40x2.MaterialDisplayName);
            Assert.Equal("S235 / Mild Steel", line40x40x3.MaterialDisplayName);
            Assert.Equal("6061 Aluminum", line60x40x2.MaterialDisplayName);

            // Exact nominal areas:
            //   40x40x2: 1600 - 1296 = 304 mm² * 7850 * 6m * 1e-6 = 14.3184 kg
            //   40x40x3: 1600 - 1156 = 444 mm² * 7850 * 4m * 1e-6 = 13.9416 kg
            //   60x40x2: 2400 - 2016 = 384 mm² * 2700 * 5m * 1e-6 = 5.1840 kg
            Assert.Equal(14.3184, line40x40x2.TotalWeightKg, 4);
            Assert.Equal(13.9416, line40x40x3.TotalWeightKg, 4);
            Assert.Equal(5.1840, line60x40x2.TotalWeightKg, 4);
        }
        finally
        {
            RecognitionCache.Clear();
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_applies_per_profile_stock_racks_and_populates_strategy_comparisons()
    {
        string dir = Directory.CreateTempSubdirectory("argent-per-profile-").FullName;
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

    [Fact]
    public async Task RunAsync_strict_categorized_rack_blocks_unlisted_profile_with_clear_shortage_reason()
    {
        string dir = Directory.CreateTempSubdirectory("argent-strict-rack-").FullName;
        RecognitionCache.Clear();
        try
        {
            string worker = Path.Combine(dir, "worker.exe");
            File.WriteAllText(worker, "fake-worker");

            string p40x40x2 = Path.Combine(dir, "Tube40x40x2.step");
            string p40x60x2 = Path.Combine(dir, "Tube40x60x2.step");
            File.WriteAllText(p40x40x2, "ISO-10303-21;40x40x2");
            File.WriteAllText(p40x60x2, "ISO-10303-21;40x60x2");

            RecognitionCache.Set(worker, p40x40x2, MakeTubeOutcome(p40x40x2, "T40x40x2", "T40x40x2", "SQUARE", 40, 40, 2, 1000));
            RecognitionCache.Set(worker, p40x60x2, MakeTubeOutcome(p40x60x2, "T40x60x2", "T40x60x2", "RECTANGULAR", 60, 40, 2, 1000));

            var options = new PrototypeOptions(
                PartsDirectory: dir,
                StockLengthMm: 6000,
                StartGapMm: 0,
                InterPartGapMm: 3,
                RightClampDeadzoneMm: 0,
                Strategy: "best-fit",
                Format: "STEP",
                WorkerPath: worker,
                Timeout: TimeSpan.FromSeconds(5),
                OutputDirectory: Path.Combine(dir, "out"),
                AllowUnlistedProfileFallback: false,
                ProfileStockRacks: ImmutableArray.Create(
                    new ProfileStockRack(
                        "40x40x2",
                        ImmutableArray.Create(new StockBatch(6000, 4)),
                        MaterialKey: "s235",
                        Category: StockProfileCategory.RectangularTube)));

            PrototypeResult result = await PrototypeRunner.RunAsync(options, CancellationToken.None);

            JobReport listed = result.Jobs.Single(j => j.CrossSection == "RectangularTube 40x40x2");
            JobReport unlisted = result.Jobs.Single(j => j.CrossSection == "RectangularTube 60x40x2");

            Assert.Single(listed.Stocks);
            Assert.Empty(listed.Unplaced);

            Assert.Empty(unlisted.Stocks);
            UnplacedPart missed = Assert.Single(unlisted.Unplaced);
            Assert.Contains("no stock in rack for profile 'RectangularTube 60x40x2'", missed.Reason);
            Assert.Contains(result.Warnings, w => w.Contains("RectangularTube 60x40x2"));

            // Also verify AppSettings & JobFile round-trip AllowUnlistedProfileFallback = false,
            // and legacy JSON without the property defaults to true.
            string settingsPath = Path.Combine(dir, "settings.json");
            AppSettingsStore.SaveTo(settingsPath, new AppSettings(AllowUnlistedProfileFallback: false));
            Assert.False(AppSettingsStore.LoadFrom(settingsPath).AllowUnlistedProfileFallback);

            File.WriteAllText(settingsPath, """{ "stockLengthMm": 6000 }""");
            Assert.True(AppSettingsStore.LoadFrom(settingsPath).AllowUnlistedProfileFallback);

            string jobPath = Path.Combine(dir, "strict.argent");
            JobFileStore.Save(jobPath, new JobDocument(AllowUnlistedProfileFallback: false));
            Assert.False(JobFileStore.Load(jobPath).AllowUnlistedProfileFallback);

            File.WriteAllText(jobPath, """{ "version": 1 }""");
            Assert.True(JobFileStore.Load(jobPath).AllowUnlistedProfileFallback);
        }
        finally
        {
            RecognitionCache.Clear();
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void PrototypeOptions_rejects_invalid_head_trim(double badHeadTrim)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => new PrototypeOptions(
            PartsDirectory: "parts",
            StockLengthMm: 6000,
            StartGapMm: 0,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 0,
            Strategy: "best-fit",
            Format: "STEP",
            WorkerPath: "worker.exe",
            Timeout: TimeSpan.FromSeconds(5),
            OutputDirectory: "out",
            HeadTrimMm: badHeadTrim));

        Assert.Equal("HeadTrimMm", ex.ParamName);
    }

    [Fact]
    public async Task RunAsync_applies_head_trim_end_to_end_including_profile_stock_racks()
    {
        string dir = Directory.CreateTempSubdirectory("argent-headtrim-run-").FullName;
        RecognitionCache.Clear();
        try
        {
            string worker = Path.Combine(dir, "worker.exe");
            File.WriteAllText(worker, "fake-worker");

            string part = Path.Combine(dir, "TubeA.step");
            File.WriteAllText(part, "ISO-10303-21;tube");
            RecognitionCache.Set(worker, part, MakeTubeOutcome(part, "TubeA", "TubeA", "SQUARE", 40, 40, 4, 1000));

            var options = new PrototypeOptions(
                PartsDirectory: dir,
                StockLengthMm: 6000,
                StartGapMm: 10,
                InterPartGapMm: 3,
                RightClampDeadzoneMm: 50,
                Strategy: "best-fit",
                Format: "STEP",
                WorkerPath: worker,
                Timeout: TimeSpan.FromSeconds(5),
                OutputDirectory: Path.Combine(dir, "out"),
                KerfMm: 2,
                HeadTrimMm: 15,
                ProfileStockRacks: ImmutableArray.Create(
                    new ProfileStockRack(
                        "40x40x4",
                        ImmutableArray.Create(new StockBatch(3000, 2)),
                        MaterialKey: "s235",
                        Category: StockProfileCategory.RectangularTube)));

            PrototypeResult result = await PrototypeRunner.RunAsync(options, CancellationToken.None);

            Assert.Equal(15.0, result.Settings.HeadTrimMm, 6);
            Assert.Equal(17.0, result.Settings.HeadTrimConsumedMm, 6);
            Assert.Equal(27.0, result.Settings.EffectiveStartMm, 6);

            JobReport job = Assert.Single(result.Jobs);
            StockRow stock = Assert.Single(job.Stocks);
            Assert.Equal(3000.0, stock.StockLengthMm, 6);
            PlacedRow placed = Assert.Single(stock.Placements);
            // EffectiveStartMm = 10 + (15 + 2) = 27 mm; usable = 3000 - 27 - 50 = 2923; leftover = 1923.
            Assert.Equal(27.0, placed.StartMm, 6);
            Assert.Equal(1923.0, stock.WasteMm, 6);
            Assert.Contains(result.Warnings, w => w.Contains("15 mm + 2 mm kerf = 17 mm"));

            // Write reports & verify PlanDocument round-trip.
            ReportWriter.Write(result, options.OutputDirectory);
            ExportPlan loaded = PlanDocument.Load(Path.Combine(options.OutputDirectory, "plan.json"));
            Assert.Equal(15.0, loaded.HeadTrimMm, 6);
            Assert.Equal(27.0, loaded.EffectiveStartMm, 6);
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

    [Fact]
    public void BuildStrategyComparisons_skips_randomized_grasp_for_deterministic_strategies()
    {
        var part = MakeTubeOutcome("A.step", "A", "A", "SQUARE", 40, 40, 4, 1000).Definition!;
        var job = Job.Create(
            new JobId("J-STRAT"),
            new CrossSectionIdentity(part.Profile.Measured.Shape, part.Profile.Measured.Dimensions, part.Contour!),
            new JobSettings(6000, 0, 3, 0),
            new[] { new PartRequest(part, 3) });

        ImmutableArray<StrategySummary> bfd = PrototypeRunner.BuildStrategyComparisons(
            job, new NestingOptions { Strategy = NestStrategy.BestFitDecreasing });
        Assert.Equal(new[] { "ffd", "best-fit" }, bfd.Select(s => s.StrategyKey).ToArray());
        Assert.True(bfd.Single(s => s.StrategyKey == "best-fit").IsSelected);

        ImmutableArray<StrategySummary> auto = PrototypeRunner.BuildStrategyComparisons(
            job, new NestingOptions { Strategy = NestStrategy.AutoBest });
        Assert.Equal(new[] { "ffd", "best-fit", "random" }, auto.Select(s => s.StrategyKey).ToArray());
        Assert.Equal(1, auto.Count(s => s.IsSelected));
    }
}
