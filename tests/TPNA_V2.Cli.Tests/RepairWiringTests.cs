using System.Collections.Immutable;
using TPNA_V2.Application;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Cli.Tests;

[Collection("RecognitionCache")]
public class RepairWiringTests : IDisposable
{
    private readonly string _dir =
        Directory.CreateTempSubdirectory("tpna-repair-e2e-").FullName;

    public RepairWiringTests()
    {
        RecognitionCache.Clear();
    }

    public void Dispose()
    {
        RecognitionCache.Clear();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task RunAsync_applies_repair_to_unverified_part_and_promotes_it_into_nesting()
    {
        string worker = CreateFile("worker.exe", "fake-worker");
        string partPath = CreateFile("Square40.step", "ISO-10303-21;square-40");

        // Measured 40.02 x 39.98 x 4.01, held in Pending/review before repair.
        RecognitionOutcome unverified = MakeTubeOutcome(
            partPath, "Square40", "Square40", 40.02, 39.98, 4.01, 1200,
            ProfileValidationStatus.Pending);
        RecognitionCache.Set(worker, partPath, unverified);

        // Baseline WITHOUT --repair: binding gate blocks the unverified part.
        PrototypeResult withoutRepair = await PrototypeRunner.RunAsync(
            NewOptions(worker), CancellationToken.None);

        Assert.Equal(1, withoutRepair.TotalReview);
        Assert.Empty(withoutRepair.Jobs);
        DefinitionReport reviewDef = Assert.Single(withoutRepair.Definitions);
        Assert.False(reviewDef.PlacementReady);
        Assert.Contains(reviewDef.Failures, f => f.Contains("ProfileMeasured", StringComparison.Ordinal));

        // WITH --repair (within 0.05 mm): ProfileRepair.TryApply promotes it to Verified and it nests cleanly.
        var repair = new PartRepairSpec(
            "square40",
            new ProfileCorrection(
                SectionShape.RectangularTube,
                new TubeProfileDimensions(40m, 40m, 4m),
                "operator caliper confirmed"));

        PrototypeResult withRepair = await PrototypeRunner.RunAsync(
            NewOptions(worker, repairs: new[] { repair }), CancellationToken.None);

        Assert.Equal(0, withRepair.TotalReview);
        Assert.Equal(0, withRepair.TotalBlocked);
        Assert.Equal(0, withRepair.TotalUnplaced);
        Assert.Equal(1, withRepair.TotalStocks);
        Assert.Equal(1, withRepair.TotalPlaced);

        DefinitionReport repairedDef = Assert.Single(withRepair.Definitions);
        Assert.True(repairedDef.PlacementReady);
        Assert.Empty(repairedDef.Failures);

        JobReport job = Assert.Single(withRepair.Jobs);
        Assert.Equal("RectangularTube 40x40x4", job.CrossSection);
    }

    [Fact]
    public async Task RunAsync_refuses_repair_targeting_unknown_part_id()
    {
        string worker = CreateFile("worker.exe", "fake-worker");
        _ = CreateFile("Square40.step", "ISO-10303-21;square-40");

        var unknownRepair = new PartRepairSpec(
            "MissingPart",
            new ProfileCorrection(null, new TubeProfileDimensions(40m, 40m, 4m), "typo"));

        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            PrototypeRunner.RunAsync(NewOptions(worker, repairs: new[] { unknownRepair }), CancellationToken.None));

        Assert.Contains("--repair", error.Message, StringComparison.Ordinal);
        Assert.Contains("MissingPart", error.Message, StringComparison.Ordinal);
        Assert.Contains("Square40", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_refuses_repair_when_ProfileRepair_rejects_contradicting_dimensions()
    {
        string worker = CreateFile("worker.exe", "fake-worker");
        string partPath = CreateFile("Square40.step", "ISO-10303-21;square-40");

        RecognitionCache.Set(
            worker, partPath,
            MakeTubeOutcome(partPath, "Square40", "Square40", 40, 40, 4, 1200, ProfileValidationStatus.Pending));

        var badRepair = new PartRepairSpec(
            "Square40",
            new ProfileCorrection(null, new TubeProfileDimensions(50m, 40m, 4m), "wrong nominal"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PrototypeRunner.RunAsync(NewOptions(worker, repairs: new[] { badRepair }), CancellationToken.None));

        Assert.Contains("--repair", error.Message, StringComparison.Ordinal);
        Assert.Contains("Square40", error.Message, StringComparison.Ordinal);
        Assert.Contains("contradict", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_refuses_repair_when_recognition_produced_no_definition()
    {
        string worker = CreateFile("worker.exe", "fake-worker");
        string partPath = CreateFile("Broken.step", "ISO-10303-21;broken");

        var failedObs = new PartObservation(
            partPath, "STEP", RecognitionStatus.NotSingleSolid, "2 solids in file",
            null, null, null, false, null, null, ImmutableArray<string>.Empty);
        var failedOutcome = new RecognitionOutcome(failedObs, null, "recognition NotSingleSolid: 2 solids in file");
        RecognitionCache.Set(worker, partPath, failedOutcome);

        var repair = new PartRepairSpec(
            "Broken",
            new ProfileCorrection(null, new TubeProfileDimensions(40m, 40m, 4m), "try repair"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PrototypeRunner.RunAsync(NewOptions(worker, repairs: new[] { repair }), CancellationToken.None));

        Assert.Contains("--repair", error.Message, StringComparison.Ordinal);
        Assert.Contains("Broken", error.Message, StringComparison.Ordinal);
        Assert.Contains("did not produce a definition", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cli_nest_with_repair_flag_repairs_and_nests_end_to_end()
    {
        string worker = CreateFile("worker.exe", "fake-worker");
        string partPath = CreateFile("Square40.step", "ISO-10303-21;square-40");
        string outDir = Path.Combine(_dir, "cli-out");

        RecognitionCache.Set(
            worker, partPath,
            MakeTubeOutcome(partPath, "Square40", "Square40", 40.02, 39.98, 4.0, 1200, ProfileValidationStatus.CannotVerify));

        (int exitCode, string stdout, string stderr) = await ProgramTests.InvokeAsync(
            "nest",
            "--parts", _dir,
            "--worker", worker,
            "--out", outDir,
            "--repair", "Square40:dims=40x40x4,reason=caliper verified");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("stocks=1", stdout, StringComparison.Ordinal);
        Assert.Contains("review=0", stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(outDir, "report.md")));
    }

    [Fact]
    public async Task Cli_nest_with_refused_repair_exits_2_with_clear_error()
    {
        string worker = CreateFile("worker.exe", "fake-worker");
        string partPath = CreateFile("Square40.step", "ISO-10303-21;square-40");
        string outDir = Path.Combine(_dir, "cli-out-refused");

        RecognitionCache.Set(
            worker, partPath,
            MakeTubeOutcome(partPath, "Square40", "Square40", 40, 40, 4, 1200, ProfileValidationStatus.Pending));

        (int exitCode, _, string stderr) = await ProgramTests.InvokeAsync(
            "nest",
            "--parts", _dir,
            "--worker", worker,
            "--out", outDir,
            "--repair", "Square40:dims=50x40x4,reason=too far");

        Assert.Equal(2, exitCode);
        Assert.Contains("--repair", stderr, StringComparison.Ordinal);
        Assert.Contains("contradict", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Cli_nest_with_unknown_repair_part_exits_2_with_clear_error()
    {
        string worker = CreateFile("worker.exe", "fake-worker");
        _ = CreateFile("Square40.step", "ISO-10303-21;square-40");
        string outDir = Path.Combine(_dir, "cli-out-unknown");

        (int exitCode, _, string stderr) = await ProgramTests.InvokeAsync(
            "nest",
            "--parts", _dir,
            "--worker", worker,
            "--out", outDir,
            "--repair", "NoSuchPart:dims=40x40x4,reason=typo");

        Assert.Equal(2, exitCode);
        Assert.Contains("--repair", stderr, StringComparison.Ordinal);
        Assert.Contains("NoSuchPart", stderr, StringComparison.Ordinal);
        Assert.Contains("unknown", stderr, StringComparison.OrdinalIgnoreCase);
    }

    private string CreateFile(string name, string content)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private PrototypeOptions NewOptions(string worker, IReadOnlyList<PartRepairSpec>? repairs = null) =>
        new(
            PartsDirectory: _dir,
            StockLengthMm: 6000,
            StartGapMm: 0,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 0,
            Strategy: "best-fit",
            Format: "STEP",
            WorkerPath: worker,
            Timeout: TimeSpan.FromSeconds(5),
            OutputDirectory: Path.Combine(_dir, "out"),
            Repairs: repairs);

    private static RecognitionOutcome MakeTubeOutcome(
        string sourcePath,
        string definitionId,
        string name,
        double widthMm,
        double heightMm,
        double wallMm,
        double lengthMm,
        ProfileValidationStatus status)
    {
        double[] outer = Enumerable.Repeat(widthMm, 360).ToArray();
        double[] inner = Enumerable.Repeat(widthMm - 2 * wallMm, 360).ToArray();

        var raw = new PartObservation(
            sourcePath,
            "STEP",
            RecognitionStatus.Observed,
            FailureReason: null,
            Section: new SectionObservation("SQUARE", widthMm, heightMm, wallMm, wallMm, 0, outer, inner, lengthMm / 2),
            EndA: new EndObservation("SQUARE", null, ImmutableArray<CutFaceRegion>.Empty, "square"),
            EndB: new EndObservation("SQUARE", null, ImmutableArray<CutFaceRegion>.Empty, "square"),
            ContourSampleValid: true,
            Contour: null,
            LengthMm: lengthMm,
            Evidence: ImmutableArray<string>.Empty);

        PartObservation assigned = ContourEvidence.Assign(new[] { raw })[0];
        RecognitionOutcome mapped = DomainMapper.ToOutcome(assigned, new PartDefinitionId(definitionId), name);
        ImportedPartDefinition withStatus = mapped.Definition!.WithProfile(mapped.Definition.Profile.WithStatus(status));
        return mapped with { Definition = withStatus };
    }
}
