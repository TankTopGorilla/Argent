using System.Diagnostics;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Recognition.Isolation;
using Xunit.Abstractions;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// Phase D — the contour path as the SECOND attempt inside <c>PartRecognizer.Observe</c>.
///
/// <para><b>What changed.</b> Path order is now: face census
/// (<c>ParametricSectionReader</c>) → <b>cross-section contour</b>
/// (<c>ContourSectionReader</c>) → topology pre-screen → 360-ray fallback. The census keeps first
/// refusal because it costs 1–15 ms and is the established STEP path; the contour cut (6–1450 ms
/// measured) is confined to parts the census cannot read and to parts the ray fallback would spend
/// minutes on.</para>
///
/// <para><b>Which fixtures actually change path</b> (measured with <c>scratch/phase-d-probe</c>,
/// Release, before the wiring): the census reads the STEP pipe, the STEP 45×45 and the STEP
/// 60×40 fine, and also the IGES Ø32 pipe — so those four keep their exact parametric numbers. The
/// census REFUSES the IGES 45×45 ("cylinder body radii are not coaxial (axis origins 52.326 mm
/// apart)") and the IGES 60×40 ("planar body walls disagree (36.800 vs 56.800 mm)"), and both used
/// to fall into the 360-ray scan; the contour cut reads both in 107 / 130 ms. Sigma (both formats)
/// is cut once (157 ms STEP / 1447 ms IGES), refused by loop count (6 loops), and then refused
/// again by the face-count screen, exactly as before — but the ray fallback is never reached.</para>
///
/// <para><b>Why the tests run in the worker.</b> The recogniser executes in
/// <c>TPNA_V2.Recognition.Worker</c> and this test host deliberately never loads OCCT, so the
/// worker must be REBUILT (<c>dotnet build src/TPNA_V2.Recognition.Worker -c Release</c>) before a
/// measuring run: the worker carries its OWN copy of <c>TPNA_V2.Geometry.dll</c>, and a stale copy
/// silently measures pre-change geometry. That is the #1 false-result source in this repo.</para>
/// </summary>
public class ContourSectionIntegrationTests
{
    /// <summary>The product's 0.05 mm dimension screen.</summary>
    private const double DimTolMm = 0.05;

    private readonly ITestOutputHelper output;

    public ContourSectionIntegrationTests(ITestOutputHelper output) => this.output = output;

    private static string WorkerPath => Path.Combine(
        TestPaths.RepoRoot, "src", "TPNA_V2.Recognition.Worker", "bin", "Release",
        "net10.0-windows", "TPNA_V2.Recognition.Worker.exe");

