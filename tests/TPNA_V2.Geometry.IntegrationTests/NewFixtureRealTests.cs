using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Recognition.Isolation;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// Real-file tests for the owner's NEW fixtures (45x45x2 square, 45x45 sigma, 32x2 pipe)
/// through the production isolated worker. Expected values come from the independent
/// folder nominals and PartTable.csv cutting lists (see docs/TPNA_V2_Phase01_Fixture_Manifest_v2.csv)
/// — never from measured output. Recognition runs in the child worker; the parent/test
/// host never loads OCCT for these tests.
/// </summary>
public class NewFixtureRealTests
{
    private const double DimTolMm = 0.05;   // the product's 0.05 mm dimension rule

    private static string WorkerPath => Path.Combine(
        TestPaths.RepoRoot, "src", "TPNA_V2.Recognition.Worker", "bin", "Release",
        "net10.0-windows", "TPNA_V2.Recognition.Worker.exe");

    private static IsolatedPartRecognizer Recognizer() =>
        new(new IsolatedRecognitionOptions { WorkerPath = WorkerPath, Timeout = TimeSpan.FromMinutes(3) });

    private static string NewFile(string group, string part, string format)
    {
        string dir = group switch
        {
            "SQ45" => "45x45x2SquareTubeFrame",
            "SIG" => "45x45SigmaProfileFrame",
            "PIPE" => "32x2TubeProfileFrame",
            _ => throw new ArgumentOutOfRangeException(nameof(group)),
        };
        string ext = format == "STEP" ? ".step" : ".igs";
        string hits = Directory.GetFiles(Path.Combine(TestPaths.TestFilesDir, dir),
                "*" + ext, SearchOption.AllDirectories)
            .Single(p => Path.GetFileName(p).StartsWith(part + "-", StringComparison.OrdinalIgnoreCase));
        return hits;
    }

    private static (PartDefinitionId Id, string Name, string Path) Row(string group, string part, string format) =>
        (new PartDefinitionId($"{group}/{part}@{format}"), $"{group}/{part}/{format}", NewFile(group, part, format));

    private static Task<RecognitionOutcome> One((PartDefinitionId Id, string Name, string Path) row) =>
        Recognizer().RecognizeBatchAsync(new[] { row }).ContinueWith(t => t.Result[0]);

    // --------------------------------------------------------------- square 45x45x2

    [Fact]
    public async Task Square45DetectsFromGeometry_MatchesFolderNominal()
    {
        RecognitionOutcome o = await One(Row("SQ45", "P1", "STEP"));

        Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
        SectionObservation s = o.Observation.Section!;
        Assert.Equal("SQUARE", s.Family);
        Assert.Equal(45.0, s.D1Mm, DimTolMm);
        Assert.Equal(45.0, s.D2Mm, DimTolMm);
        Assert.Equal(2.0, s.Wall1Mm, DimTolMm);
        Assert.Equal(2.0, s.Wall2Mm, DimTolMm);
        // independent cutting-list expectation: P1 length 345, saw 45/45 => miter 45° both ends
        Assert.Equal(345.0, o.Observation.LengthMm!.Value, 0.1);
        Assert.IsType<SimpleEndCut>(o.Definition!.LeftEnd);
        Assert.Equal(45.0, ((SimpleEndCut)o.Definition.LeftEnd).NormalAngleDeg, DimTolMm);
        Assert.Equal(45.0, ((SimpleEndCut)o.Definition.RightEnd).NormalAngleDeg, DimTolMm);
    }

    [Fact]
    public async Task Square45PartsGroup_SameStockProfileAcrossDifferentLengths()
    {
        RecognitionOutcome p1 = await One(Row("SQ45", "P1", "STEP"));
        RecognitionOutcome p2 = await One(Row("SQ45", "P2", "STEP"));

        Assert.Equal(345.0, p1.Observation.LengthMm!.Value, 0.1);   // CSV P1
        Assert.Equal(495.0, p2.Observation.LengthMm!.Value, 0.1);   // CSV P2
        // Correction pass: the two files declare IDENTICAL corner radii (outer 4.0 /
        // inner 2.0, from their CYLINDRICAL_SURFACE entities) and identical flat sides
        // (45.000 / 41.000), so they are the same stock profile and must group. The
        // earlier 0.72 mm corner difference was a measurement artifact: the 360-ray
        // profile was taken about the COM line, which sits ~1–2 mm off the section centre
        // on mitered parts, and the corner-zone crossings are sensitive to that origin.
        // The profile is now measured about the section centre; both parts then agree to
        // < 0.0001 mm under the unchanged 0.1 mm working threshold.
        ContourRelation relation = ContourEquivalence.Compare(
            p1.Observation.Contour!.Identity!, p2.Observation.Contour!.Identity!);
        Assert.Equal(ContourRelation.Equivalent, relation);
    }

