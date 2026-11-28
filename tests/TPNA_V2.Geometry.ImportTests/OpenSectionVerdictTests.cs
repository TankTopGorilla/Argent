using System.Collections.Immutable;
using System.Diagnostics;
using OcctSharp;
using TPNA_V2.Domain;
using TPNA_V2.Geometry;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// OPEN-SECTION VERDICT — a part whose section is a single CONCAVE loop is an open profile
/// (channel, angle), and recognition must end on that measured verdict instead of spending the
/// 360-ray scan re-deriving it.
///
/// <para><b>Why this file exists.</b> The contour reader already refuses an open section in ~116 ms
/// ("1 loop and no bore"), but it reported that refusal as <c>NoBore</c>, which the caller treats as
/// "this reader could not settle it" and answers by re-cutting at 40 %/60 % and then handing the part
/// to the 360-ray width scan. Measured on <c>TestFiles/U profile - 80x8/STEP/P1-C channel 80 X 8 x
/// 860.step</c>: the scan took 313 394 ms and reached the SAME refusal. A workshop cannot wait five
/// minutes to be told "not supported yet".</para>
///
/// <para><b>Why the verdict needs three stations, not one.</b> The obvious shortcut — "one concave
/// loop at mid-span is terminal" — is WRONG, and this file pins why: a D32x2 pipe with a D12
/// cross-hole through both walls has a CONCAVE single loop at mid-span (two lobes around the drilled
/// bore, measured 128 points / 62 reflex vertices). The 40 %/60 % re-cut exists for exactly that part,
/// so a mid-span convexity test alone would have deleted the recovery. The verdict therefore requires
/// the single loop to be concave at mid-span AND every re-cut station to also produce a single concave
/// loop: a cross-hole pipe vetoes itself (two convex loops at 40 %/60 %), a solid bar vetoes itself
/// (convex everywhere), an open profile corroborates at 3/3.</para>
///
/// <para><b>Why the convexity predicate needs an epsilon.</b> The loop is SAMPLED (64 points per
/// curved edge; a STEP straight edge is 2 points while the identical IGES edge is 64 COLLINEAR
/// points), so a bare cross-product sign test calls every rectangle concave. Worse, on the REAL
/// fixtures the reflex vertices are not the sharp notch corners at all — they are the tessellated
/// fillet arcs, each turning only 2.15E-03 mm (channel R8) / 3.72E-03 mm (angle R9) off its
/// neighbours' chord. A gate as loose as 1E-2 mm makes the real channel read CONVEX. The predicate
/// therefore thresholds a perpendicular DEPTH in mm, and the tests below pin both sides of that
/// window: collinear flats and sub-gate turns read convex, a real fillet chain reads concave.</para>
/// </summary>
[Collection(RealFixtureCollection.Name)]
public sealed class OpenSectionVerdictTests : IDisposable
{
    private readonly ImportTestFiles files = new();

    public void Dispose() => files.Dispose();

    // ------------------------------------------------------------------ ring builders

    /// <summary>
    /// A closed ring through the given corner points, with <paramref name="samplesPerEdge"/>
    /// COLLINEAR points along each straight edge — what a sampled cut actually delivers (IGES puts
    /// 64 points on a straight edge; STEP puts 2). Corners are kept exactly; the extra points lie on
    /// the line between them.
    /// </summary>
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

    /// <summary>A quarter arc of radius <paramref name="r"/> about <paramref name="centre"/>, as a
    /// cut tessellates it: <paramref name="samples"/> points, joints shared with the flats.</summary>
    private static void AppendArc(
        ImmutableArray<(double U, double V)>.Builder ring,
        (double U, double V) centre, double r, double fromRad, double toRad, int samples)
    {
        for (int i = 0; i <= samples; i++)
        {
            double t = (double)i / samples;
            double angle = fromRad + (toRad - fromRad) * t;
            ring.Add((centre.U + r * Math.Cos(angle), centre.V + r * Math.Sin(angle)));
        }
    }

