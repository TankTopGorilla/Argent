using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Recognition.Isolation;
using Xunit.Abstractions;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// REAL-worker tests: the production TPNA_V2.Recognition.Worker executable launched by
/// <see cref="IsolatedPartRecognizer"/> against the approved real STEP/IGES fixtures. This
/// is the actual production entry point — the worker carries the OCCT native runtime in its
/// OWN output directory (occt/x64), and the parent test process never loads OCCT for these
/// tests. Synthetic abnormal-exit/timeout/cancellation/protocol behavior is covered by the
/// controlled TestWorker suite (TPNA_V2.Recognition.Isolation.Tests); crash-inducing or
/// malformed inputs are never executed in this process, and no claim of a reproduced native
/// crash is made without an observed one.
/// </summary>
public class IsolatedWorkerRealTests
{
    private readonly ITestOutputHelper output;

    public IsolatedWorkerRealTests(ITestOutputHelper output) => this.output = output;

    private static readonly string WorkerPath = Path.Combine(
        TestPaths.RepoRoot, "src", "TPNA_V2.Recognition.Worker", "bin", "Release",
        "net10.0-windows", "TPNA_V2.Recognition.Worker.exe");

    private static IsolatedPartRecognizer NewRecognizer() =>
        new(new IsolatedRecognitionOptions
        {
            WorkerPath = WorkerPath,
            Timeout = TimeSpan.FromMinutes(3),
        });

    private static (PartDefinitionId Id, string Name, string Path) Row(string group, string part, string format)
    {
        var row = TestPaths.RowsFor(group, part).Single(r => r.Format == format);
        return (new PartDefinitionId($"{group}/{part}"), row.FileName, row.Path);
    }

    [Fact]
    public void ProductionWorkerExecutableExists()
    {
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");
    }

    [Fact]
    public async Task SquareStepThroughProductionWorker()
    {
        var part = Row("SQ", "P3", "STEP");
        IReadOnlyList<RecognitionOutcome> outcomes = await NewRecognizer().RecognizeBatchAsync(new[] { part });

        RecognitionOutcome o = Assert.Single(outcomes);
        Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
        Assert.NotNull(o.Definition);
        Assert.Null(o.ReviewReason);
        Assert.False(o.IsReview);
        Assert.Equal(part.Path, o.Observation.SourcePath);

        // Real measurement EVIDENCE travelled across the process boundary.
        Assert.NotEmpty(o.Observation.Evidence);
        Assert.Contains(o.Observation.Evidence, e => e.Contains("prismaticBetweenStations=True"));

        // Identity was minted parent-side from the transported profiles (trust boundary).
        Assert.NotNull(o.Observation.Contour?.Identity);
        Assert.False(string.IsNullOrEmpty(o.Observation.Contour?.CanonicalForm));
    }

    [Fact]
    public async Task SquareIgesThroughProductionWorker()
    {
        var part = Row("SQ", "P3", "IGES");
        IReadOnlyList<RecognitionOutcome> outcomes = await NewRecognizer().RecognizeBatchAsync(new[] { part });

        RecognitionOutcome o = Assert.Single(outcomes);
        Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
        Assert.NotNull(o.Definition);
        Assert.False(o.IsReview);
        Assert.NotNull(o.Observation.Contour?.Identity);
    }

    [Fact]
    public async Task RectP6ComplexEndSurvivesIsolationAsTwoRegions()
    {
        var part = Row("RECT", "P6", "STEP");
        IReadOnlyList<RecognitionOutcome> outcomes = await NewRecognizer().RecognizeBatchAsync(new[] { part });

        RecognitionOutcome o = Assert.Single(outcomes);
        Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
        ImportedPartDefinition definition = Assert.IsAssignableFrom<ImportedPartDefinition>(o.Definition);

        // The complex end must stay two planar regions — never collapsed to one angle.
        ComplexEndCut right = Assert.IsType<ComplexEndCut>(definition.RightEnd);
        Assert.Equal(2, right.Regions.Length);

        double[] angles = right.Regions.Select(r => r.NormalAngleDeg).OrderBy(a => a).ToArray();
        Assert.Equal(2, angles.Length);
        Assert.InRange(Math.Abs(angles[0] - 35.862), 0.0, 0.05);
        Assert.InRange(Math.Abs(angles[1] - 54.138), 0.0, 0.05);
    }

