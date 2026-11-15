using System.Collections.Immutable;
using System.Diagnostics;
using OcctSharp;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// SOLID-BAR VERDICT — a part whose section is one CONVEX loop with no bore is a solid bar, and
/// recognition must end on that measured verdict instead of spending the 360-ray scan re-deriving
/// it.
///
/// <para><b>Why this file exists.</b> The contour reader names a solid bar in ~15 ms
/// (<c>ContourRefusal.NoBore</c>: one loop, no bore, outline CONVEX), but the caller treats
/// <c>NoBore</c> as "this reader could not settle it": it runs the 40 %/60 % re-cut recovery
/// (which exists for a DIFFERENT part — a pipe whose bore a laser cross-hole destroyed at
/// mid-span), finds no bore, and falls through to the 360-ray width scan. Measured at the
/// recogniser level on <c>Gap5Solids.SolidBar()</c>: <b>54 303 ms</b> for one part, ending in a
/// message about "multi-material-interval, open or slot/cavity sections (e.g. sigma/T-slot
/// profiles)" — a description of a sigma, not of a bar.</para>
///
/// <para><b>Why three stations and not one.</b> The open-section verdict (aec743a) needs the
/// single loop to be CONCAVE at mid-span AND both re-cuts, because a cross-hole pipe is concave
/// at mid-span too. This file's verdict is the mirror image and owes the same corroboration: a
/// bar cut once is not a verdict about the part. <c>Gap5Solids.KeywayBar()</c> is the real
/// geometry that proves it — a keyway that ends before mid-span reads
/// (NoBore, OpenSection, NoBore), and that part is NOT a plain bar.</para>
/// </summary>
[Collection(RealFixtureCollection.Name)]
public sealed class SolidBarVerdictTests : IDisposable
{
    private readonly ImportTestFiles files = new();

    public void Dispose() => files.Dispose();

    // ------------------------------------------------------------------ helpers

    /// <summary>Writes the synthetic solid as a STEP file the recogniser can read back.</summary>
    private string Step(string name, Shape solid)
    {
        string path = files.At(name + ".step");
        using (solid)
        {
            ShapeExchange.WriteStep(solid, path);
        }

        return path;
    }

    /// <summary>The production observation entry point, timed — what a machinist waits for.</summary>
    private static (PartObservation Observation, TimeSpan Elapsed) Observe(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        var sw = Stopwatch.StartNew();
        IReadOnlyList<PartObservation> observations = PartRecognizer.ObserveBatch(new[]
        {
            (new PartDefinitionId(stem), stem, path),
        });
        sw.Stop();

        return (Assert.Single(observations), sw.Elapsed);
    }

    /// <summary>One station's measured verdict, exactly as PartRecognizer reads it.</summary>
    private static (int Loops, ContourSectionReader.ContourRefusal Refusal, ParametricSection? Section) Cut(
        Shape shape, (double X, double Y, double Z) axis, double tMin, double span, double fraction)
    {
        bool read = ContourSectionReader.TryRead(
            shape, axis, tMin + fraction * span, out SectionContour? contour, out string? readWhy);
        Assert.True(read && contour is not null, $"the {fraction:P0} cut failed: {readWhy}");

        bool ok = ContourSectionReader.TryClassify(
            contour!, axis, bodyFaceCount: 0, axisExtentMm: span,
            out ParametricSection? section, out _, out ContourSectionReader.ContourRefusal refusal);

        return (contour!.Loops.Length, refusal, ok ? section : null);
    }

    /// <summary>The three stations PartRecognizer cuts, in the order it cuts them.</summary>
    private static ((int Loops, ContourSectionReader.ContourRefusal Refusal, ParametricSection? Section) Mid,
        (int Loops, ContourSectionReader.ContourRefusal Refusal, ParametricSection? Section) Low,
        (int Loops, ContourSectionReader.ContourRefusal Refusal, ParametricSection? Section) High)
        CutThreeStations(string path)
    {
        using ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out _);
        Assert.True(solid is not null, $"import failed: {failure}");

        Shape shape = solid!.Shape;
        var axis = SolidMeasurement.DetectAxis(shape, out _);
        var (tMin, tMax) = SolidMeasurement.Stations(shape, axis);
        double span = tMax - tMin;

