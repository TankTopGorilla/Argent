using System.Collections.Immutable;
using Argent.Application;
using Argent.Domain;
using Argent.Geometry.Mapping;
using Argent.Geometry.Recognition;

namespace Argent.Cli.Tests;

[Collection("RecognitionCache")]
public class RecognitionCacheTests : IDisposable
{
    private readonly string _dir =
        Directory.CreateTempSubdirectory("argent-cache-").FullName;

    public RecognitionCacheTests()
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
    public void TryGet_returns_cached_outcome_for_unchanged_file_and_normalizes_paths_case_insensitively()
    {
        string worker = CreateFile("worker.exe", "worker-v1");
        string part = CreateFile("PartA.step", "ISO-10303-21;payload");
        RecognitionOutcome expected = MakeSuccessOutcome(part, "import-0-PartA", "PartA", 1200);

        RecognitionCache.Set(worker, part, expected);

        string altCasePart = Path.Combine(_dir, "parta.STEP");
        string unnormalizedWorker = Path.Combine(_dir, ".", "WORKER.EXE");

        bool hit = RecognitionCache.TryGet(unnormalizedWorker, altCasePart, out RecognitionOutcome? actual);

        Assert.True(hit);
        Assert.Same(expected, actual);
    }

    [Fact]
    public void TryGet_misses_after_part_file_length_changes()
    {
        string worker = CreateFile("worker.exe", "worker-v1");
        string part = CreateFile("PartA.step", "ISO-10303-21;v1");
        RecognitionOutcome outcome = MakeSuccessOutcome(part, "PartA", "PartA", 1200);

        RecognitionCache.Set(worker, part, outcome);
        Assert.True(RecognitionCache.TryGet(worker, part, out _));

        DateTime originalWriteUtc = File.GetLastWriteTimeUtc(part);
        File.WriteAllText(part, "ISO-10303-21;v1-longer-payload");
        // Even if the filesystem timestamp stayed identical, the byte length changed.
        File.SetLastWriteTimeUtc(part, originalWriteUtc);

        Assert.False(RecognitionCache.TryGet(worker, part, out _));
    }

    [Fact]
    public void TryGet_misses_after_part_file_last_write_time_changes()
    {
        string worker = CreateFile("worker.exe", "worker-v1");
        string part = CreateFile("PartA.step", "ISO-10303-21;v1");
        RecognitionOutcome outcome = MakeSuccessOutcome(part, "PartA", "PartA", 1200);

        RecognitionCache.Set(worker, part, outcome);
        Assert.True(RecognitionCache.TryGet(worker, part, out _));

        // Same byte length, newer last-write timestamp.
        File.WriteAllText(part, "ISO-10303-21;v2");
        File.SetLastWriteTimeUtc(part, File.GetLastWriteTimeUtc(part).AddSeconds(5));

        Assert.False(RecognitionCache.TryGet(worker, part, out _));
    }

    [Fact]
    public void TryGet_misses_for_different_worker_path_or_rebuilt_worker()
    {
        string workerA = CreateFile("worker-a.exe", "worker-a");
        string workerB = CreateFile("worker-b.exe", "worker-b");
        string part = CreateFile("PartA.step", "ISO-10303-21;payload");
        RecognitionOutcome outcome = MakeSuccessOutcome(part, "PartA", "PartA", 1200);

        RecognitionCache.Set(workerA, part, outcome);

        Assert.True(RecognitionCache.TryGet(workerA, part, out _));
        Assert.False(RecognitionCache.TryGet(workerB, part, out _));

        // Rebuilding workerA updates its LastWriteTimeUtc and invalidates cached entries.
        File.SetLastWriteTimeUtc(workerA, File.GetLastWriteTimeUtc(workerA).AddSeconds(10));
        Assert.False(RecognitionCache.TryGet(workerA, part, out _));
    }

    [Fact]
    public void TryGet_misses_when_sibling_geometry_or_worker_dll_changes()
    {
        string workerDir = Path.Combine(_dir, "worker-bin");
        Directory.CreateDirectory(workerDir);
        string workerExe = Path.Combine(workerDir, "Argent.Recognition.Worker.exe");
        string geomDll = Path.Combine(workerDir, "Argent.Geometry.dll");
        File.WriteAllText(workerExe, "exe-host");
        File.WriteAllText(geomDll, "geom-v1");

        string part = CreateFile("PartGeom.step", "ISO-10303-21;geom");
        RecognitionOutcome outcome = MakeSuccessOutcome(part, "PartGeom", "PartGeom", 1200);

        RecognitionCache.Set(workerExe, part, outcome);
        Assert.True(RecognitionCache.TryGet(workerExe, part, out _));

        // Rebuilding Argent.Geometry.dll without touching the apphost exe must invalidate the cache.
        File.WriteAllText(geomDll, "geom-v2-longer");
        File.SetLastWriteTimeUtc(geomDll, File.GetLastWriteTimeUtc(geomDll).AddSeconds(10));
        Assert.False(RecognitionCache.TryGet(workerExe, part, out _));
    }