    /// <summary>Regular polygon with <paramref name="sides"/> corners, sampled along each side.</summary>
    private static ImmutableArray<(double U, double V)> RegularPolygon(
        int sides, double circumradius, int samplesPerEdge)
    {
        var corners = new List<(double U, double V)>(sides);
        for (int i = 0; i < sides; i++)
        {
            double angle = i * 2 * Math.PI / sides;
            corners.Add((circumradius * Math.Cos(angle), circumradius * Math.Sin(angle)));
        }

        return Sampled(corners, samplesPerEdge);
    }

    /// <summary>A tessellated circle: convex at every vertex, no flat anywhere.</summary>
    private static ImmutableArray<(double U, double V)> TessellatedCircle(double radius, int samples)
    {
        var ring = ImmutableArray.CreateBuilder<(double U, double V)>(samples);
        for (int i = 0; i < samples; i++)
        {
            double angle = i * 2 * Math.PI / samples;
            ring.Add((radius * Math.Cos(angle), radius * Math.Sin(angle)));
        }

        return ring.ToImmutable();
    }

    /// <summary>
    /// A C-channel outline: 100 x 50 outside, 10 mm legs, notch opening to +U. Concave at the two
    /// notch corners. Sampled like a cut, so every flat carries collinear points.
    /// </summary>
    private static ImmutableArray<(double U, double V)> ChannelCorners() => ImmutableArray.Create(
        (0.0, 0.0), (100.0, 0.0), (100.0, 10.0), (10.0, 10.0),
        (10.0, 40.0), (100.0, 40.0), (100.0, 50.0), (0.0, 50.0));

    /// <summary>An L-angle outline: 110 x 110 with a 9 mm leg, concave at the inner corner.</summary>
    private static ImmutableArray<(double U, double V)> AngleCorners() => ImmutableArray.Create(
        (0.0, 0.0), (110.0, 0.0), (110.0, 9.0), (9.0, 9.0), (9.0, 110.0), (0.0, 110.0));

    /// <summary>
    /// The REAL channel's geometry, reduced: flats joined by the R8 fillet arcs the fixture carries
    /// at its notch and its outer corners, each arc tessellated the way <c>samplesPerCurve = 64</c>
    /// delivers it. On the real part every reflex vertex is one of THESE arc samples, 2.15E-03 mm
    /// deep — not the sharp corner. A gate loose enough to ignore that reads the real channel as a
    /// solid bar, and this loop is the case that proves it.
    /// </summary>
    private static ImmutableArray<(double U, double V)> FilletedChannel(int arcSamples)
    {
        const double w = 100, h = 50, leg = 10, r = 8;
        var ring = ImmutableArray.CreateBuilder<(double U, double V)>();

        // Bottom-left outer corner: flat 0..(w,0) then the +U bottom flat.
        ring.Add((0, 0));
        ring.Add((w - r, 0));
        AppendArc(ring, (w - r, r), r, -Math.PI / 2, 0, arcSamples);        // bottom-right outer
        ring.Add((w, h - r));
        AppendArc(ring, (w - r, h - r), r, 0, Math.PI / 2, arcSamples);      // top-right outer
        ring.Add((leg + r, h));
        AppendArc(ring, (leg + r, h - r), r, Math.PI / 2, Math.PI, arcSamples); // top notch corner
        ring.Add((leg, leg + r));
        AppendArc(ring, (leg + r, leg + r), r, Math.PI, 3 * Math.PI / 2, arcSamples); // bottom notch
        ring.Add((0, 0));

        return ring.ToImmutable();
    }

    private static ContourLoop Loop(ImmutableArray<(double U, double V)> points) =>
        new(points, IsOuter: true);