    [Fact]
    public async Task Square45StaysSeparateFromOldSquare40Job()
    {
        RecognitionOutcome sq45 = await One(Row("SQ45", "P1", "STEP"));
        string old40 = Directory.GetFiles(Path.Combine(TestPaths.TestFilesDir,
                "40x40x4SquareTubeWorkbenchChasisParts"), "*.step", SearchOption.AllDirectories)
            .Single(p => Path.GetFileName(p).StartsWith("P3-", StringComparison.OrdinalIgnoreCase));
        RecognitionOutcome sq40 = await One((new PartDefinitionId("SQ/P3@STEP"), "old", old40));

        ContourRelation relation = ContourEquivalence.Compare(
            sq45.Observation.Contour!.Identity!, sq40.Observation.Contour!.Identity!);
        Assert.Equal(ContourRelation.Different, relation);
        Assert.Equal(40.0, sq40.Observation.Section!.D1Mm, DimTolMm);   // old job unchanged
    }

    // ------------------------------------------------------------------ round pipe

    [Fact]
    public async Task RoundPipe32DetectsFromGeometry_MatchesFolderNominal()
    {
        RecognitionOutcome o = await One(Row("PIPE", "P1", "STEP"));

        Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
        SectionObservation s = o.Observation.Section!;
        Assert.Equal("ROUND", s.Family);
        Assert.Equal(32.0, s.D1Mm, DimTolMm);          // OD 32
        Assert.Equal(32.0, s.D2Mm, DimTolMm);
        Assert.Equal(2.0, s.Wall1Mm, DimTolMm);        // wall 2
        Assert.Equal(2.0, s.Wall2Mm, DimTolMm);
        // Cut list P1: 682 @ 45/45. Historical note: before the correction pass the measured
        // length evidence was 650.000 (= 682 − Ø32). CorrectionPassTests
        // .PipeP1LengthMatchesTheManifestLength_BothFormats now asserts 682 ± 0.5 mm.
        // P2 (CSV 482) matches exactly and is asserted separately.
    }

    [Fact]
    public async Task RoundPipeP2LengthMatchesTheManifestLength_AndPipesGroupRegardlessOfLength()
    {
        RecognitionOutcome p1 = await One(Row("PIPE", "P1", "STEP"));
        RecognitionOutcome p2 = await One(Row("PIPE", "P2", "STEP"));

        Assert.Equal(482.0, p2.Observation.LengthMm!.Value, 0.1);   // CSV P2 exact
        ContourRelation relation = ContourEquivalence.Compare(
            p1.Observation.Contour!.Identity!, p2.Observation.Contour!.Identity!);
        Assert.Equal(ContourRelation.Equivalent, relation);
    }

    [Fact]
    public async Task RoundPipeEndsAreProvenPlanarMiters_BothEnds()
    {
        // Supersedes the pre-fix expectation (ReviewRequiredEndCut): the end classifier now
        // proves the planar miter face from boundary-sampled evidence, so the pipe ends are
        // verified 45° miters — matching the cutting list (saw 45/45). See
        // CorrectionPassTests.PipeMiterEndsAreProvenPlanarAt45Degrees_BothFormats.
        RecognitionOutcome o = await One(Row("PIPE", "P1", "STEP"));
        Assert.IsType<SimpleEndCut>(o.Definition!.LeftEnd);
        Assert.IsType<SimpleEndCut>(o.Definition.RightEnd);
        Assert.Equal(45.0, ((SimpleEndCut)o.Definition.LeftEnd).NormalAngleDeg, 0.05);
        Assert.Equal(45.0, ((SimpleEndCut)o.Definition.RightEnd).NormalAngleDeg, 0.05);
    }

    // -------------------------------------------------------------- sigma 45x45-S