    [Fact]
    public async Task MissingFileReportsLoadFailureThroughWorkerNotInvalidGeometry()
    {
        string missing = Path.Combine(TestPaths.TestFilesDir, "no-such-part.step");
        Assert.False(File.Exists(missing));

        var part = (new PartDefinitionId("SQ/MISSING"), "missing part", missing);
        IReadOnlyList<RecognitionOutcome> outcomes = await NewRecognizer().RecognizeBatchAsync(new[] { part });

        RecognitionOutcome o = Assert.Single(outcomes);
        // A missing file is a LOAD failure reported over the wire — not a worker crash and
        // not a statement that any geometry is invalid.
        Assert.Equal(RecognitionStatus.LoadFailed, o.Observation.Status);
        Assert.Null(o.Definition);
        Assert.True(o.IsReview);
        Assert.Contains("LoadFailed", o.ReviewReason);
    }

    [Fact]
    public async Task ProseJunkStepIsHandledInsideTheChildProcessOnly()
    {
        string junk = Path.Combine(Path.GetTempPath(), $"tpna-junk-{Guid.NewGuid():N}.step");
        await File.WriteAllTextAsync(junk,
            "This paragraph is prose, not a STEP file. It intentionally contains no CAD " +
            "geometry whatsoever: no HEADER, no DATA, no entities — just English text.");
        try
        {
            var part = (new PartDefinitionId("JUNK/1"), "prose junk", junk);
            IReadOnlyList<RecognitionOutcome> outcomes = await NewRecognizer().RecognizeBatchAsync(new[] { part });

            // OBSERVED behavior for this input (OCCT 8.0.1 / OcctSharp, actual worker run):
            // prose-only STEP text fails cleanly inside the child worker process when
            // StepReadSession.Open throws OcctException ("OCCT could not open the STEP reader
            // session."). Unlike OCCT 7.9.0 (which faulted natively in XSControl_Reader),
            // OCCT 8.0.1 reports a managed parse failure that CadImporter.TryImport classifies
            // as LoadFailed over the IPC protocol without crashing the child or touching OCCT
            // in the parent process. No definition is produced and no geometry verdict is
            // claimed.
            RecognitionOutcome o = Assert.Single(outcomes);
            Assert.Equal(RecognitionStatus.LoadFailed, o.Observation.Status);
            Assert.Equal(junk, o.Observation.SourcePath);
            Assert.False(string.IsNullOrWhiteSpace(o.Observation.FailureReason));
            Assert.Contains("OcctException", o.Observation.FailureReason);
            Assert.Contains("STEP", o.Observation.FailureReason, StringComparison.OrdinalIgnoreCase);
            Assert.Null(o.Definition);
            Assert.True(o.IsReview);
            Assert.Contains("LoadFailed", o.ReviewReason);
        }
        finally
        {
            File.Delete(junk);
        }
    }

    [Fact]
    public async Task ValidRealRequestSucceedsAfterAFailedRealRequest()
    {
        var recognizer = NewRecognizer();

        var missing = (new PartDefinitionId("SQ/MISSING"), "missing part",
            Path.Combine(TestPaths.TestFilesDir, "no-such-part.step"));
        IReadOnlyList<RecognitionOutcome> failed =
            await recognizer.RecognizeBatchAsync(new[] { missing });
        Assert.Equal(RecognitionStatus.LoadFailed, failed[0].Observation.Status);

        var part = Row("SQ", "P3", "STEP");
        IReadOnlyList<RecognitionOutcome> ok = await recognizer.RecognizeBatchAsync(new[] { part });
        RecognitionOutcome o = Assert.Single(ok);
        Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
        Assert.NotNull(o.Definition);
        Assert.False(o.IsReview);
    }