        return (Cut(shape, axis, tMin, span, 0.5),
                Cut(shape, axis, tMin, span, 0.4),
                Cut(shape, axis, tMin, span, 0.6));
    }

    // ------------------------------------------------ 1. the phase: a bar ends in seconds

    [Fact]
    public void Solid_bar_terminates_on_its_measured_verdict()
    {
        // THE test. Before this phase the same call took 54 303 ms and returned a sigma message.
        // The ceiling is ~10x the measured scan, so it can only pass while the scan is genuinely
        // not being run: a message change alone cannot satisfy it.
        (PartObservation observation, TimeSpan elapsed) = Observe(Step("solidbar-verdict", Gap5Solids.SolidBar()));

        // Wall clock asserted FIRST: it is the statement this phase exists to make, and the one
        // assertion a wording change cannot accidentally satisfy.
        Assert.True(elapsed < TimeSpan.FromSeconds(5),
            $"the solid bar took {elapsed.TotalSeconds:F1} s ({elapsed.TotalMilliseconds:F0} ms); the " +
            "contour reader settles this part in ~15 ms and the 360-ray fallback measured 54 303 ms " +
            "to reach the same refusal");

        Assert.Equal(RecognitionStatus.MeasurementFailed, observation.Status);
        Assert.Null(observation.Section);

        string reason = observation.FailureReason!;
        // Names the PART, not a ray count and not a sigma.
        Assert.Contains("solid bar", reason, StringComparison.Ordinal);
        // States the measurement that proves it — three stations, so it is not one bad cut.
        Assert.Contains("no bore at 40 %, 50 % and 60 % of the length", reason, StringComparison.Ordinal);
        // Says why it cannot be used, and keeps the project's established closing clause.
        Assert.Contains("no inner wall to measure", reason, StringComparison.Ordinal);
        Assert.Contains("no verified profile is issued", reason, StringComparison.Ordinal);
        // The old text described a slot/cavity profile. A bar is neither.
        Assert.DoesNotContain("slot/cavity", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("rays fit the support-width model", reason, StringComparison.Ordinal);

        // The verdict came from a CUT, and no ray was cast: "scan progress" is the per-ray
        // heartbeat and scan[mid]/scanOrigin are emitted only by a real scan.
        Assert.Contains(observation.Evidence, e =>
            e.Contains("sectionSource=contour", StringComparison.Ordinal) &&
            e.Contains("verdict", StringComparison.Ordinal));
        Assert.Contains(observation.Evidence, e =>
            e.Contains("stations=40%/50%/60% solidBar=True", StringComparison.Ordinal));
        Assert.DoesNotContain(observation.Evidence, e => e.Contains("scan progress", StringComparison.Ordinal));
        Assert.DoesNotContain(observation.Evidence, e => e.Contains("scan[mid]", StringComparison.Ordinal));
        Assert.DoesNotContain(observation.Evidence, e => e.Contains("scanOrigin=", StringComparison.Ordinal));
    }

    // ------------------------------------------------ 2. the regression this phase must not cause

    [Fact]
    public void Cross_hole_pipe_is_still_classified_as_a_tube()
    {
        // A D32x2 pipe with a D12 hole through BOTH walls at mid-span loses its bore exactly where
        // the mid-span cut is taken, so it is boreless at 50 % — the same shape of fact the solid
        // bar presents. It must keep being CLASSIFIED, and it is protected twice: the recovery
        // classifies it before the solid-bar branch is reached, and its refusal token is
        // OpenSection (CONCAVE), never NoBore.
        (PartObservation observation, TimeSpan elapsed) = Observe(
            Step("solidbar-pipe32-hole12", Gap5Solids.SideHolePipe()));

        Assert.Equal(RecognitionStatus.Observed, observation.Status);
        Assert.NotNull(observation.Section);

        // It got there through the recovery, not by luck.
        Assert.Contains(observation.Evidence, e =>
            e.Contains("the mid-span cut found no bore", StringComparison.Ordinal));

        SectionObservation section = observation.Section!;
        Assert.Equal("ROUND", section.Family);
        Assert.Equal(31.973, section.D1Mm, 0.05);
        Assert.Equal(31.973, section.D2Mm, 0.05);
        Assert.Equal(1.998, section.Wall1Mm, 0.02);
        Assert.Equal(300.0, observation.LengthMm!.Value, 0.01);

        // No ray was cast here either — the recovery settled it.
        Assert.DoesNotContain(observation.Evidence, e => e.Contains("scan progress", StringComparison.Ordinal));
        Assert.True(elapsed < TimeSpan.FromSeconds(5),
            $"the cross-hole pipe took {elapsed.TotalSeconds:F1} s; the recovery settles it in ~0.1 s");
    }

    [Fact]
    public void Cross_hole_pipe_cannot_produce_the_solid_bar_token_triple()
    {
        // The sentence the brief says to PROVE rather than trust: "if the cross-hole pipe's
        // recovery ever fails, its stations read OpenSection/concave, not NoBore/convex, so it
        // still cannot be refused as a bar". Measured, with literals:
        //   mid-span : 1 loop, CONCAVE  -> OpenSection
        //   40 %/60 %: 2 loops (bore back) -> classified, no refusal at all
        // So the triple is (OpenSection, None, None) and the rule cannot fire even if the
        // recovery above it were deleted.
        var (mid, low, high) = CutThreeStations(Step("solidbar-triple-pipe32-hole12", Gap5Solids.SideHolePipe()));

        Assert.Equal(1, mid.Loops);
        Assert.Equal(ContourSectionReader.ContourRefusal.OpenSection, mid.Refusal);
        Assert.Null(mid.Section);

        Assert.Equal(2, low.Loops);
        Assert.Equal(ContourSectionReader.ContourRefusal.None, low.Refusal);
        Assert.NotNull(low.Section);

        Assert.Equal(2, high.Loops);
        Assert.Equal(ContourSectionReader.ContourRefusal.None, high.Refusal);
        Assert.NotNull(high.Section);

        // The bore is genuinely back at both re-cuts, and the two stations agree — the recovery's
        // own gate (0.1 mm) is satisfied by 0.0000 mm.
        Assert.Equal("RoundPipe", low.Section!.Family);
        Assert.Equal(31.9735, low.Section.D1Mm, 0.001);
        Assert.Equal(1.9983, low.Section.Wall1Mm, 0.001);
        Assert.Equal(low.Section.D1Mm, high.Section!.D1Mm, 0.0001);
        Assert.Equal(low.Section.Wall1Mm, high.Section.Wall1Mm, 0.0001);

        // ... and the rule under test says no.
        Assert.False(PartRecognizer.SolidBarVerdict(mid.Refusal, low.Refusal, high.Refusal),
            "a cross-hole pipe must never satisfy the solid-bar rule: its mid-span token is " +
            "OpenSection (concave) and its re-cuts classify a real bore");
    }

    // ------------------------------------------------------------ 3. the close calls, with literals

    [Fact]
    public void Solid_bar_verdict_needs_a_convex_boreless_outline_at_all_three_stations()
    {
        // The whole rule as a truth table, because every one of these 64 combinations is a shape
        // the reader can actually produce. Exactly ONE of them is a solid bar.
        ContourSectionReader.ContourRefusal[] tokens =
        {
            ContourSectionReader.ContourRefusal.NoBore,
            ContourSectionReader.ContourRefusal.OpenSection,
            ContourSectionReader.ContourRefusal.MultiInterval,
            ContourSectionReader.ContourRefusal.None,
        };

        var accepted = new List<(ContourSectionReader.ContourRefusal, ContourSectionReader.ContourRefusal,
            ContourSectionReader.ContourRefusal)>();
        foreach (ContourSectionReader.ContourRefusal mid in tokens)
        {
            foreach (ContourSectionReader.ContourRefusal low in tokens)
            {
                foreach (ContourSectionReader.ContourRefusal high in tokens)
                {
                    if (PartRecognizer.SolidBarVerdict(mid, low, high)) accepted.Add((mid, low, high));
                }
            }
        }

        var only = Assert.Single(accepted);
        Assert.Equal(ContourSectionReader.ContourRefusal.NoBore, only.Item1);
        Assert.Equal(ContourSectionReader.ContourRefusal.NoBore, only.Item2);
        Assert.Equal(ContourSectionReader.ContourRefusal.NoBore, only.Item3);

        // The named close calls, one at a time, so a failure says WHICH shape was misread.
        // A bar with a keyway that ends before mid-span: convex at 50 % and 60 %, open at 40 %.
        // It has a machined feature, so it is not "one boreless outline all the way along" and
        // must keep the established slow path rather than be refused on one station's word.
        Assert.False(PartRecognizer.SolidBarVerdict(
            ContourSectionReader.ContourRefusal.NoBore,
            ContourSectionReader.ContourRefusal.OpenSection,
            ContourSectionReader.ContourRefusal.NoBore),
            "a keyway that ends before mid-span reads (NoBore, OpenSection, NoBore) - a machined " +
            "feature, not a plain solid bar");

        Assert.False(PartRecognizer.SolidBarVerdict(
            ContourSectionReader.ContourRefusal.NoBore,
            ContourSectionReader.ContourRefusal.NoBore,
            ContourSectionReader.ContourRefusal.OpenSection),
            "(NoBore, NoBore, OpenSection) is the same shape mirrored: still not a plain bar");

        // A re-cut that produced NO classified section but also no NoBore token is a DOUBT, not a
        // verdict. Firing here would refuse any part whose re-cut happened to fail.
        Assert.False(PartRecognizer.SolidBarVerdict(
            ContourSectionReader.ContourRefusal.NoBore,
            ContourSectionReader.ContourRefusal.None,
            ContourSectionReader.ContourRefusal.NoBore),
            "a re-cut that classified a section is not a boreless station");

        // The open profile's own triple belongs to the aec743a rule, not to this one.
        Assert.False(PartRecognizer.SolidBarVerdict(
            ContourSectionReader.ContourRefusal.OpenSection,
            ContourSectionReader.ContourRefusal.OpenSection,
            ContourSectionReader.ContourRefusal.OpenSection));

        // Mid-span NoBore alone is a solid bar ONLY if nothing else was tested: this is the exact
        // blunderbuss the three-station rule exists to prevent.
        Assert.False(PartRecognizer.SolidBarVerdict(
            ContourSectionReader.ContourRefusal.NoBore,
            ContourSectionReader.ContourRefusal.NoBore,
            ContourSectionReader.ContourRefusal.MultiInterval));
    }

    [Fact]
    public void A_keyway_that_ends_before_mid_span_reads_the_mixed_triple_and_is_not_refused_as_a_bar()
    {
        // The truth table above is only meaningful if the combination it rejects is reachable on
        // REAL geometry. It is: a D32 solid bar with a 6 x 6 mm keyway over z = 0..90 of a 200 mm
        // part. Measured tokens, in the order the recogniser cuts:
        //   mid  (z=100) NoBore       - full round convex outline
        //   low  (z=80)  OpenSection  - circle with a notch: the keyway makes it CONCAVE
        //   high (z=120) NoBore       - full round again
        // This stops at the cut stage, so it costs milliseconds instead of a 54 s scan.
        var (mid, low, high) = CutThreeStations(Step("solidbar-keyway", Gap5Solids.KeywayBar()));

        Assert.Equal(1, mid.Loops);
        Assert.Equal(ContourSectionReader.ContourRefusal.NoBore, mid.Refusal);

        Assert.Equal(1, low.Loops);
        Assert.Equal(ContourSectionReader.ContourRefusal.OpenSection, low.Refusal);

        Assert.Equal(1, high.Loops);
        Assert.Equal(ContourSectionReader.ContourRefusal.NoBore, high.Refusal);

        Assert.False(PartRecognizer.SolidBarVerdict(mid.Refusal, low.Refusal, high.Refusal),
            "the keyway bar is (NoBore, OpenSection, NoBore): one station is not a verdict");
    }

    // --------------------------------------------------- 4. the plain bar, at the cut stage

    [Fact]
    public void A_plain_solid_bar_reads_a_convex_boreless_outline_at_all_three_stations()
    {
        // The positive premise of the rule, measured rather than assumed: the bar is NoBore at
        // 40 %, 50 % AND 60 %, and the recovery fails (no station produces a section). Those two
        // facts together are what put control on the branch this phase changes.
        var (mid, low, high) = CutThreeStations(Step("solidbar-triple", Gap5Solids.SolidBar()));

        Assert.Equal((1, ContourSectionReader.ContourRefusal.NoBore),
            (mid.Loops, mid.Refusal));
        Assert.Equal((1, ContourSectionReader.ContourRefusal.NoBore),
            (low.Loops, low.Refusal));
        Assert.Equal((1, ContourSectionReader.ContourRefusal.NoBore),
            (high.Loops, high.Refusal));

        // The recovery's gate fails: low.Section and high.Section are both null, so
        // PartRecognizer's `if (low.Section is not null && high.Section is not null)` is not
        // taken and control reaches the solid-bar branch below it.
        Assert.Null(mid.Section);
        Assert.Null(low.Section);
        Assert.Null(high.Section);

        Assert.True(PartRecognizer.SolidBarVerdict(mid.Refusal, low.Refusal, high.Refusal));
    }
}
