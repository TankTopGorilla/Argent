using System.Collections.Immutable;
using System.Diagnostics;
using OcctSharp;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// PHASE 2 — a single CONCAVE loop is a supported OPEN PROFILE, and it is MEASURED, not just named.
///
/// <para><b>What this file replaces.</b> Before Phase 2 every open section was refused by name
/// (<c>aec743a</c>: fast, 1 s instead of 313 s) and a solid bar was refused fast (<c>606c509</c>:
/// 54 ms instead of 54 s). Both refusals stay. What changes is that a channel and an equal-leg angle
/// — the two profiles the program intends to nest — stop being refused and become measurements.</para>
///
/// <para><b>Why the numbers below are NOT the brief's.</b> The brief asserted the C80x8 channel is
/// "80 x 45, 8 thick, 35 clear". Measured on the real STEP (probe <c>scratch/p2-open-probe</c>,
/// <c>out/p2-ground.txt</c>): the web is <b>5.500</b> mm, the mouth is <b>76.354</b> mm clear, and the
/// flange is <b>drafted</b> — <b>1.823</b> mm at its toe and <b>8.823</b> mm at its root (a measured
/// 6.000 deg), with <b>7.789</b> mm at mid-length. "35" was <c>80 - 45</c>, the difference of two bbox
/// sides, which has no geometric meaning for this profile; "8" is the nominal flange size, which is
/// corroborated only at the root of the inner face. The tests below pin the MEASURED values.</para>
///
/// <para><b>Why a dimension cannot decide the web side.</b> The channel's bbox is 80 x 45, and
/// 80 - 45 = 35 is as consistent with an 80-wide web as with a 45-wide one. The classifier therefore
/// keys on which of the four sides of the outline's own minimum-area rectangle the outline actually
/// LIES ON: the mouth is a bare side, the web is the full side opposite it. That is a shape fact,
/// and it is invariant under u/v transposition and under rotation — both pinned below.</para>
/// </summary>
[Collection(RealFixtureCollection.Name)]
public sealed class OpenProfileRecognitionTests : IDisposable
{
    private readonly ImportTestFiles files = new();

    public void Dispose() => files.Dispose();

    // ------------------------------------------------------------------ fixture plumbing