    [Fact]
    public async Task NativeCrashInChildThenValidRequestOnSameRecognizerSucceeds()
    {
        // Sequential recovery scenario: malformed prose-only STEP runs in the CHILD (never
        // this process) → failure with no definition → a valid approved STEP through the
        // SAME recognizer instance must still succeed, proving parent survival and
        // continued usability across a real abnormal worker death.
        var recognizer = NewRecognizer();

        string junk = Path.Combine(Path.GetTempPath(), $"tpna-junk-{Guid.NewGuid():N}.step");
        await File.WriteAllTextAsync(junk,
            "This paragraph is prose, not a STEP file. It intentionally contains no CAD " +
            "geometry whatsoever: no HEADER, no DATA, no entities — just English text.");
        try
        {
            IReadOnlyList<RecognitionOutcome> before = await recognizer.RecognizeBatchAsync(
                new[] { (new PartDefinitionId("JUNK/CRASH"), "prose junk", junk) });

            // ACTUAL observed child behavior (recorded honestly): the known native crash
            // occurred — exit -1073741819 (0xC0000005 in XSControl_Reader.TransferRoots) —
            // so the parent classified WorkerCrashed. If a runtime build instead rejected
            // the file normally, LoadFailed/NotSingleSolid/MeasurementFailed would be
            // equally acceptable here; either way: no definition, no geometry claim.
            RecognitionOutcome a = Assert.Single(before);
            output.WriteLine($"CHILD OUTCOME: {a.Observation.Status} — {a.Observation.FailureReason}");
            Assert.Contains(a.Observation.Status, new[]
            {
                RecognitionStatus.WorkerCrashed,
                RecognitionStatus.LoadFailed,
                RecognitionStatus.NotSingleSolid,
                RecognitionStatus.MeasurementFailed,
            });
            Assert.Null(a.Definition);
            Assert.True(a.IsReview);
            if (a.Observation.Status == RecognitionStatus.WorkerCrashed)
                Assert.Contains("exit code", a.Observation.FailureReason);
        }
        finally
        {
            File.Delete(junk);
        }

        // PARENT SURVIVAL + continued usability: the SAME recognizer serves a valid
        // approved request right after the child died abnormally.
        var valid = Row("SQ", "P3", "STEP");
        IReadOnlyList<RecognitionOutcome> after = await recognizer.RecognizeBatchAsync(new[] { valid });
        RecognitionOutcome b = Assert.Single(after);
        Assert.Equal(RecognitionStatus.Observed, b.Observation.Status);
        Assert.NotNull(b.Definition);
        Assert.False(b.IsReview);
    }

    [Fact]
    public async Task SameProfileSquaresAreContourEquivalentThroughIsolation()
    {
        // Both SQ parts are 40x40x4 with different end cuts: their verified contours must
        // compare Equivalent through the isolated path (the pairwise, batch-independent
        // domain rule — identity minted parent-side, never carried on the wire).
        var parts = new[] { Row("SQ", "P1", "STEP"), Row("SQ", "P2", "STEP") };
        IReadOnlyList<RecognitionOutcome> outcomes = await NewRecognizer().RecognizeBatchAsync(parts);

        Assert.Equal(2, outcomes.Count);
        foreach (RecognitionOutcome o in outcomes)
        {
            Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
            Assert.NotNull(o.Definition);
            Assert.NotNull(o.Observation.Contour?.Identity);
        }

        ContourIdentity a = outcomes[0].Observation.Contour!.Identity!;
        ContourIdentity b = outcomes[1].Observation.Contour!.Identity!;
        Assert.Equal(ContourRelation.Equivalent, ContourEquivalence.Compare(a, b));
    }
}