    [Fact]
    public async Task SigmaIsReviewRejected_NotSilentlyAcceptedAsTube()
    {
        // The forbidden baseline behavior was: Observed + RECT 15x15 "verified" tube.
        // Sigma is a machined T-slot profile; it CANNOT be laser cut, so it is not a supported
        // family at all. It must be refused by name, quickly, and never accepted as a tube.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        RecognitionOutcome o = await One(Row("SIG", "P2", "STEP"));
        sw.Stop();

        Assert.Equal(RecognitionStatus.MeasurementFailed, o.Observation.Status);
        Assert.Null(o.Definition);
        Assert.True(o.IsReview);
        Assert.Contains("cannot be laser cut", o.ReviewReason);
        // The topology pre-screen replaces the ~190 s ray fallback on this 257-face shape.
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(45),
            $"sigma rejection took {sw.Elapsed.TotalSeconds:F1} s; the face-count pre-screen " +
            "should refuse it in seconds, not run the 360-ray fallback");
    }

    [Fact]
    public async Task Square45VersusSigma_TopologyEvidenceDistinguishesThem()
    {
        // Both fixtures nominally measure 45x45 and they must NOT share a cross-section. The
        // square tube is read parametrically as a closed planar body; the sigma is refused at the
        // topology screen, so the two never become one group.
        RecognitionOutcome sq = await One(Row("SQ45", "P1", "STEP"));
        RecognitionOutcome sig = await One(Row("SIG", "P1", "STEP"));

        // Square: closed tube — a prismatic body of planes (and corner fillets), read
        // without a single classifier ray.
        Assert.Contains(sq.Observation.Evidence, e => e.Contains("sectionSource=parametric"));
        Assert.Equal("SQUARE", sq.Observation.Section!.Family);

        // Sigma: refused by the face-count topology screen, with the count in the evidence.
        Assert.Equal(RecognitionStatus.MeasurementFailed, sig.Observation.Status);
        Assert.Contains(sig.Observation.Evidence, e => e.Contains("topology:") && e.Contains("faces"));
        Assert.True(sig.ReviewReason!.Contains("faces"), sig.ReviewReason);
        // Sigma never gains a contour identity; square keeps its verified one.
        Assert.Null(sig.Observation.Contour?.Identity);
        Assert.NotNull(sq.Observation.Contour?.Identity);
    }

    [Fact]
    public async Task SigmaIgesBehavesIdenticallyToStep()
    {
        // IGES and STEP of the same sigma part must agree. Both are refused by the topology
        // screen now (the old 360-ray fallback needed minutes on the 1.8 MB IGES), so this is a
        // fast assertion about the OUTCOME, not a race with the clock.
        var recognizer = new IsolatedPartRecognizer(new IsolatedRecognitionOptions
        {
            WorkerPath = WorkerPath,
            Timeout = TimeSpan.FromMinutes(4),
        });
        RecognitionOutcome o = (await recognizer.RecognizeBatchAsync(new[] { Row("SIG", "P1", "IGES") }))[0];
        Assert.Equal(RecognitionStatus.MeasurementFailed, o.Observation.Status);
        Assert.Null(o.Definition);
        Assert.Contains("cannot be laser cut", o.ReviewReason);
    }

    // ------------------------------------------------------- cross-batch / formats

    [Fact]
    public async Task Pipe_SeparateCallsThenGroup_ReversedOrder_ThenAddedLater()
    {
        // Cross-batch mechanics for the family that genuinely groups (circles have no
        // corner-variance problem): compatible parts with different lengths must group.
        var recognizer = Recognizer();
        var p1 = Row("PIPE", "P1", "STEP");
        var p2 = Row("PIPE", "P2", "STEP");

        // separate recognition calls, then grouping
        RecognitionOutcome a = (await recognizer.RecognizeBatchAsync(new[] { p1 }))[0];
        RecognitionOutcome b = (await recognizer.RecognizeBatchAsync(new[] { p2 }))[0];
        Assert.Equal(ContourRelation.Equivalent,
            ContourEquivalence.Compare(a.Observation.Contour!.Identity!, b.Observation.Contour!.Identity!));

        // reversed order in one call
        var reversed = await recognizer.RecognizeBatchAsync(new[] { p2, p1 });
        Assert.Equal(2, reversed.Count);
        Assert.Equal(ContourRelation.Equivalent,
            ContourEquivalence.Compare(reversed[0].Observation.Contour!.Identity!, reversed[1].Observation.Contour!.Identity!));

        // part added later: re-group the full current set
        var full = await recognizer.RecognizeBatchAsync(new[] { p1, p2 });
        Assert.Equal(2, full.Count);
        Assert.Equal(ContourRelation.Equivalent,
            ContourEquivalence.Compare(full[0].Observation.Contour!.Identity!, full[1].Observation.Contour!.Identity!));
    }

    [Fact]
    public async Task Square45_StepAndIgesAlternatives_VerifiedUnderDistinctIds()
    {
        // Source alternatives carry DISTINCT request ids — they must not collide or be
        // counted as two parts of one request.
        var step = Row("SQ45", "P1", "STEP");
        var iges = Row("SQ45", "P1", "IGES");
        Assert.NotEqual(step.Id.Value, iges.Id.Value);

        var outcomes = await Recognizer().RecognizeBatchAsync(new[] { step, iges });
        Assert.Equal(2, outcomes.Count);
        foreach (RecognitionOutcome o in outcomes)
        {
            Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
            Assert.NotNull(o.Observation.Contour?.Identity);
        }
        Assert.Equal(ContourRelation.Equivalent,
            ContourEquivalence.Compare(outcomes[0].Observation.Contour!.Identity!,
                outcomes[1].Observation.Contour!.Identity!));
    }

    [Fact]
    public async Task Pipe_StepAndIgesAlternatives_VerifiedUnderDistinctIds()
    {
        var step = Row("PIPE", "P1", "STEP");
        var iges = Row("PIPE", "P1", "IGES");
        var outcomes = await Recognizer().RecognizeBatchAsync(new[] { step, iges });
        Assert.Equal(2, outcomes.Count);
        foreach (RecognitionOutcome o in outcomes)
        {
            Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
            Assert.Equal("ROUND", o.Observation.Section!.Family);
            Assert.NotNull(o.Observation.Contour?.Identity);
        }
        Assert.Equal(ContourRelation.Equivalent,
            ContourEquivalence.Compare(outcomes[0].Observation.Contour!.Identity!,
                outcomes[1].Observation.Contour!.Identity!));
    }
}
