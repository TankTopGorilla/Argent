using System.Diagnostics;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Recognition.Isolation;
using Xunit.Abstractions;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// A6 — parametric tube section reader. A coped R16 pipe (P3) spent 100 % of its worker
/// budget inside the 360-ray classifier scan and never completed; the same part is fully
/// described by its face topology (two coaxial cylinder radii + the group's axial extent),
/// which the probe measured in 0.27 ms. These tests run the PRODUCTION isolated worker:
/// the test host never loads OCCT. Expectations come from the fixture's own PartTable
/// (P1 682 / P2 482 / P3 790.6, profile 32x2) and the STEP-declared nominal sections.
/// </summary>
public class ParametricPipeTests
{
    private readonly ITestOutputHelper output;

    public ParametricPipeTests(ITestOutputHelper output) => this.output = output;

    private static string WorkerPath => Path.Combine(
        TestPaths.RepoRoot, "src", "TPNA_V2.Recognition.Worker", "bin", "Release",
        "net8.0-windows7.0", "TPNA_V2.Recognition.Worker.exe");

    private static string File(string group, string part)
    {
        string dir = Path.Combine(TestPaths.TestFilesDir, group, "naming", "STEP");
        return Directory.GetFiles(dir, "*.step")
            .Single(p => Path.GetFileName(p).StartsWith(part + "-", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Runs ONE part through the production worker and reports the wall-clock cost.</summary>
    private async Task<RecognitionOutcome> Measure(string group, string part, TimeSpan timeout)
    {
        string path = File(group, part);
        var recognizer = new IsolatedPartRecognizer(new IsolatedRecognitionOptions
        {
            WorkerPath = WorkerPath,
            Timeout = timeout,
        });

        var sw = Stopwatch.StartNew();
        IReadOnlyList<RecognitionOutcome> outcomes = await recognizer.RecognizeBatchAsync(new[]
        {
            (new PartDefinitionId($"{group}/{part}"), Path.GetFileNameWithoutExtension(path), path),
        });
        sw.Stop();

        output.WriteLine($"{part}: {sw.Elapsed.TotalSeconds:F3} s wall clock " +
                         $"(worker budget {timeout.TotalSeconds:F0} s) status={outcomes[0].Observation.Status}");
        foreach (string line in outcomes[0].Observation.Evidence)
            output.WriteLine("  evidence: " + line);

        return Assert.Single(outcomes);
    }

    [Fact]
    public async Task The_coped_pipe_is_measured_without_a_timeout()
    {
        // Baseline before A6: this part killed the whole batch with WorkerTimeout — the
        // 360-ray scan never finished. Budget is the brief's 60 s, deliberately far above
        // the measured parametric cost and far below what the old scanner needed.
        RecognitionOutcome o = await Measure("32x2TubeProfileFrame", "P3", TimeSpan.FromSeconds(60));
        var observation = o.Observation;

        Assert.Equal(RecognitionStatus.Observed, observation.Status);
        Assert.NotNull(o.Definition);
        Assert.Null(o.ReviewReason);

        // The parametric path must be the one that measured it (and must say so).
        Assert.Contains(observation.Evidence, e => e.Contains("sectionSource=parametric"));
        // Body group = the 4 faces coaxial with the body axis; the other 6 faces are the
        // cope patches' arcs, whose radii are never used for the wall.
        Assert.Contains(observation.Evidence, e => e.Contains("sectionSource=parametric") && e.Contains("faces=4"));
        Assert.Contains(observation.Evidence, e => e.Contains("largest AXIAL EXTENT group, not largest area"));
        // ... and no ray scan ran: the classifier cost evidence never appears.
        Assert.DoesNotContain(observation.Evidence, e => e.Contains("scan progress"));
        Assert.DoesNotContain(observation.Evidence, e => e.Contains("transitions"));

        Assert.Equal("ROUND", observation.Section!.Family);
        var pipe = Assert.IsType<PipeProfileDimensions>(o.Definition!.Profile.Measured.Dimensions);
        Assert.Equal(32.0, (double)pipe.OutsideDiameterMm, 0.1);
        Assert.Equal(2.0, (double)pipe.WallThicknessMm, 0.1);

        // Probe-measured edge-sampled axial extent of the coped body (faces span ±395.285).
        Assert.Equal(790.569, observation.LengthMm!.Value, 0.1);

        // Contour evidence must be a SUPPORT-WIDTH profile (r(θ)+r(θ+180°)) — the same
        // convention ClassifySection publishes — never the raw radii: OD 32 / ID 28.
        Assert.Equal(32.0, observation.Section.OuterWidths[0], 0.01);
        Assert.Equal(28.0, observation.Section.InnerWidths[0], 0.01);
        Assert.Equal(360, observation.Section.OuterWidths.Length);

        // Both cope ends are cut faces; they must now be classified, not pushed to review.
        Assert.IsNotType<ReviewRequiredEndCut>(o.Definition.LeftEnd);
        Assert.IsNotType<ReviewRequiredEndCut>(o.Definition.RightEnd);
        Assert.Null(o.ReviewReason);
    }

    [Fact]
    public async Task The_clean_pipe_keeps_its_682_mm_length()
    {
        RecognitionOutcome o = await Measure("32x2TubeProfileFrame", "P1", TimeSpan.FromSeconds(60));

        Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
        Assert.Equal("ROUND", o.Observation.Section!.Family);
        var pipe = Assert.IsType<PipeProfileDimensions>(o.Definition!.Profile.Measured.Dimensions);
        Assert.Equal(32.0, (double)pipe.OutsideDiameterMm, 0.1);
        Assert.Equal(2.0, (double)pipe.WallThicknessMm, 0.1);
        // 682, not the vertex-only 650: the miter ellipse's extremes lie inside the curve.
        Assert.Equal(682.0, o.Observation.LengthMm!.Value, 0.1);
        Assert.Contains(o.Observation.Evidence, e => e.Contains("vertexOnly=650.000") && e.Contains("edgeSampled=682.000"));
    }

    [Fact]
    public async Task The_square_tube_still_measures_40x40x4()
    {
        RecognitionOutcome o = await Measure("40x40x4SquareTubeWorkbenchChasisParts", "P1", TimeSpan.FromSeconds(120));

        Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
        Assert.Equal("SQUARE", o.Observation.Section!.Family);
        var tube = Assert.IsType<TubeProfileDimensions>(o.Definition!.Profile.Measured.Dimensions);
        Assert.Equal(40.0, (double)tube.WidthMm, 0.05);
        Assert.Equal(40.0, (double)tube.HeightMm, 0.05);
        Assert.Equal(4.0, (double)tube.WallThicknessMm, 0.05);

        // Support WIDTHS on the section axes: 40 outer / 32 inner (never the 20/16 radii),
        // including the corner-fillet arcs — the same profile the ray path publishes.
        Assert.Equal(40.0, o.Observation.Section!.OuterWidths.Min(), 0.01);
        Assert.Equal(32.0, o.Observation.Section!.InnerWidths.Min(), 0.01);
        Assert.True(o.Observation.Section!.OuterWidths.Max() > 40.0,
            "a rounded-corner square's diagonal support width must exceed the side width");
    }

    [Fact]
    public async Task The_rect_tube_still_measures_60x40x3_2()
    {
        RecognitionOutcome o = await Measure("60x40x3.2RectangularTubeStairChasisParts", "P1", TimeSpan.FromSeconds(120));

        Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
        Assert.Equal("RECT", o.Observation.Section!.Family);
        var tube = Assert.IsType<TubeProfileDimensions>(o.Definition!.Profile.Measured.Dimensions);
        // As-measured axes carry no orientation: compare as a multiset.
        double[] sides = { (double)tube.WidthMm, (double)tube.HeightMm };
        Array.Sort(sides);
        Assert.Equal(40.0, sides[0], 0.05);
        Assert.Equal(60.0, sides[1], 0.05);
        Assert.Equal(3.2, (double)tube.WallThicknessMm, 0.05);
    }

    [Fact]
    public async Task The_sigma_profile_is_still_rejected()
    {
        // Multi-interval (T-slot) section: no prismatic two-radius body exists, so the
        // parametric reader rejects it and the ray path's profile gate reports it. It must
        // never become an Observed definition. The fallback scan is the legacy cost, so
        // this one part keeps the existing 4-minute harness budget (not a product change).
        RecognitionOutcome o = await Measure("45x45SigmaProfileFrame", "P1", TimeSpan.FromMinutes(4));

        Assert.Equal(RecognitionStatus.MeasurementFailed, o.Observation.Status);
        Assert.Null(o.Definition);
        Assert.True(o.IsReview);
        Assert.Contains("not a closed single-interval", o.ReviewReason);
        Assert.Null(o.Observation.Contour?.Identity);
        // The parametric reader saw it first and said why.
        Assert.Contains(o.Observation.Evidence, e => e.Contains("parametric:"));
    }
}
