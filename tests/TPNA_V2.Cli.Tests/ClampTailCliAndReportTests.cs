using System.Collections.Immutable;
using System.Text.Json;
using TPNA_V2.Application;
using TPNA_V2.Cli;
using TPNA_V2.Domain;

namespace TPNA_V2.Cli.Tests;

public class ClampTailCliAndReportTests
{
    private static PrototypeResult BuildResult(
        bool allowTailRecovery,
        bool includeTailPlacement,
        double rightClampMm = 250,
        double intermediateGapMm = 150,
        double remnantThresholdMm = 300)
    {
        var settings = new PrototypeRunSettings(
            Strategy: "best-fit",
            StockLengthMm: 6000,
            StartGapMm: 0,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: rightClampMm,
            Format: "STEP",
            KerfMm: 0,
            Inventory: null,
            RemnantThresholdMm: remnantThresholdMm,
            Objective: NestObjective.MinimizeStocks,
            HeadTrimMm: 0,
            AllowClampTailRecovery: allowTailRecovery);

        var definitions = ImmutableArray.Create(
            new DefinitionReport("P1", "MainBeam", @"C:\parts\P1.step", 1, 5250, true, ImmutableArray<string>.Empty, ImmutableArray<string>.Empty),
            new DefinitionReport("P2", "TailBrace", @"C:\parts\P2.step", 1, 600, true, ImmutableArray<string>.Empty, ImmutableArray<string>.Empty));

        var sq = new EndCutDto(EndCutDto.SquareKind, 0, ImmutableArray<CutFaceDto>.Empty, null);

        ImmutableArray<PlacedRow> placements;
        StockRow stock;
        if (includeTailPlacement)
        {
            double tailLength = 600;
            double tailStart = 6000 - tailLength; // 5400
            double gapStart = tailStart - intermediateGapMm; // 5250
            double? rem = intermediateGapMm >= remnantThresholdMm ? intermediateGapMm : 0;

            placements = ImmutableArray.Create(
                new PlacedRow("P1#1", "P1", gapStart, 0, null, sq, sq, false, 0, 0, IsTailPiece: false),
                new PlacedRow("P2#1", "P2", tailLength, tailStart, null, sq, sq, false, 0, 0, IsTailPiece: true));

            stock = new StockRow(
                Index: 1,
                Placements: placements,
                WasteMm: intermediateGapMm,
                CommonCutCount: 0,
                RemnantMm: rem,
                StockLengthMm: 6000,
                IntermediateGapStartMm: gapStart,
                IntermediateGapMm: intermediateGapMm,
                RecoveredClampMm: rightClampMm);
        }
        else
        {
            placements = ImmutableArray.Create(
                new PlacedRow("P1#1", "P1", 5250, 0, null, sq, sq, false, 0, 0, IsTailPiece: false));

            stock = new StockRow(
                Index: 1,
                Placements: placements,
                WasteMm: 500,
                CommonCutCount: 0,
                RemnantMm: 500,
                StockLengthMm: 6000);
        }

        var job = new JobReport(
            JobId: "job-01",
            CrossSection: "RectangularTube 40x40x4",
            Stocks: ImmutableArray.Create(stock),
            Unplaced: ImmutableArray<UnplacedPart>.Empty,
            Utilization: includeTailPlacement ? (5250.0 + 600.0) / 6000.0 : 5250.0 / 5750.0,
            Consumed: ImmutableArray.Create(new StockConsumption(6000, 1)));

        return new PrototypeResult(
            settings,
            definitions,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);
    }