    /// <summary>
    /// A rectangle with a DENT of exactly <paramref name="depthMm"/> in the middle of one flat edge:
    /// a single vertex displaced toward the interior. That vertex is the only reflex one, and its
    /// depth off the chord joining its neighbours IS <paramref name="depthMm"/> — the controlled case
    /// that pins the gate exactly.
    /// </summary>
    private static ImmutableArray<(double U, double V)> RectangleWithADentOfDepth(
        double width, double height, double depthMm)
    {
        double halfWidth = width / 2, halfHeight = height / 2;
        return ImmutableArray.Create(
            (-halfWidth, -halfHeight),
            (0.0, -halfHeight + depthMm),        // the dent, pushed UP into the material
            (halfWidth, -halfHeight),
            (halfWidth, halfHeight),
            (-halfWidth, halfHeight));
    }

    // ================================================================== 1. the predicate

    [Fact]
    public void C_a_sampled_rectangle_is_convex_even_though_every_flat_carries_collinear_points()
    {
        // The epsilon test, and the one a naive sign test fails: 4 corners + 20 collinear samples
        // per flat = 80 points, 76 of which have a near-zero cross product.
        ImmutableArray<(double U, double V)> ring = Sampled(
            new[] { (-200.0, -100.0), (200.0, -100.0), (200.0, 100.0), (-200.0, 100.0) },
            samplesPerEdge: 20);
        Assert.Equal(80, ring.Length);

        Assert.True(SectionContourMath.IsConvex(Loop(ring)),
            "a rectangle sampled with 20 collinear points per flat is CONVEX; a bare cross-product " +
            "sign test would call it concave on every flat");
    }

    [Fact]
    public void C_a_sampled_regular_hexagon_is_convex()
    {
        ImmutableArray<(double U, double V)> ring = RegularPolygon(sides: 6, circumradius: 22.5,
                                                                  samplesPerEdge: 10);
        Assert.Equal(60, ring.Length);
        Assert.True(SectionContourMath.IsConvex(Loop(ring)));
    }

    [Fact]
    public void C_a_tessellated_circle_is_convex()
    {
        // No flat anywhere: every vertex turns the same way, and the turn is far above the gate.
        Assert.True(SectionContourMath.IsConvex(Loop(TessellatedCircle(radius: 16, samples: 256))));
    }

    [Fact]
    public void C_a_sampled_channel_outline_is_concave()
    {
        Assert.False(SectionContourMath.IsConvex(Loop(Sampled(ChannelCorners(), samplesPerEdge: 12))),
            "a C-channel turns back on itself at its notch: it is CONCAVE");
    }

    [Fact]
    public void C_a_sampled_angle_outline_is_concave()
    {
        Assert.False(SectionContourMath.IsConvex(Loop(Sampled(AngleCorners(), samplesPerEdge: 12))),
            "an L-angle is CONCAVE at its inner corner");
    }

    [Fact]
    public void C_a_turn_shallower_than_the_depth_gate_reads_as_convex_and_a_deeper_one_does_not()
    {
        // Pins the gate from both sides with the SAME shape, so the only variable is the dent depth.
        // 1E-5 mm is a tenth of the tolerance and far under the reader's own 0.0099 mm accuracy;
        // 1E-2 mm is 100x the gate — a visible turn that must be seen.
        const double belowGate = 1e-5, aboveGate = 1e-2;

        Assert.True(SectionContourMath.IsConvex(Loop(RectangleWithADentOfDepth(400, 200, belowGate))),
            $"{belowGate:E1} mm is under the {SectionContourMath.ConvexityDepthToleranceMm:E1} mm gate: " +
            "a turn that shallow is not measurable through this instrument and must not flip the verdict");
        Assert.False(SectionContourMath.IsConvex(Loop(RectangleWithADentOfDepth(400, 200, aboveGate))),
            $"{aboveGate:E1} mm is 100x the gate: that turn is real and must be seen");
    }