    private static string RealFixtureRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TPNA_V2.sln")))
                return Path.Combine(dir.FullName, "TestFiles");
            dir = dir.Parent;
        }

        throw new InvalidOperationException("TPNA_V2.sln not found above " + AppContext.BaseDirectory);
    }

    private static string Fixture(params string[] segments) =>
        Path.Combine(new[] { RealFixtureRoot() }.Concat(segments).ToArray());

    /// <summary>The real C80x8 channel at mid-span, as the production reader delivers it.</summary>
    private static ContourLoop ChannelLoop(string file = "P1-C channel 80 X 8 x 860.step")
    {
        string path = Fixture("U profile - 80x8", "STEP", file);
        Assert.True(File.Exists(path), $"fixture missing: {path}");
        using ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out _);
        Assert.NotNull(solid);
        Shape shape = solid!.Shape;
        var axis = SolidMeasurement.DetectAxis(shape, out _);
        var (tMin, tMax) = SolidMeasurement.Stations(shape, axis);
        bool read = ContourSectionReader.TryRead(
            shape, axis, tMin + 0.5 * (tMax - tMin), out SectionContour? contour, out string? why);
        Assert.True(read, $"the channel's mid-span cut must read: {why}");
        ContourLoop only = Assert.Single(contour!.Loops);
        Assert.False(SectionContourMath.IsConvex(only), "the real channel outline is CONCAVE");
        return only;
    }

    /// <summary>The real L110x110x9 equal-leg angle at mid-span.</summary>
    private static ContourLoop AngleLoop()
    {
        string path = Fixture("L Profile", "STEP", "P1-L L110X110X9(1)[11].step");
        Assert.True(File.Exists(path), $"fixture missing: {path}");
        using ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out _);
        Assert.NotNull(solid);
        Shape shape = solid!.Shape;
        var axis = SolidMeasurement.DetectAxis(shape, out _);
        var (tMin, tMax) = SolidMeasurement.Stations(shape, axis);
        bool read = ContourSectionReader.TryRead(
            shape, axis, tMin + 0.5 * (tMax - tMin), out SectionContour? contour, out string? why);
        Assert.True(read, $"the angle's mid-span cut must read: {why}");
        ContourLoop only = Assert.Single(contour!.Loops);
        Assert.False(SectionContourMath.IsConvex(only), "the real angle outline is CONCAVE");
        return only;
    }

    private static OpenSectionMeasurement Classify(ContourLoop loop)
    {
        var contour = new SectionContour(ImmutableArray.Create(loop), "synthetic");
        bool ok = ContourSectionReader.TryClassifyOpen(contour, out OpenSectionMeasurement? open, out string? why);
        Assert.True(ok, $"expected a supported open profile, refused: {why}");
        Assert.NotNull(open);
        return open!;
    }

    private static string Refusal(ContourLoop loop)
    {
        var contour = new SectionContour(ImmutableArray.Create(loop), "synthetic");
        bool ok = ContourSectionReader.TryClassifyOpen(contour, out OpenSectionMeasurement? open, out string? why);
        Assert.False(ok, $"expected a refusal, measured {open}");
        Assert.Null(open);
        Assert.False(string.IsNullOrWhiteSpace(why), "a refusal must carry a reason");
        return why!;
    }

    private static ContourLoop Transformed(ContourLoop loop, Func<(double, double), (double, double)> map) =>
        new(loop.Points.Select(map).ToImmutableArray(), loop.IsOuter);

    // ring builders for the shapes that must be REFUSED -------------------------------------

    /// <summary>A closed ring through the given corners, sampled on every edge like a real cut
    /// (STEP puts 2 points on a straight edge, IGES 64 — both are exercised).</summary>
    private static ImmutableArray<(double U, double V)> Sampled(
        IReadOnlyList<(double U, double V)> corners, int samplesPerEdge)
    {
        var ring = ImmutableArray.CreateBuilder<(double U, double V)>();
        for (int i = 0; i < corners.Count; i++)
        {
            (double U, double V) a = corners[i];
            (double U, double V) b = corners[(i + 1) % corners.Count];
            for (int k = 0; k < samplesPerEdge; k++)
            {
                double t = (double)k / samplesPerEdge;
                ring.Add((a.U + (b.U - a.U) * t, a.V + (b.V - a.V) * t));
            }
        }

        return ring.ToImmutable();
    }

    private static ContourLoop Loop(ImmutableArray<(double U, double V)> points) => new(points, IsOuter: true);

    // ============================================================ 1-2. the real profiles

    [Fact]
    public void C_a_real_C80x8_channel_classifies_and_MEASURES_instead_of_refusing()
    {
        // The headline of this phase. The brief's "8 thick / 35 clear" does not exist in this geometry:
        // the web is 5.500 mm (B-rep faces at v = +22.5 and +17.0) and the mouth is clear over 76.354
        // mm (80 minus two 1.823 mm toes). The flange is DRAFTED 6.000 deg, so it has no one thickness.
        ContourLoop loop = ChannelLoop();
        var sw = Stopwatch.StartNew();
        OpenSectionMeasurement open = Classify(loop);
        sw.Stop();

        Assert.Equal(ContourSectionReader.FamilyChannel, open.Family);
        Assert.Equal(80.000, open.HeightMm, 0.01);
        Assert.Equal(45.000, open.WidthMm, 0.01);
        Assert.Equal(5.500, open.WebThicknessMm, 0.01);

        // The flange is DRAFTED, so a min/max over all stations measures the root fillet (14.4 mm) and
        // the toe chamfer (1.8 mm) - fillet geometry, not plate. The headline is the mid-depth value and
        // the measured draft states the range honestly instead of dressing a fillet sweep up as thickness.
        Assert.Equal(7.789, open.FlangeThicknessMm, 0.01);
        Assert.Equal(6.070, open.TaperDeg, 0.05);

        Assert.Equal(76.354, open.ClearSpanMm, 0.01);
        Assert.Equal(64.422, open.ClearSpanAtMidDepthMm, 0.01);

        // The web side is a SHAPE decision, and it says so in words a machinist can check.
        Assert.Contains("opposite the mouth", open.WebSide, StringComparison.Ordinal);

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2),
            $"classification took {sw.Elapsed.TotalSeconds:F2} s; it is pure arithmetic on a 260-point loop");
    }

    [Fact]
    public void C_a_real_L110x110x9_angle_classifies_with_its_measured_leg_thickness()
    {
        ContourLoop loop = AngleLoop();
        OpenSectionMeasurement open = Classify(loop);

        Assert.Equal(ContourSectionReader.FamilyAngle, open.Family);
        Assert.Equal(110.000, open.HeightMm, 0.01);
        Assert.Equal(110.000, open.WidthMm, 0.01);
        Assert.Equal(9.000, open.FlangeThicknessMm, 0.01);
        Assert.Equal(0.000, open.TaperDeg, 0.05);
        Assert.Equal(101.000, open.ClearSpanMm, 0.01);

        // An equal-leg angle has NO web. NaN, deliberately: a consumer must not read a 0 as "measured zero".
        Assert.True(double.IsNaN(open.WebThicknessMm),
            "an angle has no web; the web thickness must be NaN, never 0 and never a flange number");
    }

    // ====================================================== 3-5. the two traps, pinned

    [Fact]
    public void C_both_channel_fixtures_measure_the_same_profile_and_the_same_web_side()
    {
        // Same profile, different length (860 vs 890). A classifier that keyed on anything
        // length-dependent, or that guessed the web side from a bbox, would disagree here.
        OpenSectionMeasurement a = Classify(ChannelLoop("P1-C channel 80 X 8 x 860.step"));
        OpenSectionMeasurement b = Classify(ChannelLoop("P2-C channel 80 X 8 x 890.step"));

        Assert.Equal(a.Family, b.Family);
        Assert.Equal(a.HeightMm, b.HeightMm, 0.01);
        Assert.Equal(a.WidthMm, b.WidthMm, 0.01);
        Assert.Equal(a.WebThicknessMm, b.WebThicknessMm, 0.01);
        Assert.Equal(a.FlangeThicknessMm, b.FlangeThicknessMm, 0.01);
        Assert.Equal(a.TaperDeg, b.TaperDeg, 0.01);
        Assert.Equal(a.ClearSpanMm, b.ClearSpanMm, 0.01);
        Assert.Equal(a.ClearSpanAtMidDepthMm, b.ClearSpanAtMidDepthMm, 0.01);
    }

    [Fact]
    public void C_a_TRANSPOSED_channel_outline_is_the_SAME_profile_not_a_different_one()
    {
        // TRAP 1. The channel's bbox is 80 x 45, so "which side is the web" cannot be answered by a
        // dimension: 80 - 45 = 35 is equally consistent with an 80-wide web and a 45-wide one. The
        // classifier answers it from the outline's own side occupancy. Swapping u/v is the harder half
        // of the trap — it turns the 80 x 45 pose into 45 x 80 — and the answer must not change.
        OpenSectionMeasurement direct = Classify(ChannelLoop());
        OpenSectionMeasurement transposed = Classify(Transformed(ChannelLoop(), p => (p.Item2, p.Item1)));

        Assert.Equal(ContourSectionReader.FamilyChannel, transposed.Family);
        Assert.Equal(direct.HeightMm, transposed.HeightMm, 0.01);
        Assert.Equal(direct.WidthMm, transposed.WidthMm, 0.01);
        Assert.Equal(direct.WebThicknessMm, transposed.WebThicknessMm, 0.01);
        Assert.Equal(direct.FlangeThicknessMm, transposed.FlangeThicknessMm, 0.01);
        Assert.Equal(direct.ClearSpanMm, transposed.ClearSpanMm, 0.01);
    }

    [Fact]
    public void C_a_ROTATED_or_MIRRORED_angle_outline_is_the_SAME_profile()
    {
        // TRAP 2 + D2. The equal-leg angle is 4-fold symmetric in its outline: Phase 1 measured
        // rot90(L110x110x9) == mirror(L110x110x9). The GEOMETRY therefore cannot define handedness,
        // so the CLASSIFIER must not pretend it can — it reports the same family and the same measured
        // numbers for every rigid pose. (D2 still stands where handedness IS defined: the identity.
        // This test says only that classification is pose-invariant.)
        OpenSectionMeasurement baseline = Classify(AngleLoop());
        (string Name, Func<(double, double), (double, double)> Map)[] poses =
        {
            ("rot90", p => (-p.Item2, p.Item1)),
            ("rot180", p => (-p.Item1, -p.Item2)),
            ("rot270", p => (p.Item2, -p.Item1)),
            ("mirrorU", p => (-p.Item1, p.Item2)),
            ("mirrorV", p => (p.Item1, -p.Item2)),
        };

        foreach ((string name, var map) in poses)
        {
            OpenSectionMeasurement pose = Classify(Transformed(AngleLoop(), map));
            Assert.Equal(baseline.Family, pose.Family);
            Assert.Equal(baseline.HeightMm, pose.HeightMm, 0.01);
            Assert.Equal(baseline.WidthMm, pose.WidthMm, 0.01);
            Assert.Equal(baseline.FlangeThicknessMm, pose.FlangeThicknessMm, 0.01);
            Assert.Equal(baseline.ClearSpanMm, pose.ClearSpanMm, 0.01);
            Assert.Equal(baseline.Evidence, pose.Evidence);
        }
    }

    // ========================================= 6-7. unsupported concave shapes still refuse

    [Fact]
    public void C_a_SLOTTED_shape_with_three_full_sides_is_REFUSED_by_the_BARE_mouth_clause()
    {
        // The case the one-mouth screen CANNOT catch, and the reason the channel arm needs a bare-mouth
        // requirement rather than "the mouth side is not full".
        //
        // A 10 mm slot punched into a flange face: three full sides and exactly ONE reflex run, so it
        // walks past the mouth screen, and its mouth side is 0.2500 covered - "not full", so the old
        // predicate accepted it and issued a channel. Measured on the pre-fix classifier:
        //     Channel H=80.000 W=50.000 web=37.500 flange=40.000 clear=60.000 clearMid=0.000
        // The tell is the LAST number: clear between "legs" at mid-depth is 0, because there are no two
        // legs. A slot in a face is not an open mouth between two legs, and a nested Channel would have
        // been a fabricated profile.
        var slotted = Sampled(new[]
        {
            (0.0, 0.0), (80.0, 0.0), (80.0, 50.0), (60.0, 50.0), (20.0, 25.0), (0.0, 50.0),
        }, samplesPerEdge: 6);

        Assert.False(SectionContourMath.IsConvex(Loop(slotted)),
            "the slotted silhouette must be CONCAVE for this test to mean anything");

        string reason = Refusal(Loop(slotted));
        Assert.Contains("not a channel or angle", reason, StringComparison.Ordinal);

        // ... and the channel arm must not have claimed it on the way: this is the mutated-rule guard.
        Assert.DoesNotContain("reads as a channel", reason, StringComparison.Ordinal);

        // A deeper slot has a BARE mouth (0.0500) and is a legitimate, if unusual, channel: the clause
        // must not simply reject every slot. This pins the gate from the other side with the SAME shape
        // family, so the only variable is how much of the mouth the flange toes cover.
        var deep = Sampled(new[]
        {
            (0.0, 0.0), (80.0, 0.0), (80.0, 50.0), (76.0, 50.0), (20.0, 10.0), (0.0, 50.0),
        }, samplesPerEdge: 6);
        OpenSectionMeasurement opened = Classify(Loop(deep));
        Assert.Equal(ContourSectionReader.FamilyChannel, opened.Family);
    }

    [Fact]
    public void C_a_real_I_beam_HE100A_is_classified_as_IBeam_with_accurate_measured_dimensions()
    {
        // The real HE100A fixture from TestFiles/I Profile/STEP. Wide-flange profile (B=100 > H=96)
        // with two open mouths (16/96 = 0.1667 mouth occupancy) and R=12 root fillets.
        string path = Fixture("I Profile", "STEP", "P1-Hea HE100A(1)[1].step");
        Assert.True(File.Exists(path), $"fixture missing: {path}");
        using ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out _);
        Assert.NotNull(solid);
        Shape shape = solid!.Shape;
        var axis = SolidMeasurement.DetectAxis(shape, out _);
        var (tMin, tMax) = SolidMeasurement.Stations(shape, axis);
        Assert.True(ContourSectionReader.TryRead(
            shape, axis, tMin + 0.5 * (tMax - tMin), out SectionContour? contour, out string? why), why);
        ContourLoop only = Assert.Single(contour!.Loops);
        Assert.False(SectionContourMath.IsConvex(only));

        OpenSectionMeasurement m = Classify(only);
        Assert.Equal(ContourSectionReader.FamilyIBeam, m.Family);
        Assert.Equal(96.000, m.HeightMm, 0.02);
        Assert.Equal(100.000, m.WidthMm, 0.02);
        Assert.Equal(5.000, m.WebThicknessMm, 0.02);
        Assert.Equal(8.000, m.FlangeThicknessMm, 0.02);
        Assert.Equal(0.0, m.TaperDeg, 0.05);
        Assert.Equal(80.000, m.ClearSpanMm, 0.05);
    }

    [Fact]
    public void C_synthetic_IPE200_HEB100_and_tapered_IBeams_classify_accurately_across_poses()
    {
        // Narrow-flange IPE200 (H=200 > B=100, tw=5.6, tf=8.5)
        var ipe200 = Sampled(new[]
        {
            (-50.0, -100.0), (50.0, -100.0), (50.0, -91.5), (2.8, -91.5),
            (2.8, 91.5), (50.0, 91.5), (50.0, 100.0), (-50.0, 100.0),
            (-50.0, 91.5), (-2.8, 91.5), (-2.8, -91.5), (-50.0, -91.5),
        }, samplesPerEdge: 6);

        OpenSectionMeasurement ipe = Classify(Loop(ipe200));
        Assert.Equal(ContourSectionReader.FamilyIBeam, ipe.Family);
        Assert.Equal(200.0, ipe.HeightMm, 0.02);
        Assert.Equal(100.0, ipe.WidthMm, 0.02);
        Assert.Equal(5.6, ipe.WebThicknessMm, 0.02);
        Assert.Equal(8.5, ipe.FlangeThicknessMm, 0.02);
        Assert.Equal(0.0, ipe.TaperDeg, 0.05);
        Assert.Equal(183.0, ipe.ClearSpanMm, 0.05);

        // Pose invariance: rotate IPE200 by 37 degrees and verify identical measurements.
        double rad = 37.0 * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        var rotated = ImmutableArray.CreateRange(
            ipe200.Select(p => (p.U * cos - p.V * sin, p.U * sin + p.V * cos)));
        OpenSectionMeasurement ipeRot = Classify(Loop(rotated));
        Assert.Equal(ContourSectionReader.FamilyIBeam, ipeRot.Family);
        Assert.Equal(ipe.HeightMm, ipeRot.HeightMm, 0.02);
        Assert.Equal(ipe.WidthMm, ipeRot.WidthMm, 0.02);
        Assert.Equal(ipe.WebThicknessMm, ipeRot.WebThicknessMm, 0.02);
        Assert.Equal(ipe.FlangeThicknessMm, ipeRot.FlangeThicknessMm, 0.02);

        // Square-aspect HEB100 (H=100, B=100, tw=6, tf=10)
        var heb100 = Sampled(new[]
        {
            (-50.0, -50.0), (50.0, -50.0), (50.0, -40.0), (3.0, -40.0),
            (3.0, 40.0), (50.0, 40.0), (50.0, 50.0), (-50.0, 50.0),
            (-50.0, 40.0), (-3.0, 40.0), (-3.0, -40.0), (-50.0, -40.0),
        }, samplesPerEdge: 6);
        OpenSectionMeasurement heb = Classify(Loop(heb100));
        Assert.Equal(ContourSectionReader.FamilyIBeam, heb.Family);
        Assert.Equal(100.0, heb.HeightMm, 0.02);
        Assert.Equal(100.0, heb.WidthMm, 0.02);
        Assert.Equal(6.0, heb.WebThicknessMm, 0.02);
        Assert.Equal(10.0, heb.FlangeThicknessMm, 0.02);

        // Tapered-flange I-beam (INP-style: H=120, B=60, tw=5, flange tapers from 9 mm near web to 5 mm at toe -> ~8.13 deg)
        var tapered = Sampled(new[]
        {
            (-30.0, -60.0), (30.0, -60.0), (30.0, -55.0), (2.5, -51.0),
            (2.5, 51.0), (30.0, 55.0), (30.0, 60.0), (-30.0, 60.0),
            (-30.0, 55.0), (-2.5, 51.0), (-2.5, -51.0), (-30.0, -55.0),
        }, samplesPerEdge: 6);
        OpenSectionMeasurement inp = Classify(Loop(tapered));
        Assert.Equal(ContourSectionReader.FamilyIBeam, inp.Family);
        Assert.Equal(120.0, inp.HeightMm, 0.02);
        Assert.Equal(60.0, inp.WidthMm, 0.02);
        Assert.Equal(5.0, inp.WebThicknessMm, 0.02);
        Assert.True(inp.TaperDeg > 7.5 && inp.TaperDeg < 9.0, $"expected ~8.27 deg taper, got {inp.TaperDeg:F3}");

        // 4-mouth cross (+) is refused by mouth count with clear message.
        var cross = Sampled(new[]
        {
            (-10.0, -50.0), (10.0, -50.0), (10.0, -10.0), (50.0, -10.0),
            (50.0, 10.0), (10.0, 10.0), (10.0, 50.0), (-10.0, 50.0),
            (-10.0, 10.0), (-50.0, 10.0), (-50.0, -10.0), (-10.0, -10.0),
        }, samplesPerEdge: 4);
        string crossWhy = Refusal(Loop(cross));
        Assert.Contains("4 reflex", crossWhy, StringComparison.Ordinal);
        Assert.Contains("not a channel, angle or I-beam", crossWhy, StringComparison.Ordinal);
    }

    [Fact]
    public void C_unsupported_concave_silhouettes_are_REFUSED_rather_than_nestable()
    {
        // Each of these is ONE concave loop, and every one of them must stay refused. This is the
        // aec743a guard: a channel with a hole, a T, a Z and a keyed bar are not "several channels".
        //   1. T-profile — two mouths (a bare side opposite a bare side, plus a full side between).
        //   2. Z-profile — two mouths, opposite full sides: the same defect as a slot.
        //   3. Rectangle with a keyway — ONE mouth, but only 2 full sides and they are OPPOSITE,
        //      which is a slot seen edge-on, not a corner.
        //   4. Channel WITH a hole through it: 2 loops, which never reaches this code at all — asserted
        //      here as a loop-count refusal so the guard is visible in one place.
        var tProfile = Sampled(new[]
        {
            (0.0, 0.0), (80.0, 0.0), (80.0, 50.0), (50.0, 50.0), (50.0, 12.0),
            (30.0, 12.0), (30.0, 50.0), (0.0, 50.0),
        }, samplesPerEdge: 6);

        var zProfile = Sampled(new[]
        {
            (0.0, 0.0), (80.0, 0.0), (80.0, 10.0), (10.0, 10.0), (10.0, 40.0),
            (80.0, 40.0), (80.0, 50.0), (0.0, 50.0), (0.0, 40.0), (70.0, 40.0),
            (70.0, 10.0), (0.0, 10.0),
        }, samplesPerEdge: 6);

        var keyed = Sampled(new[]
        {
            (0.0, 0.0), (100.0, 0.0), (100.0, 50.0), (60.0, 50.0), (55.0, 45.0),
            (45.0, 45.0), (40.0, 50.0), (0.0, 50.0),
        }, samplesPerEdge: 6);

        foreach ((string name, var ring) in new[]
                 {
                     ("T-profile", tProfile), ("Z-profile", zProfile), ("keyed bar", keyed),
                 })
        {
            Assert.False(SectionContourMath.IsConvex(Loop(ring)),
                $"{name} must be CONCAVE for this test to mean anything");
            string reason = Refusal(Loop(ring));
            Assert.Contains("not a channel or angle", reason, StringComparison.Ordinal);
        }

        // A channel with a bore presents as TWO loops. TryClassifyOpen takes the same contour the reader
        // produced, so a 2-loop contour is refused by loop count before any geometry runs.
        var withHole = new SectionContour(ImmutableArray.Create(
            Loop(Sampled(new[]
            {
                (0.0, 0.0), (80.0, 0.0), (80.0, 10.0), (5.5, 10.0),
                (5.5, 40.0), (80.0, 40.0), (80.0, 50.0), (0.0, 50.0),
            }, samplesPerEdge: 6)),
            new ContourLoop(Sampled(new[]
            {
                (30.0, 20.0), (50.0, 20.0), (50.0, 30.0), (30.0, 30.0),
            }, samplesPerEdge: 6), IsOuter: false)), "synthetic");

        Assert.False(ContourSectionReader.TryClassifyOpen(
            withHole, out OpenSectionMeasurement? holed, out string? holedWhy));
        Assert.Null(holed);
        Assert.Contains("loop", holedWhy, StringComparison.Ordinal);
    }

    // ============================ 8-9. the refusals this phase must NOT regress (reused)

    // A solid bar keeps its 606c509 truth table: SolidBarVerdictTests (64 combinations) — not duplicated.
    // Sigma keeps its face-count refusal: ContourSectionIntegrationTests (5/5) — not duplicated.

    // ================================================== 10. a closed tube is untouched

    [Fact]
    public void C_a_CLOSED_tube_is_untouched_by_the_open_profile_path()
    {
        // The hard gate: the 80 x 45 open-world must not move a tube's numbers. This goes through the
        // whole production pipeline (ObserveBatch), so the tube's own refusal/measurement is what runs.
        string path = Fixture("40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP",
                               "P1-40x40x4 x 2.step");
        Assert.True(File.Exists(path), $"fixture missing: {path}");
        string stem = Path.GetFileNameWithoutExtension(path);
        PartObservation observation = Assert.Single(PartRecognizer.ObserveBatch(new[]
        {
            (new TPNA_V2.Domain.PartDefinitionId(stem), stem, path),
        }));

        Assert.Equal(RecognitionStatus.Observed, observation.Status);
        Assert.Null(observation.FailureReason);
        Assert.NotNull(observation.Section);
        Assert.Equal("SQUARE", observation.Section!.Family);
        Assert.Equal(40.000, observation.Section.D1Mm, 0.05);
        Assert.Equal(40.000, observation.Section.D2Mm, 0.05);
        Assert.Equal(4.000, observation.Section.Wall1Mm, 0.05);
        Assert.Equal(4.000, observation.Section.Wall2Mm, 0.05);

        // The open path must not have been consulted at all for a closed tube.
        Assert.DoesNotContain(observation.Evidence, e =>
            e.Contains("openProfile", StringComparison.Ordinal));
    }

    // ============================================================ 11. determinism

    [Fact]
    public void C_classification_of_the_same_loop_twice_is_identically_the_same_measurement()
    {
        ContourLoop loop = ChannelLoop();
        OpenSectionMeasurement a = Classify(loop);
        OpenSectionMeasurement b = Classify(loop);

        Assert.Equal(a.Family, b.Family);
        Assert.Equal(a.HeightMm, b.HeightMm);
        Assert.Equal(a.WidthMm, b.WidthMm);
        Assert.Equal(a.WebThicknessMm, b.WebThicknessMm);
        Assert.Equal(a.FlangeThicknessMm, b.FlangeThicknessMm);
        Assert.Equal(a.TaperDeg, b.TaperDeg);
        Assert.Equal(a.ClearSpanMm, b.ClearSpanMm);
        Assert.Equal(a.ClearSpanAtMidDepthMm, b.ClearSpanAtMidDepthMm);
        Assert.Equal(a.Evidence, b.Evidence);
    }

    // ========================= 12. THE WIRING: the reader -> recogniser path is live

    [Fact]
    public void C_the_recogniser_reports_the_MEASURED_channel_and_never_runs_the_360_ray_scan()
    {
        // The lesson this project learned the hard way: a pure function can be thoroughly tested while
        // the CALL TO IT is dead (a mutation that emptied a call site left 299 tests green). This test
        // asserts the recogniser's own verdict carries the measured numbers, so deleting the call site
        // fails HERE and not only in the unit tests above.
        string path = Fixture("U profile - 80x8", "STEP", "P1-C channel 80 X 8 x 860.step");
        string stem = Path.GetFileNameWithoutExtension(path);

        var sw = Stopwatch.StartNew();
        PartObservation observation = Assert.Single(PartRecognizer.ObserveBatch(new[]
        {
            (new TPNA_V2.Domain.PartDefinitionId(stem), stem, path),
        }));
        sw.Stop();

        // No ray was cast: "scan progress" is the per-ray heartbeat and is emitted only by a real scan.
        Assert.DoesNotContain(observation.Evidence, e => e.Contains("scan progress", StringComparison.Ordinal));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5),
            $"the channel took {sw.Elapsed.TotalSeconds:F1} s; the 360-ray scan measured 313.4 s on this part");

        System.Collections.Immutable.ImmutableArray<string> evidence = observation.Evidence;

        // Phase 3: the channel is now a MEASUREMENT (Observed) rather than a refusal, so the numbers ride
        // on the observation instead of in a failure reason. Same measured basis, asserted literally.
        Assert.Equal(TPNA_V2.Geometry.Mapping.RecognitionStatus.Observed, observation.Status);
        OpenSectionObservation open = observation.OpenSection!;
        Assert.Equal("CHANNEL", open.Family);
        Assert.Equal(80.000, open.HeightMm, 0.01);
        Assert.Equal(45.000, open.WidthMm, 0.01);
        Assert.Equal(5.500, open.WebThicknessMm!.Value, 0.01);

        // THE WIRING ITSELF. Everything above can be satisfied by ContourSectionReader.TryClassify's own
        // "open profile" refusal, which composes the same measured text - so mutating the PartRecognizer
        // CALL SITE (openMeasured = false) left this test GREEN, measured. That is the exact defect this
        // project already paid for once: a pure function thoroughly tested while the call to it is dead.
        // "openProfile=" is emitted ONLY by this call site, so no other path can produce it: without this
        // assertion, deleting the call to TryClassifyOpen leaves the whole suite green.
        Assert.Contains(evidence, e =>
            e.StartsWith("openProfile=Channel", StringComparison.Ordinal) &&
            e.Contains("measuredFrom=outlineOnly", StringComparison.Ordinal));
    }
}
