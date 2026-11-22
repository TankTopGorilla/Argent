using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Recognition.Isolation;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// Correction-pass tests for the two algorithm defects found after the new-fixture
/// validation task. Expected values are INDEPENDENT of the measurement under test:
/// the PartTable cutting lists (saw 45/45 => miter 45°; P1 length 682) and the
/// STEP-declared corner radii. All recognition runs through the production isolated
/// worker; the test host never loads OCCT.
/// </summary>
public class CorrectionPassTests
{
    private static string WorkerPath => Path.Combine(
        TestPaths.RepoRoot, "src", "TPNA_V2.Recognition.Worker", "bin", "Release",
        "net10.0-windows", "TPNA_V2.Recognition.Worker.exe");

    private static IsolatedPartRecognizer Recognizer() =>
        new(new IsolatedRecognitionOptions { WorkerPath = WorkerPath, Timeout = TimeSpan.FromMinutes(3) });

    private static string PipeFile(string part, string format)
    {
        string ext = format == "STEP" ? "step" : "igs";
        return Directory.GetFiles(Path.Combine(TestPaths.TestFilesDir, "32x2TubeProfileFrame"),
                "*." + ext, SearchOption.AllDirectories)
            .Single(p => Path.GetFileName(p).StartsWith(part + "-", StringComparison.OrdinalIgnoreCase));
    }

    private static Task<RecognitionOutcome> One(string part, string format) =>
        Recognizer().RecognizeBatchAsync(new[]
        {
            (new PartDefinitionId($"PIPE/{part}@{format}"), $"{part}/{format}", PipeFile(part, format)),
        }).ContinueWith(t => t.Result[0]);

    // ------------------------------------------------------------------ item 3

    [Theory]
    [InlineData("P1", "STEP")]
    [InlineData("P1", "IGES")]
    [InlineData("P2", "STEP")]
    [InlineData("P2", "IGES")]
    public async Task PipeMiterEndsAreProvenPlanarAt45Degrees_BothFormats(string part, string format)
    {
        // Cutting list: P1 and P2 are saw 45/45 (miter). Before the fix the classifier
        // returned REVIEW_REQUIRED ("no cut face found") on both STEP files because the
        // trimmed end faces carry 8 COLLINEAR topological vertices, so every vertex-only
        // plane fit failed. The boundary-sampled PCA fit proves the 45° miter on both
        // formats; nothing is manufactured when the evidence is absent.
        RecognitionOutcome o = await One(part, format);

        Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
        Assert.Equal("ROUND", o.Observation.Section!.Family);
        Assert.IsType<SimpleEndCut>(o.Definition!.LeftEnd);
        Assert.IsType<SimpleEndCut>(o.Definition.RightEnd);
        Assert.Equal(45.0, ((SimpleEndCut)o.Definition.LeftEnd).NormalAngleDeg, 0.05);
        Assert.Equal(45.0, ((SimpleEndCut)o.Definition.RightEnd).NormalAngleDeg, 0.05);
    }

    // ------------------------------------------------------------------ item 2

    [Theory]
    [InlineData("STEP")]
    [InlineData("IGES")]
    public async Task PipeP1LengthMatchesTheManifestLength_BothFormats(string format)
    {
        // Manifest P1 = 682 mm. Before the fix the STEP export measured 650.000 mm
        // (vertex-only axial extrema: the miter ellipse's extremes lie in the curve
        // interior, and the STEP end faces carry only 8 collinear vertices), while the
        // IGES export of the SAME part measured 682.000. Edge-sampled extrema make both
        // formats agree with the manifest.
        RecognitionOutcome o = await One("P1", format);

        Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
        Assert.Equal(682.0, o.Observation.LengthMm!.Value, 0.5);
        Assert.Contains(o.Observation.Evidence, e => e.Contains("axialExtentEvidence"));
        Assert.Contains(o.Observation.Evidence, e => e.Contains("edgeSampled=682"));
    }

    [Fact]
    public async Task PipeStepAndIgesAgreeOnExtentAndEnds()
    {
        RecognitionOutcome step = await One("P1", "STEP");
        RecognitionOutcome iges = await One("P1", "IGES");

        Assert.Equal(step.Observation.LengthMm!.Value, iges.Observation.LengthMm!.Value, 0.5);
        Assert.Equal(((SimpleEndCut)step.Definition!.LeftEnd).NormalAngleDeg,
            ((SimpleEndCut)iges.Definition!.LeftEnd).NormalAngleDeg, 0.05);
        Assert.Equal(ContourRelation.Equivalent,
            ContourEquivalence.Compare(step.Observation.Contour!.Identity!, iges.Observation.Contour!.Identity!));
    }

    [Fact]
    public async Task PipeP2LengthStillMatchesTheManifestLength()
    {
        RecognitionOutcome o = await One("P2", "STEP");
        Assert.Equal(482.0, o.Observation.LengthMm!.Value, 0.5);
    }
}
