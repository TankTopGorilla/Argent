using System.Collections.Immutable;
using TPNA_V2.Application;
using TPNA_V2.Domain;

namespace TPNA_V2.Cli.Tests;

public sealed class RecentJobSnapshotStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "tpna-recent-snapshot-" + Guid.NewGuid().ToString("N"));

    private string SettingsPath => Path.Combine(_directory, "settings.json");

    [Fact]
    public void Snapshot_round_trips_full_prototype_result_including_all_cut_and_job_fields()
    {
        var inventory = new StockInventory(new[]
        {
            new StockBatch(3000, 2),
            new StockBatch(6000, int.MaxValue),
        });
        var settings = new PrototypeRunSettings(
            Strategy: "auto",
            StockLengthMm: 6000,
            StartGapMm: 5,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 200,
            Format: "IGES",
            KerfMm: 1.5,
            Inventory: inventory,
            RemnantThresholdMm: 350,
            Objective: NestObjective.MaximizeLongestRemnant,
            HeadTrimMm: 10);

        var definitions = ImmutableArray.Create(
            new DefinitionReport(
                "PartA", "PartA", @"C:\jobs\a\PartA.igs", 2, 1250.5, true,
                ImmutableArray<string>.Empty, ImmutableArray.Create("minor warning")),
            new DefinitionReport(
                "PartB", "PartB", @"C:\jobs\a\PartB.igs", 1, null, false,
                ImmutableArray.Create("failed bind"), ImmutableArray<string>.Empty));

        var squareEnd = EndCutDto.From(new SquareEndCut());
        var simpleEnd = EndCutDto.From(new SimpleEndCut(45.0));
        var complexEnd = EndCutDto.From(new ComplexEndCut(
            ImmutableArray.Create(new CutFaceRegion(30.0, 120.5), new CutFaceRegion(60.0, 80.25))));
        var reviewEnd = EndCutDto.From(new ReviewRequiredEndCut("saddle cope"));

        var placements = ImmutableArray.Create(
            new PlacedRow(
                "PartA#1", "PartA", 1250.5, 16.5, CommonCutPartnerId: null,
                LeftEnd: squareEnd, RightEnd: simpleEnd, IsReversed: false, ProfileAdvanceMm: 0, RollDegrees: 0),
            new PlacedRow(
                "PartA#2", "PartA", 1250.5, 1267.0, CommonCutPartnerId: "PartA#1",
                LeftEnd: complexEnd, RightEnd: reviewEnd, IsReversed: true, ProfileAdvanceMm: -40.0, RollDegrees: 90.0));

        var stocks = ImmutableArray.Create(
            new StockRow(1, placements, WasteMm: 472.5, CommonCutCount: 1, RemnantMm: 472.5, StockLengthMm: 3000));

        var unplaced = ImmutableArray.Create(
            new UnplacedPart(new PartInstanceId("PartA#3"), 1250.5, "no bar left"));

        var comparisons = ImmutableArray.Create(
            new StrategySummary("ffd", "First-Fit Decreasing", 2, 0, 0.81, 450, false),
            new StrategySummary("best-fit", "Best-Fit Decreasing", 1, 1, 0.83, 472.5, true));

        var jobs = ImmutableArray.Create(
            new JobReport(
                "job-1",
                "RectangularTube 40x40x2",
                stocks,
                unplaced,
                0.83,
                ImmutableArray.Create(new StockConsumption(3000, 1)),
                comparisons,
                CrossSectionAreaMm2: 304.0,
                MaterialKey: "ss304"));

        var blocked = ImmutableArray.Create(
            new BlockedDefinition("PartC", "PartC", 3, "missing source"));

        var warnings = ImmutableArray.Create("global warning");

        var expected = new PrototypeResult(settings, definitions, jobs, blocked, warnings);

        RecentJobSnapshotStore.Save(SettingsPath, "snap-1_abc", expected);
        PrototypeResult? loaded = RecentJobSnapshotStore.TryLoad(SettingsPath, "snap-1_abc");

        Assert.NotNull(loaded);
        Assert.Equal(expected.Settings.Strategy, loaded!.Settings.Strategy);
        Assert.Equal(expected.Settings.StockLengthMm, loaded.Settings.StockLengthMm);
        Assert.Equal(expected.Settings.StartGapMm, loaded.Settings.StartGapMm);
        Assert.Equal(expected.Settings.InterPartGapMm, loaded.Settings.InterPartGapMm);
        Assert.Equal(expected.Settings.RightClampDeadzoneMm, loaded.Settings.RightClampDeadzoneMm);
        Assert.Equal(expected.Settings.Format, loaded.Settings.Format);
        Assert.Equal(expected.Settings.KerfMm, loaded.Settings.KerfMm);
        Assert.Equal(expected.Settings.RemnantThresholdMm, loaded.Settings.RemnantThresholdMm);
        Assert.Equal(expected.Settings.Objective, loaded.Settings.Objective);
        Assert.Equal(expected.Settings.HeadTrimMm, loaded.Settings.HeadTrimMm);
        Assert.NotNull(loaded.Settings.Inventory);
        Assert.Equal(
            expected.Settings.Inventory!.ByLength.ToArray(),
            loaded.Settings.Inventory!.ByLength.ToArray());

        Assert.Equal(2, loaded.Definitions.Length);
        Assert.Equal(expected.Definitions[0].SourcePath, loaded.Definitions[0].SourcePath);
        Assert.Equal(expected.Definitions[0].Warnings.ToArray(), loaded.Definitions[0].Warnings.ToArray());
        Assert.Equal(expected.Definitions[1].Failures.ToArray(), loaded.Definitions[1].Failures.ToArray());

        JobReport loadedJob = Assert.Single(loaded.Jobs);
        Assert.Equal(304.0, loadedJob.CrossSectionAreaMm2);
        Assert.Equal("ss304", loadedJob.MaterialKey);
        Assert.Equal(expected.Jobs[0].Consumed.ToArray(), loadedJob.Consumed.ToArray());
        Assert.Equal(expected.Jobs[0].StrategyComparisons.ToArray(), loadedJob.StrategyComparisons.ToArray());
        Assert.Equal(expected.Jobs[0].Unplaced.ToArray(), loadedJob.Unplaced.ToArray());

        StockRow loadedStock = Assert.Single(loadedJob.Stocks);
        Assert.Equal(3000, loadedStock.StockLengthMm);
        Assert.Equal(472.5, loadedStock.RemnantMm);
        Assert.Equal(1, loadedStock.CommonCutCount);
        Assert.Equal(2, loadedStock.Placements.Length);

        PlacedRow p1 = loadedStock.Placements[0];
        Assert.Equal(EndCutDto.SquareKind, p1.LeftEnd?.Kind);
        Assert.Equal(EndCutDto.SimpleKind, p1.RightEnd?.Kind);
        Assert.Equal(45.0, p1.RightEnd?.NormalAngleDeg);

        PlacedRow p2 = loadedStock.Placements[1];
        Assert.True(p2.IsReversed);
        Assert.Equal(-40.0, p2.ProfileAdvanceMm);
        Assert.Equal(90.0, p2.RollDegrees);
        Assert.Equal("PartA#1", p2.CommonCutPartnerId);
        Assert.Equal(EndCutDto.ComplexKind, p2.LeftEnd?.Kind);
        Assert.Equal(2, p2.LeftEnd?.Regions.Length);
        Assert.Equal(EndCutDto.ReviewRequiredKind, p2.RightEnd?.Kind);
        Assert.Equal("saddle cope", p2.RightEnd?.Reason);

        Assert.Equal(blocked.ToArray(), loaded.Blocked.ToArray());
        Assert.Equal(warnings.ToArray(), loaded.Warnings.ToArray());
    }

    [Fact]
    public void AppSettings_with_embedded_JobDocument_round_trips_and_prunes_evicted_snapshot_files()
    {
        AppSettings settings = new();
        string recentDir = Path.Combine(_directory, "recent");

        for (int i = 0; i < 7; i++)
        {
            string snapId = $"snap-{i}";
            var minimalResult = new PrototypeResult(
                new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
                ImmutableArray<DefinitionReport>.Empty,
                ImmutableArray<JobReport>.Empty,
                ImmutableArray<BlockedDefinition>.Empty,
                ImmutableArray<string>.Empty);
            RecentJobSnapshotStore.Save(SettingsPath, snapId, minimalResult);

            var jobDoc = new JobDocument(
                Version: JobDocument.CurrentVersion,
                PartsDirectory: $@"C:\jobs\job{i}",
                OutputDirectory: $@"C:\out\job{i}",
                Parts: ImmutableArray.Create(new SavedPartEntry($@"C:\jobs\job{i}\P.step", i + 1)),
                AssemblyMultiplier: 2,
                StockLengthMm: 6000,
                StockBatches: ImmutableArray.Create(new StockBatch(6000, 4)),
                RemnantThresholdMm: 300,
                StartGapMm: 5,
                InterPartGapMm: 3,
                RightClampDeadzoneMm: 100,
                KerfMm: 1.5,
                Strategy: "best-fit",
                CommonCuts: true,
                PreviewMesh: true,
                Objective: NestObjective.MaximizeLongestRemnant,
                ProfileStockRacks: ImmutableArray.Create(
                    new ProfileStockRack("RectangularTube 40x40x2", ImmutableArray.Create(new StockBatch(6000, 3)), "s235", StockProfileCategory.RectangularTube)),
                MaterialKey: "s235",
                AllowUnlistedProfileFallback: true,
                HeadTrimMm: 10);

            settings = settings.WithRecentJob(new RecentJob(
                DateTimeOffset.UnixEpoch.AddMinutes(i),
                $@"C:\jobs\job{i}",
                i + 1,
                Job: jobDoc,
                SnapshotId: snapId));
        }

        AppSettingsStore.SaveTo(SettingsPath, settings);
        AppSettings loaded = AppSettingsStore.LoadFrom(SettingsPath);

        Assert.Equal(settings, loaded);
        Assert.Equal(AppSettings.MaxRecentJobs, loaded.RecentJobs.Length);
        Assert.Equal(new[] { "snap-2", "snap-3", "snap-4", "snap-5", "snap-6" },
            loaded.RecentJobs.Select(j => j.SnapshotId));
        Assert.NotNull(loaded.RecentJobs[0].Job);
        Assert.Equal(2, loaded.RecentJobs[0].Job!.AssemblyMultiplier);
        Assert.Equal(10, loaded.RecentJobs[0].Job!.HeadTrimMm);

        string[] remainingFiles = Directory.GetFiles(recentDir, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray()!;
        Assert.Equal(new[] { "snap-2", "snap-3", "snap-4", "snap-5", "snap-6" }, remainingFiles);
    }

    [Fact]
    public void TryLoadFromPlanJson_and_MatchesRecentJob_validate_directory_and_stock_count()
    {
        string partsDir = Path.Combine(_directory, "parts-a");
        string otherPartsDir = Path.Combine(_directory, "parts-b");
        string outDir = Path.Combine(_directory, "out");
        Directory.CreateDirectory(partsDir);
        Directory.CreateDirectory(otherPartsDir);
        Directory.CreateDirectory(outDir);

        var result = new PrototypeResult(
            new PrototypeRunSettings(
                "best-fit", 6000, 3, 3, 250, "STEP", 1.5,
                Inventory: new StockInventory(new[] { new StockBatch(6000, 3), new StockBatch(12000, 1) }),
                RemnantThresholdMm: 300,
                HeadTrimMm: 5),
            ImmutableArray.Create(
                new DefinitionReport("P1", "P1", Path.Combine(partsDir, "P1.igs"), 2, 500, true,
                    ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(
                new JobReport(
                    "job-1",
                    "RectangularTube 40x40x2",
                    ImmutableArray.Create(
                        new StockRow(
                            1,
                            ImmutableArray.Create(
                                new PlacedRow("P1#1", "P1", 500, 8, null, EndCutDto.From(new SquareEndCut()), EndCutDto.From(new SimpleEndCut(45))),
                                new PlacedRow("P1#2", "P1", 500, 508, "P1#1", EndCutDto.From(new SimpleEndCut(45)), EndCutDto.From(new SquareEndCut()), IsReversed: true, RollDegrees: 180)),
                            WasteMm: 4742,
                            CommonCutCount: 1,
                            RemnantMm: 4742,
                            StockLengthMm: 6000)),
                    ImmutableArray<UnplacedPart>.Empty,
                    0.17,
                    ImmutableArray.Create(new StockConsumption(6000, 1)))),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        ReportWriter.Write(result, outDir);
        string planPath = Path.Combine(outDir, "plan.json");

        PrototypeResult? parsed = RecentJobSnapshotStore.TryLoadFromPlanJson(planPath);
        Assert.NotNull(parsed);
        Assert.True(RecentJobSnapshotStore.MatchesResult(planPath, result));

        var matchingRecent = new RecentJob(DateTimeOffset.UtcNow, partsDir, StockCount: 1);
        var wrongCountRecent = new RecentJob(DateTimeOffset.UtcNow, partsDir, StockCount: 2);
        var wrongFolderRecent = new RecentJob(DateTimeOffset.UtcNow, otherPartsDir, StockCount: 1);

        Assert.True(RecentJobSnapshotStore.MatchesRecentJob(parsed!, matchingRecent));
        Assert.False(RecentJobSnapshotStore.MatchesRecentJob(parsed!, wrongCountRecent));
        Assert.False(RecentJobSnapshotStore.MatchesRecentJob(parsed!, wrongFolderRecent));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