    [Theory]
    [InlineData(RecognitionStatus.WorkerCrashed)]
    [InlineData(RecognitionStatus.WorkerTimeout)]
    [InlineData(RecognitionStatus.WorkerCancelled)]
    [InlineData(RecognitionStatus.WorkerStartFailed)]
    [InlineData(RecognitionStatus.ProtocolFailed)]
    [InlineData(RecognitionStatus.EnvironmentFailed)]
    [InlineData(RecognitionStatus.LoadFailed)]
    public void Transient_and_worker_failures_are_never_cached(RecognitionStatus status)
    {
        string worker = Path.Combine(_dir, "synthetic-worker.exe");
        string part = CreateFile("PartA.step", "ISO-10303-21;payload");
        RecognitionOutcome failure = MakeFailureOutcome(part, status, "transient failure");

        RecognitionCache.Set(worker, part, failure);

        Assert.False(RecognitionCache.TryGet(worker, part, out _));
    }

    [Theory]
    [InlineData(RecognitionStatus.NotSingleSolid)]
    [InlineData(RecognitionStatus.MeasurementFailed)]
    public void Clean_domain_failures_are_cached(RecognitionStatus status)
    {
        string worker = Path.Combine(_dir, "synthetic-worker.exe");
        string part = CreateFile("PartA.step", "ISO-10303-21;payload");
        RecognitionOutcome domainFailure = MakeFailureOutcome(part, status, "geometry verdict");

        RecognitionCache.Set(worker, part, domainFailure);

        Assert.True(RecognitionCache.TryGet(worker, part, out RecognitionOutcome? actual));
        Assert.Same(domainFailure, actual);
    }

    [Fact]
    public void Cache_is_bounded_and_Clear_empties_it()
    {
        string worker = Path.Combine(_dir, "synthetic-worker.exe");

        for (int i = 0; i < RecognitionCache.MaxEntries + 20; i++)
        {
            string part = CreateFile($"P{i}.step", $"payload-{i}");
            RecognitionCache.Set(worker, part, MakeSuccessOutcome(part, $"P{i}", $"P{i}", 1000 + i));
        }

        Assert.True(RecognitionCache.Count <= RecognitionCache.MaxEntries);

        RecognitionCache.Clear();
        Assert.Equal(0, RecognitionCache.Count);
    }

    [Fact]
    public async Task InspectBatchAsync_and_PrototypeRunner_reuse_cached_entries_without_spawning_worker_and_rebind_ids()
    {
        // Deliberately absent worker: any cache miss would hit WorkerStartFailed instead of nesting.
        string missingWorker = Path.Combine(_dir, "nonexistent-worker.exe");
        string partA = CreateFile("Alpha.step", "ISO-10303-21;alpha");
        string partB = CreateFile("Beta.step", "ISO-10303-21;beta");

        // Pre-populate as if the Import Parts dialog had inspected these two files with synthetic ids.
        RecognitionCache.Set(missingWorker, partA, MakeSuccessOutcome(partA, "import-0-Alpha", "Alpha", 1000));
        RecognitionCache.Set(missingWorker, partB, MakeSuccessOutcome(partB, "import-1-Beta", "Beta", 1500));

        // 1. InspectBatchAsync hits cache for both files in input order without launching the worker.
        IReadOnlyList<PartRecognitionInfo> inspected = await PartInspectionService.InspectBatchAsync(
            new[] { partB, partA },
            missingWorker,
            TimeSpan.FromSeconds(5));

        Assert.Equal(2, inspected.Count);
        Assert.True(inspected[0].Succeeded);
        Assert.Equal(1500, inspected[0].LengthMm);
        Assert.True(inspected[1].Succeeded);
        Assert.Equal(1000, inspected[1].LengthMm);

        // 2. PrototypeRunner hits cache for both files, skips spawning the worker, and rebinds the
        //    synthetic "import-*" ids back to the real part definition ids ("Alpha", "Beta").
        var options = new PrototypeOptions(
            PartsDirectory: string.Empty,
            StockLengthMm: 6000,
            StartGapMm: 0,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 0,
            Strategy: "best-fit",
            Format: "STEP",
            WorkerPath: missingWorker,
            Timeout: TimeSpan.FromSeconds(5),
            OutputDirectory: Path.Combine(_dir, "out"),
            Quantities: ImmutableArray.Create(
                new PartQuantity("Alpha", 2),
                new PartQuantity("Beta", 1)),
            PartFiles: ImmutableArray.Create(partA, partB));

        PrototypeResult result = await PrototypeRunner.RunAsync(options, CancellationToken.None);

        Assert.Equal(2, result.Definitions.Length);
        Assert.Equal("Alpha", result.Definitions[0].DefinitionId);
        Assert.True(result.Definitions[0].PlacementReady);
        Assert.Equal("Beta", result.Definitions[1].DefinitionId);
        Assert.True(result.Definitions[1].PlacementReady);
        Assert.Equal(1, result.TotalStocks);
        Assert.Equal(3, result.TotalPlaced);
    }

