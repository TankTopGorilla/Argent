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
        "net10.0-windows", "TPNA_V2.Recognition.Worker.exe");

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
    public async Task The_45_miter_carries_its_true_plane_and_profile()
    {
        RecognitionOutcome o = await Measure("32x2TubeProfileFrame", "P1", TimeSpan.FromSeconds(60));
        PartObservation obs = o.Observation;
        Assert.Equal(RecognitionStatus.Observed, obs.Status);

        EndObservation left = obs.EndA!;   // end at the MINIMUM station
        EndObservation right = obs.EndB!;  // end at the MAXIMUM station

        // Both ends are ONE 45° plane, and that plane was solved into a profile.
        Assert.Equal("MITER", left.Kind);
        Assert.Equal("MITER", right.Kind);
        Assert.Equal("PLANAR", left.ProfileKind);
        Assert.Equal("PLANAR", right.ProfileKind);
        Assert.Equal(360, left.ProfileMm.Length);
        Assert.Equal(360, right.ProfileMm.Length);
        Assert.All(left.ProfileMm, v => Assert.True(double.IsFinite(v), "every left sample is a measured number"));
        Assert.All(right.ProfileMm, v => Assert.True(double.IsFinite(v), "every right sample is a measured number"));

        double span = obs.LengthMm!.Value;
        double minL = left.ProfileMm.Min(), maxL = left.ProfileMm.Max(), meanL = left.ProfileMm.Average();
        double minR = right.ProfileMm.Min(), maxR = right.ProfileMm.Max(), meanR = right.ProfileMm.Average();

        output.WriteLine($"span = {span:F4} mm");
        output.WriteLine($"LEFT  profile: min={minL:F4} max={maxL:F4} mean={meanL:F4} samples={left.ProfileMm.Length} " +
                         $"n=({left.PlaneNormalX:F6},{left.PlaneNormalY:F6},{left.PlaneNormalZ:F6}) " +
                         $"d={left.PlaneOffsetMm:F4} angle={left.NormalAngleDeg:F3}°");
        output.WriteLine($"RIGHT profile: min={minR:F4} max={maxR:F4} mean={meanR:F4} samples={right.ProfileMm.Length} " +
                         $"n=({right.PlaneNormalX:F6},{right.PlaneNormalY:F6},{right.PlaneNormalZ:F6}) " +
                         $"d={right.PlaneOffsetMm:F4} angle={right.NormalAngleDeg:F3}°");
        output.WriteLine($"extent (span + maxR - minL) = {span + maxR - minL:F4} mm");
        output.WriteLine($"mean length (span + meanR - meanL) = {span + meanR - meanL:F4} mm  (tube centreline, V/A = 650.0)");

        // 45° to the stock axis on both ends. A Ø32 tube (ρ = 16) mitered at 45° flares
        // ρ·tan45 = 16 mm per side, so about its OWN datum a left sample spans 0..+32 and a
        // right sample spans −32..0 (both may cross 0 — that is the point of the profile).
        Assert.Equal(45.0, left.NormalAngleDeg!.Value, 0.2);
        Assert.Equal(45.0, right.NormalAngleDeg!.Value, 0.2);
        Assert.Equal(0.0, minL, 0.2);
        Assert.Equal(32.0, maxL, 0.2);
        Assert.Equal(-32.0, minR, 0.2);
        Assert.Equal(0.0, maxR, 0.2);

        // The two cut planes are mirror images about the datum planes, so the profiles are
        // exact negatives SAMPLE BY SAMPLE — this is what "the faces mate at the datum plane"
        // means in Phase B, and it only holds if the profile used the section's own θ basis.
        for (int i = 0; i < 360; i++)
            Assert.Equal(-left.ProfileMm[i], right.ProfileMm[i], 0.05);

        // Independent oracle #1 — the tube's OWN centreline length. The volume of the step is
        // 122515.158 mm³ and the wall section π(16²−14²) = 188.496 mm², i.e. 650.0 mm of tube.
        // For a 45/45 pair the flares cancel in the mean, so span + meanR − meanL must be 650.
        Assert.Equal(650.0, span + meanR - meanL, 0.5);

        // Independent oracle #2 — the physical axial extent.
        //
        // The plan's 695.576 is the fixture's Bnd_Box Z extent, and that box is NOT this solid's
        // extent. Measured here (scratch/endprobe, 9624 edge samples on all 24 edges):
        //   - every TRIMMED face lies inside z = ±341.000  → extent 682.000
        //   - Bnd_Box reports z = ±347.788              → extent 695.576
        //   - the two 45° plane patches expose a UV rectangle u ∈ ±45.255, v ∈ ±16, i.e. an
        //     untrimmed patch box of 32 × 64 × 64 instead of the real 32 mm annulus ellipse;
        //     the box follows that rectangle and inflates Y and Z by 2 × 6.788 exactly
        //     (32.000 + 13.576 = 45.576, 682.000 + 13.576 = 695.576).
        //   - volume 122515.158 mm³ / wall section 188.4956 mm² = 649.963 mm mean length, and
        //     682 − 2·16 = 650: the 45° flare (±16 = ρ·tan45) lives INSIDE the station span.
        // So `span + maxR − minL` MUST reproduce 682.000 here. Reproducing 695.576 would mean
        // the profile had invented a 22.788 mm half-flare that no plane on this part has
        // (that would need ρ = 22.788 at 45°, or 55° at ρ = 16 — neither is the geometry).
        // This is the same rule the nesting contract states: a bbox is never a decision input.
        Assert.Equal(682.0, span + maxR - minL, 0.1);
        // The station span and the profile's extent are the SAME length: the flare lives
        // inside the measured span, so the profile adds no phantom material.
        Assert.Equal(span, span + maxR - minL, 0.1);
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
        // Sigma is a machined T-slot profile and CANNOT be laser cut, so it is not a supported
        // family. It must never become an Observed definition. The face-count topology screen
        // refuses it in about a second; before that screen existed this one part spent ~190 s in
        // the 360-ray fallback (the reason the full CAD gate kept timing out).
        var sw = System.Diagnostics.Stopwatch.StartNew();
        RecognitionOutcome o = await Measure("45x45SigmaProfileFrame", "P1", TimeSpan.FromMinutes(4));
        sw.Stop();

        Assert.Equal(RecognitionStatus.MeasurementFailed, o.Observation.Status);
        Assert.Null(o.Definition);
        Assert.True(o.IsReview);
        Assert.Contains("cannot be laser cut", o.ReviewReason);
        Assert.Null(o.Observation.Contour?.Identity);
        // The parametric reader saw it first and said why; the topology screen then refused it.
        Assert.Contains(o.Observation.Evidence, e => e.Contains("parametric:"));
        Assert.Contains(o.Observation.Evidence, e => e.Contains("topology:"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60),
            $"sigma took {sw.Elapsed.TotalSeconds:F1} s; the topology screen should refuse it in " +
            "seconds instead of running the 360-ray fallback");
    }
}