    [Fact]
    public void C_a_fillet_chain_tessellated_like_a_real_cut_is_concave()
    {
        // THE fixture case. On the real channel the reflex vertices are the R8 fillet samples,
        // 2.15E-03 mm deep; on the real angle they are the R9 fillet samples, 3.72E-03 mm deep.
        // A gate at 1E-2 mm would ignore them and report this loop as CONVEX, i.e. as a solid bar.
        // 32 samples per quarter arc reproduces that density: an R8 arc turns 8*(1-cos(1.406deg))
        // = 2.41E-03 mm per vertex, within 12 % of the measured 2.152E-03 mm on the real part.
        ImmutableArray<(double U, double V)> ring = FilletedChannel(arcSamples: 32);
        Assert.True(ring.Length > 100, $"the filleted channel should be densely sampled ({ring.Length})");

        Assert.False(SectionContourMath.IsConvex(Loop(ring)),
            "a filleted channel's notch arcs turn the outline back on itself: CONCAVE. A gate loose " +
            "enough to miss these 2.2E-03 mm turns reads the real C-channel as a solid bar");
    }

    // ---------------------------------------------------- 2. the refusal the reader names

    [Fact]
    public void C_tryclassify_names_a_single_concave_loop_an_open_section()
    {
        // The split that lets the caller tell an open profile from a solid bar. The reason must say
        // what the part IS: NoBore's "a solid bar is not a tube" is simply false for a channel.
        var loop = Loop(Sampled(ChannelCorners(), samplesPerEdge: 12));
        var contour = new SectionContour(ImmutableArray.Create(loop), "synthetic");

        bool ok = ContourSectionReader.TryClassify(
            contour, (0, 0, 1), bodyFaceCount: 0, axisExtentMm: 300,
            out ParametricSection? section, out string? reason,
            out ContourSectionReader.ContourRefusal refusal);

        Assert.False(ok);
        Assert.Null(section);
        Assert.Equal(ContourSectionReader.ContourRefusal.OpenSection, refusal);
        // ... says there is no bore (true, and the channel fixture's pin depends on it) ...
        Assert.Contains("no bore", reason, StringComparison.Ordinal);
        // ... says the outline is concave, i.e. open rather than solid ...
        Assert.Contains("CONCAVE", reason, StringComparison.Ordinal);
        Assert.Contains("open", reason, StringComparison.OrdinalIgnoreCase);
        // ... and never claims to be a solid bar.
        Assert.DoesNotContain("solid bar is not", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void C_tryclassify_still_names_a_single_convex_loop_a_no_bore_solid()
    {
        // The other half of the split, unchanged: a convex single loop is a solid bar and keeps the
        // exact reason text a machinist already reads. This is the constraint that forbids one
        // shared message for both cases.
        var loop = Loop(Sampled(
            new[] { (-16.0, -16.0), (16.0, -16.0), (16.0, 16.0), (-16.0, 16.0) }, samplesPerEdge: 8));
        var contour = new SectionContour(ImmutableArray.Create(loop), "synthetic");

        bool ok = ContourSectionReader.TryClassify(
            contour, (0, 0, 1), bodyFaceCount: 0, axisExtentMm: 200,
            out _, out string? reason, out ContourSectionReader.ContourRefusal refusal);

        Assert.False(ok);
        Assert.Equal(ContourSectionReader.ContourRefusal.NoBore, refusal);
        Assert.Contains("1 loop and no bore", reason, StringComparison.Ordinal);
        Assert.Contains("solid", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void C_tryclassify_refuses_a_degenerate_single_loop_by_name_instead_of_throwing()
    {
        // IsConvex needs a ring that bounds material; a collinear "loop" has no convexity to report.
        // TryClassify's contract is that a geometry verdict is a RETURN VALUE, never an exception
        // (a reader defect must degrade to the established path, not fail the part), so the
        // degenerate case is refused as Degenerate rather than escaping as ArgumentException.
        var flat = new SectionContour(
            ImmutableArray.Create(new ContourLoop(
                ImmutableArray.Create((0.0, 0.0), (10.0, 0.0), (20.0, 0.0), (30.0, 0.0)),
                IsOuter: true)),
            "synthetic");

        bool ok = ContourSectionReader.TryClassify(
            flat, (0, 0, 1), bodyFaceCount: 0, axisExtentMm: 100,
            out ParametricSection? section, out string? reason,
            out ContourSectionReader.ContourRefusal refusal);

        Assert.False(ok);
        Assert.Null(section);
        Assert.Equal(ContourSectionReader.ContourRefusal.Degenerate, refusal);
        Assert.StartsWith("contour:", reason, StringComparison.Ordinal);
    }

    // ================================================================== 3. the real parts

    /// <summary>The fixture path for a real part (committed, read-only).</summary>
    private static string Fixture(params string[] segments) =>
        Path.Combine(new[] { RealFixtureRoot() }.Concat(segments).ToArray());

    private static string RealFixtureRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TPNA_V2.sln"))) return Path.Combine(dir.FullName, "TestFiles");
            dir = dir.Parent;
        }

        throw new InvalidOperationException("TPNA_V2.sln not found above " + AppContext.BaseDirectory);
    }

    /// <summary>Runs ONE real file through the production observation entry point and times it.</summary>
    private static (PartObservation Observation, TimeSpan Elapsed, string[] Evidence) Observe(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        var sw = Stopwatch.StartNew();
        IReadOnlyList<PartObservation> observations = PartRecognizer.ObserveBatch(new[]
        {
            (new PartDefinitionId(stem), stem, path),
        });
        sw.Stop();

        PartObservation observation = Assert.Single(observations);
        return (observation, sw.Elapsed, observation.Evidence.ToArray());
    }

    [Fact]
    public void P1_C_channel_terminates_on_the_contour_verdict_in_seconds()
    {
        // BEFORE this phase the contour reader refused in 116 ms and the 360-ray scan then ran for
        // 313 394 ms to reach the same refusal. The ceiling is not "faster" as a slogan: it is ~60x
        // the measured scan, so it can only pass while the scan is genuinely not being run.
        string path = Fixture("U profile - 80x8", "STEP", "P1-C channel 80 X 8 x 860.step");
        (PartObservation observation, TimeSpan elapsed, string[] evidence) = Observe(path);

        // The wall clock is asserted FIRST, on purpose: it is the statement this phase exists to
        // make, and it is the one assertion that cannot be satisfied by a message change.
        Assert.True(elapsed < TimeSpan.FromSeconds(5),
            $"the C channel took {elapsed.TotalSeconds:F1} s; the contour reader settles this part in " +
            "~0.15 s and the 360-ray fallback measured 313.4 s to reach the same refusal");

        // Phase 3 turns the verdict into DATA: the channel is now Observed with its measurement attached,
        // which is what lets the domain read its numbers. Still no Section (that means a BORE), still no
        // ray cast — those are the aec743a guarantees this test exists for.
        Assert.Equal(RecognitionStatus.Observed, observation.Status);
        Assert.Null(observation.Section);

        OpenSectionObservation channelOpen = observation.OpenSection!;
        Assert.Equal("CHANNEL", channelOpen.Family);

        // The measured basis, so this cannot pass on a status change alone. The real C80x8 fixture is NOT
        // 8 mm flat: its flange is drafted 6.070 deg with a chamfered toe, so the web is 5.500 and the
        // flange value is the mid-depth one.
        Assert.Equal(80.000, channelOpen.HeightMm, 0.01);
        Assert.Equal(45.000, channelOpen.WidthMm, 0.01);
        Assert.Equal(5.500, channelOpen.WebThicknessMm!.Value, 0.01);
        Assert.Equal(6.070, channelOpen.TaperDeg, 0.05);
        Assert.True(observation.HasExactlyOneSectionKind);

        // A support-width profile is IMPOSSIBLE for this section, and that is a property of the shape
        // rather than a gap: the profile casts rays from the outline's AREA CENTROID, and a C-section's
        // centroid falls in the open mouth cavity — outside the steel — so no ray finds a boundary.
        // MEASURED on this fixture (not assumed): the centroid-ray helper throws
        // "found no boundary - the ring is not a simple closed polygon". The old code turned that throw
        // into a silent fall-through to the 360-ray scan (+313 s); the profile is now simply absent.
        // Every open profile therefore carries no support widths, and a consumer must not require them.
        Assert.Empty(channelOpen.OuterWidths);

        // No ray was cast: "scan progress" is the per-ray heartbeat and is emitted only by a real scan.
        Assert.DoesNotContain(evidence, e => e.Contains("scan progress", StringComparison.Ordinal));
        // ... and the measurement came from the contour cut, not from a face-count screen or the ray path.
        // NOTE: the open arm RETURNS before PartRecognizer writes its `sectionSource=` token, so that
        // token is legitimately absent here. The `openProfile=` line is the proof: only the contour
        // cut's own classifier can compose it.
        Assert.DoesNotContain(evidence, e =>
            e.Contains("sectionSource=rayFallback", StringComparison.Ordinal));
        Assert.Contains(evidence, e =>
            e.StartsWith("openProfile=Channel", StringComparison.Ordinal));
    }

    [Fact]
    public void P1_L_angle_terminates_as_a_MEASURED_open_profile_in_seconds()
    {
        // Same defect, same fix, different geometry: the angle measured 440 s before the contour verdict
        // landed. Phase 3 turns that verdict into DATA — the part is now Observed with a measurement
        // attached instead of being refused, which is what lets the domain see its numbers.
        string path = Fixture("L Profile", "STEP", "P1-L L110X110X9(1)[11].step");
        (PartObservation observation, TimeSpan elapsed, string[] evidence) = Observe(path);

        // Wall clock first, for the same reason as the C channel above.
        Assert.True(elapsed < TimeSpan.FromSeconds(5),
            $"the L angle took {elapsed.TotalSeconds:F1} s; the 360-ray fallback measured 440 s on this " +
            "part and the contour reader settles it in ~0.04 s");

        // CONTRACT CHANGED (Phase 3): was MeasurementFailed with a null section. An open profile is now
        // a MEASUREMENT, so the status is Observed and the numbers ride on the observation itself.
        Assert.Equal(RecognitionStatus.Observed, observation.Status);
        Assert.Null(observation.Section);

        OpenSectionObservation open = observation.OpenSection!;
        Assert.Equal("ANGLE", open.Family);
        Assert.Equal(110.000, open.HeightMm, 0.01);
        Assert.Equal(9.000, open.FlangeThicknessMm, 0.01);

        // An angle has NO web, and absence must never be spelled as a measured zero.
        Assert.Null(open.WebThicknessMm);
        Assert.True(observation.HasExactlyOneSectionKind);

        // The ray scan is what this phase exists to avoid, so its absence is the real assertion.
        Assert.DoesNotContain(evidence, e => e.Contains("scan progress", StringComparison.Ordinal));

        // The centroid-ray support profile is IMPOSSIBLE for this section (the area centroid sits in the
        // notch, outside the steel), so the profile is legitimately absent rather than fabricated.
        Assert.Empty(open.OuterWidths);
    }

    [Fact]
    public void P1_through_P4_HE100A_I_beams_recognize_and_group_into_one_section_with_empty_OuterWidths()
    {
        string[] filesInPoseOrder =
        {
            Fixture("I Profile", "STEP", "P1-Hea HE100A(1)[1].step"),
            Fixture("I Profile", "STEP", "P2-Hea HE100A(1)[2].step"),
            Fixture("I Profile", "STEP", "P3-Hea HE100A(1)[5].step"),
            Fixture("I Profile", "STEP", "P4-Hea HE100A(1)[7].step"),
        };

        var batch = filesInPoseOrder
            .Select(p => (new PartDefinitionId(Path.GetFileNameWithoutExtension(p)), Path.GetFileNameWithoutExtension(p), p))
            .ToArray();

        IReadOnlyList<RecognitionOutcome> outcomes = PartRecognizer.RecognizeBatch(batch);
        Assert.Equal(4, outcomes.Count);
        foreach (RecognitionOutcome outcome in outcomes)
        {
            Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
            Assert.Null(outcome.ReviewReason);
            Assert.NotNull(outcome.Definition);
            Assert.Equal(SectionShape.IBeam, outcome.Definition!.Profile.Measured.Shape);
            Assert.Empty(outcome.Observation.OpenSection!.OuterWidths);
            Assert.Equal("IBEAM", outcome.Observation.OpenSection.Family);
            Assert.Equal(96.000, outcome.Observation.OpenSection.HeightMm, 0.02);
            Assert.Equal(100.000, outcome.Observation.OpenSection.WidthMm, 0.02);
            Assert.Equal(5.000, outcome.Observation.OpenSection.WebThicknessMm!.Value, 0.02);
            Assert.Equal(8.000, outcome.Observation.OpenSection.FlangeThicknessMm, 0.02);
        }

        GroupingOutcome grouping = CrossSectionGrouper.Group(outcomes.Select(o => o.Definition!));
        Assert.Empty(grouping.Reviews);
        CrossSectionGroup single = Assert.Single(grouping.Groups);
        Assert.Equal(4, single.Definitions.Length);
        Assert.Equal(SectionShape.IBeam, single.Identity.Shape);
    }

    // ============================================== 4. the regression this phase must not break

    [Fact]
    public void Cross_hole_pipe_still_recovers_its_bore_from_the_40_and_60_percent_cuts()
    {
        // THE regression. A D32x2 pipe with a D12 hole through BOTH walls at mid-span loses its bore
        // exactly where the cut is taken: mid-span reads 1 loop, and that loop is CONCAVE (two lobes
        // around the drilled hole, 62 reflex vertices measured) — so the open-section verdict's
        // first half is TRUE for this part. Only the 40 %/60 % re-cut distinguishes it, and it must
        // keep winning: it measures clean 31.9735 mm / 1.9983 mm sections agreeing to 0.0000 mm.
        // The recovery had no committed test for this shape's *verdict*; this is it.
        using var solid = new SolidHolder(Gap5Solids.SideHolePipe());
        string path = files.At("opensection-pipe32-hole12.step");
        ShapeExchange.WriteStep(solid.Shape, path);

        RecognitionOutcome outcome = PartRecognizer.RecognizeBatch(new[]
        {
            (new PartDefinitionId("opensection-pipe32-hole12"), "opensection-pipe32-hole12", path),
        })[0];

        Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
        Assert.Null(outcome.ReviewReason);
        Assert.NotNull(outcome.Definition);

        var pipe = Assert.IsType<PipeProfileDimensions>(outcome.Definition!.Profile.Measured.Dimensions);
        Assert.Equal(SectionShape.RoundPipe, outcome.Definition.Profile.Measured.Shape);
        Assert.Equal(31.973, (double)pipe.OutsideDiameterMm, 0.05);
        Assert.Equal(1.998, (double)pipe.WallThicknessMm, 0.02);
        Assert.Equal(300.0, outcome.Definition.LengthMm!.Value, 0.01);

        // The proof it got there through the recovery and not by luck: the mid-span refusal is in
        // the evidence, and the accepted section came from the 40 % station.
        Assert.Contains(outcome.Observation.Evidence, e =>
            e.Contains("the mid-span cut found no bore", StringComparison.Ordinal));
        Assert.Contains(outcome.Observation.Evidence, e =>
            e.Contains("sectionSource=contour", StringComparison.Ordinal));
        Assert.DoesNotContain(outcome.Observation.Evidence, e =>
            e.Contains("scan progress", StringComparison.Ordinal));
    }

    /// <summary>Owns the synthetic solid's native handle so the STEP write cannot leak it.</summary>
    private sealed class SolidHolder : IDisposable
    {
        public SolidHolder(OcctSharp.Shape shape) => Shape = shape;

        public OcctSharp.Shape Shape { get; }

        public void Dispose() => Shape.Dispose();
    }
}