    [Fact]
    public async Task Partial_cache_hits_preserve_original_input_order_and_do_not_cache_failed_misses()
    {
        string missingWorker = Path.Combine(_dir, "nonexistent-worker.exe");
        string partA = CreateFile("A.step", "ISO-10303-21;a");
        string partB = CreateFile("B.step", "ISO-10303-21;b");
        string partC = CreateFile("C.step", "ISO-10303-21;c");

        // Only the middle file B is cached; A and C will miss and hit WorkerStartFailed.
        RecognitionCache.Set(missingWorker, partB, MakeSuccessOutcome(partB, "import-0-B", "B", 1250));

        IReadOnlyList<PartRecognitionInfo> inspected = await PartInspectionService.InspectBatchAsync(
            new[] { partA, partB, partC },
            missingWorker,
            TimeSpan.FromSeconds(5));

        Assert.Equal(3, inspected.Count);
        Assert.False(inspected[0].Succeeded);
        Assert.True(inspected[1].Succeeded);
        Assert.Equal(1250, inspected[1].LengthMm);
        Assert.False(inspected[2].Succeeded);

        // Failed misses must not have polluted the cache.
        Assert.False(RecognitionCache.TryGet(missingWorker, partA, out _));
        Assert.True(RecognitionCache.TryGet(missingWorker, partB, out _));
        Assert.False(RecognitionCache.TryGet(missingWorker, partC, out _));

        // Same mixed hit/miss ordering check through PrototypeRunner.RunAsync.
        var options = new PrototypeOptions(
            PartsDirectory: string.Empty,
            StockLengthMm: 6000,
            StartGapMm: 0,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 0,
            Strategy: "best-fit",
            Format: "STEP",
            WorkerPath: missingWorker,
            Timeout: TimeSpan.FromSeconds(5),
            OutputDirectory: Path.Combine(_dir, "out-partial"),
            Quantities: default,
            PartFiles: ImmutableArray.Create(partA, partB, partC));

        PrototypeResult result = await PrototypeRunner.RunAsync(options, CancellationToken.None);

        Assert.Equal(3, result.Definitions.Length);
        Assert.Equal("A", result.Definitions[0].DefinitionId);
        Assert.False(result.Definitions[0].PlacementReady);
        Assert.Equal("B", result.Definitions[1].DefinitionId);
        Assert.True(result.Definitions[1].PlacementReady);
        Assert.Equal("C", result.Definitions[2].DefinitionId);
        Assert.False(result.Definitions[2].PlacementReady);
    }

    private string CreateFile(string name, string content)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static RecognitionOutcome MakeFailureOutcome(
        string sourcePath, RecognitionStatus status, string reason)
    {
        var observation = new PartObservation(
            sourcePath,
            "STEP",
            status,
            reason,
            Section: null,
            EndA: null,
            EndB: null,
            ContourSampleValid: false,
            Contour: null,
            LengthMm: null,
            Evidence: ImmutableArray.Create(reason));

        return new RecognitionOutcome(observation, Definition: null, ReviewReason: reason);
    }

    private static RecognitionOutcome MakeSuccessOutcome(
        string sourcePath, string definitionId, string name, double lengthMm)
    {
        double[] outer = Enumerable.Repeat(40.0, 360).ToArray();
        double[] inner = Enumerable.Repeat(32.0, 360).ToArray();

        var raw = new PartObservation(
            sourcePath,
            "STEP",
            RecognitionStatus.Observed,
            FailureReason: null,
            Section: new SectionObservation("SQUARE", 40, 40, 4, 4, 0, outer, inner, lengthMm / 2),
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