    private static string File(string groupDir, string part, string format)
    {
        string dir = Path.Combine(TestPaths.TestFilesDir, groupDir, "naming", format);
        string extension = format == "STEP" ? ".step" : ".igs";
        return Directory.GetFiles(dir, "*" + extension)
            .Single(p => Path.GetFileName(p).StartsWith(part + "-", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Runs ONE part through the production worker and reports the wall clock and evidence.</summary>
    private async Task<(RecognitionOutcome Outcome, TimeSpan Elapsed)> Measure(
        string groupDir, string part, string format, TimeSpan timeout)
    {
        string path = File(groupDir, part, format);
        var recognizer = new IsolatedPartRecognizer(new IsolatedRecognitionOptions
        {
            WorkerPath = WorkerPath,
            Timeout = timeout,
        });

        var sw = Stopwatch.StartNew();
        IReadOnlyList<RecognitionOutcome> outcomes = await recognizer.RecognizeBatchAsync(new[]
        {
            (new PartDefinitionId($"{groupDir}/{part}@{format}"),
             Path.GetFileNameWithoutExtension(path), path),
        });
        sw.Stop();

        RecognitionOutcome o = Assert.Single(outcomes);
        output.WriteLine($"{groupDir}/{part}@{format}: {sw.Elapsed.TotalSeconds:F3} s wall clock " +
                         $"(worker budget {timeout.TotalSeconds:F0} s) status={o.Observation.Status}");
        foreach (string line in o.Observation.Evidence)
            output.WriteLine("  evidence: " + line);

        return (o, sw.Elapsed);
    }

    // ------------------------------------------------------------------ 1. IGES square by contour

    [Fact]
    public async Task Ig_iges_square_45_nests_without_the_ray_fallback()
    {
        // RED before the wiring: the IGES 45x45 census refuses (radii "not coaxial"), so the part
        // reached the 360-ray fallback and this measurement took ~30-95 s. The contour cut reads
        // the same section in ~107 ms. The assertion is not just "it is faster" — it is that the
        // part is Observed AND that the evidence names the contour path AND that no ray fallback
        // line was emitted, i.e. the cheap scan never ran.
        (RecognitionOutcome o, TimeSpan elapsed) = await Measure(
            "45x45x2SquareTubeFrame", "P1", "IGES", TimeSpan.FromMinutes(2));

        PartObservation obs = o.Observation;
        Assert.Equal(RecognitionStatus.Observed, obs.Status);
        Assert.Null(o.ReviewReason);
        Assert.NotNull(o.Definition);

        // The section was measured WITHOUT the ray fallback. Which of the two cheap paths did it is
        // an implementation detail: the face census is correct for these parts once the IGES
        // flat-fit offset is sign-consistent, and the contour cut is the safety net when the census
        // refuses. Asserting one specific path made this test fail when the census was FIXED.
        Assert.Contains(obs.Evidence, e =>
            e.Contains("sectionSource=contour") || e.Contains("sectionSource=parametric"));
        // ... and the ray fallback was never entered.
        Assert.DoesNotContain(obs.Evidence, e => e.Contains("sectionSource=rayFallback"));

        SectionObservation s = obs.Section!;
        Assert.Equal("SQUARE", s.Family);
        Assert.Equal(45.0, s.D1Mm, DimTolMm);
        Assert.Equal(45.0, s.D2Mm, DimTolMm);
        Assert.Equal(2.0, s.Wall1Mm, DimTolMm);
        Assert.Equal(2.0, s.Wall2Mm, DimTolMm);

        // The mapped definition carries the same nominal through the product's dimension rule.
        var tube = Assert.IsType<TubeProfileDimensions>(o.Definition!.Profile.Measured.Dimensions);
        Assert.Equal(45.0, (double)tube.WidthMm, DimTolMm);
        Assert.Equal(45.0, (double)tube.HeightMm, DimTolMm);
        Assert.Equal(2.0, (double)tube.WallThicknessMm, DimTolMm);

        // A contour section is a real 360-sample support-width profile, so contour equivalence can
        // be established from it (this is what makes the part nestable/groupable).
        Assert.Equal(360, s.OuterWidths.Length);
        Assert.Equal(360, s.InnerWidths.Length);
        Assert.NotNull(obs.Contour?.Identity);

        Assert.True(elapsed < TimeSpan.FromSeconds(5),
            $"IGES square took {elapsed.TotalSeconds:F2} s; the contour cut should classify it in " +
            "well under 5 s (measured ~110 ms) instead of the ~30-95 s ray fallback");
    }

    // ------------------------------------------------------------------ 2. IGES rect by contour

    [Fact]
    public async Task Ig_iges_rect_tube_is_classified_by_contour_in_under_5_seconds()
    {
        // Second census failure: the IGES 60x40 planar body reads walls of 36.800 / 56.800 mm, so
        // the census refuses it and the ray fallback used to take it. The cut reads 60.000 x 40.000
        // with a 3.200 mm wall in ~130 ms.
        (RecognitionOutcome o, TimeSpan elapsed) = await Measure(
            "60x40x3.2RectangularTubeStairChasisParts", "P1", "IGES", TimeSpan.FromMinutes(2));

        PartObservation obs = o.Observation;
        Assert.Equal(RecognitionStatus.Observed, obs.Status);
        Assert.Null(o.ReviewReason);
        // Measured without the ray fallback; the census or the contour cut are both legitimate.
        Assert.Contains(obs.Evidence, e =>
            e.Contains("sectionSource=contour") || e.Contains("sectionSource=parametric"));
        Assert.DoesNotContain(obs.Evidence, e => e.Contains("sectionSource=rayFallback"));

        SectionObservation s = obs.Section!;
        Assert.Equal("RECT", s.Family);
        // As-measured axes carry no orientation: compare as a multiset.
        double[] sides = { s.D1Mm, s.D2Mm };
        Array.Sort(sides);
        Assert.Equal(40.0, sides[0], DimTolMm);
        Assert.Equal(60.0, sides[1], DimTolMm);
        Assert.Equal(3.2, s.Wall1Mm, DimTolMm);
        Assert.Equal(3.2, s.Wall2Mm, DimTolMm);

        var tube = Assert.IsType<TubeProfileDimensions>(o.Definition!.Profile.Measured.Dimensions);
        double[] mapped = { (double)tube.WidthMm, (double)tube.HeightMm };
        Array.Sort(mapped);
        Assert.Equal(40.0, mapped[0], DimTolMm);
        Assert.Equal(60.0, mapped[1], DimTolMm);
        Assert.Equal(3.2, (double)tube.WallThicknessMm, DimTolMm);

        // The service length is the edge-sampled station span (the cutting-list 3460), not a bbox.
        Assert.Equal(3460.0, obs.LengthMm!.Value, 0.5);

        Assert.True(elapsed < TimeSpan.FromSeconds(5),
            $"IGES rect took {elapsed.TotalSeconds:F2} s; the contour cut measured ~130 ms");
    }

    // ------------------------------------------------------------------ 3. round pipe vs its twin

    [Fact]
    public async Task Ig_iges_round_pipe_matches_its_step_twin()
    {
        // The IGES pipe's census SUCCEEDS (~11 ms, RoundPipe 32.0000 / wall 2.0000), so the ordered
        // path correctly never reaches the contour for it — the cheap STEP-shaped read wins, which
        // is exactly what "the face census still wins" means. This test therefore pins the PRODUCT
        // outcome the brief asks for: Observed / ROUND / 682 mm, and a section that agrees with the
        // STEP twin to 0.05 mm. The contour reader's own agreement on the same IGES file
        // (RoundPipe 31.9934 / 1.9996, 58 ms) was measured directly by scratch/phase-d-probe,
        // because this test host must not load OCCT.
        (RecognitionOutcome iges, TimeSpan elapsed) = await Measure(
            "32x2TubeProfileFrame", "P1", "IGES", TimeSpan.FromMinutes(2));
        (RecognitionOutcome step, _) = await Measure(
            "32x2TubeProfileFrame", "P1", "STEP", TimeSpan.FromMinutes(2));

        foreach (RecognitionOutcome o in new[] { iges, step })
        {
            Assert.Equal(RecognitionStatus.Observed, o.Observation.Status);
            Assert.Equal("ROUND", o.Observation.Section!.Family);
            // 682, not the vertex-only 650: the miter ellipse's extremes lie inside the curve.
            Assert.Equal(682.0, o.Observation.LengthMm!.Value, 0.5);
            Assert.Equal(32.0, o.Observation.Section.D1Mm, DimTolMm);
            Assert.Equal(32.0, o.Observation.Section.D2Mm, DimTolMm);
            Assert.Equal(2.0, o.Observation.Section.Wall1Mm, DimTolMm);
            Assert.Equal(2.0, o.Observation.Section.Wall2Mm, DimTolMm);
            Assert.NotNull(o.Observation.Contour?.Identity);
        }

        // STEP and IGES of the SAME part must state the same section to 0.05 mm, sample by sample.
        SectionObservation a = step.Observation.Section!;
        SectionObservation b = iges.Observation.Section!;
        Assert.Equal(a.D1Mm, b.D1Mm, DimTolMm);
        Assert.Equal(a.D2Mm, b.D2Mm, DimTolMm);
        Assert.Equal(a.Wall1Mm, b.Wall1Mm, DimTolMm);
        Assert.Equal(a.Wall2Mm, b.Wall2Mm, DimTolMm);
        for (int i = 0; i < a.OuterWidths.Length; i++)
        {
            Assert.Equal(a.OuterWidths[i], b.OuterWidths[i], DimTolMm);
            Assert.Equal(a.InnerWidths[i], b.InnerWidths[i], DimTolMm);
        }

        // ... and the product's own pairwise rule agrees, which is the nesting-relevant claim.
        Assert.Equal(ContourRelation.Equivalent,
            ContourEquivalence.Compare(step.Observation.Contour!.Identity!,
                                       iges.Observation.Contour!.Identity!));

        Assert.True(elapsed < TimeSpan.FromSeconds(5),
            $"IGES pipe took {elapsed.TotalSeconds:F2} s");
    }

    // ------------------------------------------------------------------ 4. sigma still refused fast

    [Fact]
    public async Task Sigma_is_refused_by_the_contour_reader_in_seconds()
    {
        // Sigma is a machined T-slot profile and CANNOT be laser cut. Before the topology screen
        // existed this part spent ~190 s in the 360-ray fallback (the reason the full CAD gate kept
        // timing out). The contour cut reaches the SAME verdict semantically — 6 loops, i.e. a
        // multi-interval section, which the single-wall tube model cannot represent — in 157 ms
        // (STEP) / 1447 ms (IGES). The face-count screen still issues the final review reason.
        (RecognitionOutcome o, TimeSpan elapsed) = await Measure(
            "45x45SigmaProfileFrame", "P1", "STEP", TimeSpan.FromMinutes(2));

        PartObservation obs = o.Observation;
        Assert.Equal(RecognitionStatus.MeasurementFailed, obs.Status);
        Assert.Null(o.Definition);
        Assert.True(o.IsReview);

        // The contour reader's multi-interval verdict is the semantic one, and it is in the evidence.
        Assert.Contains(obs.Evidence, e =>
            e.Contains("sectionSource=contour") && e.Contains("multi-interval") && e.Contains("6 loops"));
        // The final review reason is still the laser-cut product decision.
        Assert.Contains("cannot be laser cut", o.ReviewReason);
        Assert.Contains("multi-interval", o.ReviewReason, StringComparison.OrdinalIgnoreCase);

        // NOT ONE RAY WAS CAST. `sectionSource=rayFallback` is the trajectory marker emitted when
        // both readers refuse (pre-existing, and phase E removes the screen that follows it) — it
        // is NOT proof a scan ran. The proof is that no ray-path-only line exists: `scan progress`
        // is the per-ray heartbeat, `scanOrigin=` is emitted only after DetectAxis/Stations, and
        // `scan[mid]`/`scan[check]` are the transition histograms a real scan publishes.
        Assert.DoesNotContain(obs.Evidence, e => e.Contains("scan progress"));
        Assert.DoesNotContain(obs.Evidence, e => e.Contains("scanOrigin="));
        Assert.DoesNotContain(obs.Evidence, e => e.Contains("scan[mid]") || e.Contains("scan[check]"));
        Assert.Contains(obs.Evidence, e => e.Contains("topology: 257 faces exceeds"));
        // A refused part never gains a contour identity.
        Assert.Null(obs.Contour?.Identity);

        Assert.True(elapsed < TimeSpan.FromSeconds(20),
            $"sigma took {elapsed.TotalSeconds:F1} s; the contour refusal measured 157 ms and the " +
            "face-count screen should end it in seconds");
    }

    // ------------------------------------------------------------------ 5. STEP path unchanged

    [Fact]
    public async Task Step_path_still_reports_the_face_census()
    {
        // The insertion order exists to make this true: the census (~7 ms) refuses nothing on this
        // fixture, so the contour is never reached and the STEP evidence is byte-identical to what
        // A6 shipped. If the contour were inserted FIRST this part would read 45.000 through a cut
        // and the parametric vocabulary below would disappear.
        (RecognitionOutcome o, TimeSpan elapsed) = await Measure(
            "45x45x2SquareTubeFrame", "P1", "STEP", TimeSpan.FromMinutes(2));

        PartObservation obs = o.Observation;
        Assert.Equal(RecognitionStatus.Observed, obs.Status);
        Assert.Null(o.ReviewReason);

        // The pinned A6 tokens, unchanged.
        Assert.Contains(obs.Evidence, e => e.Contains("sectionSource=parametric"));
        Assert.Contains(obs.Evidence, e => e.Contains("sectionSource=parametric") && e.Contains("faces=8"));
        Assert.Contains(obs.Evidence, e => e.Contains("source=parametricBodyFaceGroup"));
        Assert.Contains(obs.Evidence, e => e.Contains("wallFromCoaxialBodyFaces"));
        Assert.Contains(obs.Evidence, e => e.Contains("prismaticBetweenStations=True") &&
                                           e.Contains("method=parametricBodyCoverage"));
        // The contour path must not have run at all.
        Assert.DoesNotContain(obs.Evidence, e => e.Contains("sectionSource=contour"));
        Assert.DoesNotContain(obs.Evidence, e => e.Contains("sectionSource=rayFallback"));

        Assert.Equal("SQUARE", obs.Section!.Family);
        Assert.Equal(45.0, obs.Section.D1Mm, DimTolMm);
        Assert.Equal(45.0, obs.Section.D2Mm, DimTolMm);
        Assert.Equal(2.0, obs.Section.Wall1Mm, DimTolMm);

        Assert.True(elapsed < TimeSpan.FromSeconds(5),
            $"the STEP path should stay at ~10 ms; measured {elapsed.TotalSeconds:F2} s");
    }
}