    [Fact]
    public void ParseNest_parses_clamp_tail_recovery_flag_and_defaults_to_false()
    {
        PrototypeOptions defaultOpts = Program.ParseNest(new[] { "--parts", "." });
        Assert.False(defaultOpts.AllowClampTailRecovery);

        PrototypeOptions enabledOpts = Program.ParseNest(new[]
        {
            "--parts", ".", "--clamp", "250", "--clamp-tail-recovery", "true",
        });
        Assert.True(enabledOpts.AllowClampTailRecovery);
        Assert.Equal(250, enabledOpts.RightClampDeadzoneMm);

        PrototypeOptions disabledOpts = Program.ParseNest(new[]
        {
            "--parts", ".", "--clamp-tail-recovery", "false",
        });
        Assert.False(disabledOpts.AllowClampTailRecovery);

        Assert.Throws<ArgumentException>(() =>
            Program.ParseNest(new[] { "--parts", ".", "--clamp-tail-recovery", "maybe" }));
    }

    [Fact]
    public void PlanJson_omits_tail_recovery_fields_when_disabled()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tpna-tail-omit-" + Guid.NewGuid().ToString("N"));
        try
        {
            PrototypeResult result = BuildResult(allowTailRecovery: false, includeTailPlacement: false);
            ReportWriter.Write(result, dir);

            string json = File.ReadAllText(Path.Combine(dir, "plan.json"));
            Assert.DoesNotContain("allowClampTailRecovery", json, StringComparison.Ordinal);
            Assert.DoesNotContain("isTailPiece", json, StringComparison.Ordinal);
            Assert.DoesNotContain("intermediateGapMm", json, StringComparison.Ordinal);
            Assert.DoesNotContain("recoveredClampMm", json, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Reports_and_plan_roundtrip_tail_piece_with_operator_clarity()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tpna-tail-rep-" + Guid.NewGuid().ToString("N"));
        try
        {
            PrototypeResult result = BuildResult(allowTailRecovery: true, includeTailPlacement: true, intermediateGapMm: 150);
            ReportWriter.Write(result, dir);
            HtmlReportWriter.Write(result, dir);
            LabelsReportWriter.Write(result, dir);
            CsvReportWriter.WriteAll(result, dir);

            string planPath = Path.Combine(dir, "plan.json");
            string md = File.ReadAllText(Path.Combine(dir, "report.md"));
            string html = File.ReadAllText(Path.Combine(dir, "report.html"));
            string labels = File.ReadAllText(Path.Combine(dir, "labels.html"));
            string csv = File.ReadAllText(Path.Combine(dir, "cutlist.csv"));

            // PlanDocument accepts valid tail-piece plan.
            ExportPlan loaded = PlanDocument.Load(planPath);
            Assert.True(loaded.AllowClampTailRecovery);
            Assert.Single(loaded.Jobs);
            Assert.Equal(2, loaded.Jobs[0].Stocks[0].Placements.Length);
            Assert.False(loaded.Jobs[0].Stocks[0].Placements[0].IsTailPiece);
            Assert.True(loaded.Jobs[0].Stocks[0].Placements[1].IsTailPiece);

            // RecentJobSnapshotStore.TryLoadFromPlanJson preserves tail fields.
            PrototypeResult? rehydrated = RecentJobSnapshotStore.TryLoadFromPlanJson(planPath);
            Assert.NotNull(rehydrated);
            Assert.True(rehydrated!.Settings.AllowClampTailRecovery);
            Assert.True(rehydrated.Jobs[0].Stocks[0].HasTailPiece);
            Assert.Equal(150, rehydrated.Jobs[0].Stocks[0].IntermediateGapMm, 3);
            Assert.Equal(250, rehydrated.Jobs[0].Stocks[0].RecoveredClampMm, 3);

            // Operator clarity across all reports.
            Assert.Contains("TAIL · KEEP IN CHUCK", md);
            Assert.Contains("Raw 90° (no cut — stays in chuck)", md);
            Assert.Contains("Isolated intermediate scrap before tail piece", md);

            Assert.Contains("KEEP IN CHUCK", html);
            Assert.Contains("tail-notice", html);
            Assert.Contains("Isolated intermediate scrap", html);

            Assert.Contains("KEEP IN CHUCK · RAW REAR END", labels);
            Assert.Contains("tail-label", labels);

            Assert.Contains("Raw 90° (no cut - stays in chuck)", csv);
            Assert.Contains("TAIL · KEEP IN CHUCK", csv);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, 250, 5400, 600, "not enabled")]
    [InlineData(true, 0, 5400, 600, "positive right clamp deadzone")]
    [InlineData(true, 250, 5300, 600, "not flush with stock length")]
    [InlineData(true, 250, 5800, 200, "inside the right clamp deadzone")]
    public void PlanDocument_rejects_invalid_tail_piece_placements(
        bool allowTail, double clampMm, double tailStart, double tailLen, string expectedMessageFragment)
    {
        string dir = Path.Combine(Path.GetTempPath(), "tpna-tail-bad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string planPath = Path.Combine(dir, "plan.json");
            var payload = new
            {
                settings = new
                {
                    units = "mm",
                    axis = "+X",
                    strategy = "best-fit",
                    format = "STEP",
                    stockLengthMm = 6000.0,
                    startGapMm = 0.0,
                    interPartGapMm = 3.0,
                    rightClampDeadzoneMm = clampMm,
                    kerfMm = 0.0,
                    headTrimMm = 0.0,
                    allowClampTailRecovery = allowTail,
                },
                definitions = new[]
                {
                    new { id = "P2", name = "TailBrace", quantity = 1, sourcePath = @"C:\parts\P2.step", placementReady = true },
                },
                jobs = new[]
                {
                    new
                    {
                        id = "job-01",
                        crossSection = "RectangularTube 40x40x4",
                        stocks = new[]
                        {
                            new
                            {
                                index = 1,
                                stockLengthMm = 6000.0,
                                placements = new[]
                                {
                                    new
                                    {
                                        instanceId = "P2#1",
                                        definitionId = "P2",
                                        lengthMm = tailLen,
                                        startMm = tailStart,
                                        endMm = tailStart + tailLen,
                                        isTailPiece = true,
                                    },
                                },
                            },
                        },
                    },
                },
            };

            File.WriteAllText(planPath, JsonSerializer.Serialize(payload));
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(planPath));
            Assert.Contains(expectedMessageFragment, ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Settings_JobFile_and_Snapshot_roundtrip_ClampTailRecovery()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tpna-tail-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // AppSettings round-trip
            string settingsPath = Path.Combine(dir, "settings.json");
            var settings = new AppSettings(RightClampDeadzoneMm: 250, ClampTailRecovery: true);
            AppSettingsStore.SaveTo(settingsPath, settings);
            AppSettings loadedSettings = AppSettingsStore.LoadFrom(settingsPath);
            Assert.True(loadedSettings.ClampTailRecovery);
            Assert.Equal(settings, loadedSettings);

            // JobFile round-trip
            string jobPath = Path.Combine(dir, "job.tpna-job.json");
            var jobDoc = new JobDocument(RightClampDeadzoneMm: 250, ClampTailRecovery: true);
            JobFileStore.Save(jobPath, jobDoc);
            JobDocument loadedJob = JobFileStore.Load(jobPath);
            Assert.True(loadedJob.ClampTailRecovery);
            Assert.Equal(jobDoc, loadedJob);

            // RecentJobSnapshotStore sidecar round-trip
            PrototypeResult result = BuildResult(allowTailRecovery: true, includeTailPlacement: true, intermediateGapMm: 420);
            RecentJobSnapshotStore.Save(settingsPath, "snap-tail-1", result);
            PrototypeResult? loadedSnap = RecentJobSnapshotStore.TryLoad(settingsPath, "snap-tail-1");
            Assert.NotNull(loadedSnap);
            Assert.True(loadedSnap!.Settings.AllowClampTailRecovery);
            Assert.Equal(1, loadedSnap.TotalTailPieces);
            Assert.Equal(250, loadedSnap.TotalRecoveredClampMm, 3);
            Assert.Equal(420, loadedSnap.Jobs[0].Stocks[0].IntermediateGapMm, 3);
            Assert.Equal(420, loadedSnap.Jobs[0].Stocks[0].RemnantMm!.Value, 3);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
