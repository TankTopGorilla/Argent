using System.Runtime.CompilerServices;
using OcctSharp;
using Argent.Domain;
using Argent.Geometry.Export;
using Xunit.Abstractions;

namespace Argent.Geometry.ImportTests;

/// <summary>
/// In-process OCCT collision proof for NON-COMMON-CUT profile interlock ("tuck"):
/// <list type="bullet">
/// <item><c>P3-32x2-TubeProfile.step</c> (Ø32x2 double-saddle 45° frame brace): rolling the second
/// copy 90° sends its ears into the first copy's troughs. The two parts keep two separate cuts
/// (<c>CommonCutPartnerId == null</c>); their axial spans overlap by up to
/// <c>AllowedOverlapBeforeMm = -RequiredProfileAdvance ≈ 29.15 mm</c> (conservative relative to the
/// exact OCCT touching separation <c>d* ≈ -30.57 mm</c>).</item>
/// <item><c>P1-32x2-TubeProfile.step</c> + <c>P2-32x2-TubeProfile.step</c> (Ø32x2 45° miters):
/// rolled 90° apart they interlock non-complementary ends by <c>2R - √2·R ≈ 9.37 mm</c>; aligned
/// at roll 0° they form a shared 45° miter common cut at <c>d* ≈ -32 mm</c> with 0 mm³ interference
/// and exact kerf surface clearance.</item>
/// </list>
///
/// <para>Every claim is measured on the REAL fixture solids framed by
/// <see cref="PartExporter.LoadAndFrame"/> (the same rigid frame STEP export writes) and verified
/// with OCCT boolean common volume and exact OCCT <see cref="Shape.DistanceTo"/>.</para>
/// </summary>
[Collection(RealFixtureCollection.Name)]
public sealed class ProfileInterlockCollisionTests : IDisposable
{
    private const double OuterRadiusMm = 16.0;
    private const double GapMm = 3.0;
    private const double KerfMm = 1.0;

    /// <summary>2R - √2·R ≈ 9.3726 mm: exact interlock depth for Ø32 45° miters rolled 90° apart.</summary>
    private static readonly double Analytical90MiterTuckMm = 2 * OuterRadiusMm - Math.Sqrt(2) * OuterRadiusMm;

    /// <summary>Exact-zero interference threshold (mm³).</summary>
    private const double ZeroVolumeMm3 = 1e-6;

    private readonly ImportTestFiles files = new();
    private readonly ITestOutputHelper output;

    public ProfileInterlockCollisionTests(ITestOutputHelper output) => this.output = output;

    public void Dispose() => files.Dispose();

    // ------------------------------------------------------------------ OCCT proofs (real fixtures)

    [Fact]
    public void Interlock_P3_rolled_90_tucks_deeply_and_clears_with_gap_plus_kerf_while_roll_0_collides()
    {
        string p3 = FixturePath("P3-32x2-TubeProfile.step");

        // Domain recognition gives the exact conservative profile advance for P3 rolled 90°.
        var recognized = PartRecognizer.RecognizeBatch(new[] { (new PartDefinitionId("P3"), "P3", p3) });
        ImportedPartDefinition def = Assert.Single(recognized).Definition!;
        (_, _, _, EndProfile effRight0) = EndProfileMath.TransformEnds(
            def.LeftEnd, def.RightEnd, def.LeftProfile, def.RightProfile, false, 0);
        (_, _, EndProfile effLeft90, _) = EndProfileMath.TransformEnds(
            def.LeftEnd, def.RightEnd, def.LeftProfile, def.RightProfile, false, 90);
        double domainAdvance = EndProfileMath.RequiredProfileAdvance(effRight0, effLeft90);

        using Placed a = Placed.Frame(p3, rollDegrees: 0);
        using Placed b90 = Placed.Frame(p3, rollDegrees: 90);
        double length = a.LengthMm;

        // 1. Minimal non-colliding axial separation d* (B.start = A.end + d*) via OCCT boolean bisection.
        double dStar = MinimalSeparation(a, b90, length);
        output.WriteLine(FormattableString.Invariant(
            $"P3 L={length:F4} mm; domain RequiredProfileAdvance(0->90)={domainAdvance:F4} mm; OCCT d*={dStar:F4} mm"));

        // P3 is a 45° frame brace with asymmetric saddle copes (~29.15 mm shallow trough, ~48.33 mm deep trough).
        // Domain profile advance (~ -29.15 mm) MUST be conservatively >= exact OCCT d* (~ -30.57 mm).
        Assert.True(domainAdvance < -28.0, FormattableString.Invariant($"expected deep P3 saddle tuck, got domain adv {domainAdvance:F4} mm"));
        Assert.True(dStar <= domainAdvance + 0.05,
            FormattableString.Invariant($"OCCT touching separation {dStar:F4} mm must not be shallower than domain advance {domainAdvance:F4} mm"));
        Assert.True(Math.Abs(dStar - -30.57) <= 0.3,
            FormattableString.Invariant($"P3 roll 0/90 OCCT touching separation {dStar:F4} mm, expected -30.57 ± 0.3 mm"));

        // 2. Planned tucked station (domainAdvance + gap + kerf): EXACTLY 0 mm³ interference + real 3D clearance.
        double planned = domainAdvance + GapMm + KerfMm;
        double volume = CommonVolume(a, b90, length + planned);
        double distance = MinDistance(a, b90, length + planned);
        double axialClearance = planned - dStar;
        output.WriteLine(FormattableString.Invariant(
            $"P3 planned d={planned:F4} mm: common volume={volume:E3} mm³, min 3D distance={distance:F4} mm, axial clearance={axialClearance:F4} mm"));

        Assert.True(volume <= ZeroVolumeMm3, FormattableString.Invariant($"tucked P3 pair interferes: {volume:E6} mm³"));
        Assert.True(axialClearance >= GapMm + KerfMm - 0.1,
            FormattableString.Invariant($"axial clearance {axialClearance:F4} mm < gap+kerf {GapMm + KerfMm:F1} mm"));
        Assert.True(distance >= 0.5 * (GapMm + KerfMm),
            FormattableString.Invariant($"min 3D distance {distance:F4} mm is smaller than slanted-face clearance"));

        // 3. Also prove at -9.37 + 3 + 1 = -5.37 mm: roll 0/90 has 0 mm³ interference while roll 0/0 STILL collides.
        double shallowTuck = -Analytical90MiterTuckMm + GapMm + KerfMm;
        double shallowVol90 = CommonVolume(a, b90, length + shallowTuck);
        Assert.True(shallowVol90 <= ZeroVolumeMm3, FormattableString.Invariant($"roll 0/90 at shallow tuck interferes: {shallowVol90:E6} mm³"));

        // 4. Roll matters: roll 0/0 (ears onto ears, no tuck) collides heavily at BOTH stations.
        using Placed b0 = Placed.Frame(p3, rollDegrees: 0);
        double volumeNoRollPlanned = CommonVolume(a, b0, length + planned);
        double volumeNoRollShallow = CommonVolume(a, b0, length + shallowTuck);
        double dStarNoRoll = MinimalSeparation(a, b0, length);
        output.WriteLine(FormattableString.Invariant(
            $"P3 roll 0/0: d*={dStarNoRoll:F4} mm; vol(planned)={volumeNoRollPlanned:F2} mm³; vol(-5.37)={volumeNoRollShallow:F4} mm³"));

        Assert.True(volumeNoRollPlanned > 50.0 && double.IsFinite(volumeNoRollPlanned),
            FormattableString.Invariant($"roll 0/0 at planned tuck must collide heavily, got {volumeNoRollPlanned:E3} mm³"));
        Assert.True(volumeNoRollShallow > 0.1 && double.IsFinite(volumeNoRollShallow),
            FormattableString.Invariant($"roll 0/0 at -5.37 mm tuck must collide, got {volumeNoRollShallow:E3} mm³"));
        Assert.True(dStarNoRoll > -0.5, FormattableString.Invariant($"roll 0/0 must not tuck, got d*={dStarNoRoll:F4} mm"));

        // 5. Beyond d*: pushing 0.5 mm deeper than touching genuinely collides even with roll 90°.
        double tooDeep = CommonVolume(a, b90, length + dStar - 0.5);
        Assert.True(tooDeep > ZeroVolumeMm3, FormattableString.Invariant($"0.5 mm past d* must collide, got {tooDeep:E3} mm³"));
    }

    [Fact]
    public void Interlock_P1_P2_45deg_miters_tuck_by_2R_minus_root2R_at_roll_90_and_share_cut_with_zero_interference_at_roll_0()
    {
        string p1 = FixturePath("P1-32x2-TubeProfile.step");
        string p2 = FixturePath("P2-32x2-TubeProfile.step");
        using Placed a = Placed.Frame(p1, rollDegrees: 0);

        // 1. Non-common-cut interlock: P1(roll 0) -> P2(roll 90) tucks by 2R - √2·R = 9.3726 mm!
        using Placed b90 = Placed.Frame(p2, rollDegrees: 90);
        double dStar90 = MinimalSeparation(a, b90, a.LengthMm);
        output.WriteLine(FormattableString.Invariant(
            $"P1->P2 roll 0/90 minimal touching separation d*={dStar90:F4} mm (analytical 2R-√2R = -{Analytical90MiterTuckMm:F4} mm)"));
        Assert.True(
            Math.Abs(dStar90 - -Analytical90MiterTuckMm) <= 0.3,
            FormattableString.Invariant($"P1/P2 roll 0/90 tuck separation {dStar90:F4} mm, expected {-Analytical90MiterTuckMm:F4} ± 0.3 mm"));

        double tuckStation = -Analytical90MiterTuckMm + GapMm + KerfMm;
        double tuckVolume = CommonVolume(a, b90, a.LengthMm + tuckStation);
        double tuckDist = MinDistance(a, b90, a.LengthMm + tuckStation);
        // On 45° miter faces, an axial offset g produces a normal clearance of g / √2.
        double normalBound = (GapMm + KerfMm) / Math.Sqrt(2.0);
        output.WriteLine(FormattableString.Invariant(
            $"P1->P2 roll 0/90 at d={tuckStation:F4}: common volume={tuckVolume:E3} mm³, min 3D distance={tuckDist:F4} mm (bound {normalBound:F4} mm)"));
        Assert.True(tuckVolume <= ZeroVolumeMm3, FormattableString.Invariant($"P1/P2 roll 90 tuck interferes: {tuckVolume:E6} mm³"));
        Assert.True(tuckDist >= normalBound - 0.25,
            FormattableString.Invariant($"P1/P2 roll 90 min 3D distance {tuckDist:F4} mm < {normalBound:F4} mm"));

        // Roll matters: roll 0/180 (opposing 45° miters) at the SAME separation collides.
        using Placed b180 = Placed.Frame(p2, rollDegrees: 180);
        double vol180 = CommonVolume(a, b180, a.LengthMm + tuckStation);
        output.WriteLine(FormattableString.Invariant($"P1->P2 roll 0/180 at d={tuckStation:F4}: common volume={vol180:F4} mm³"));
        Assert.True(vol180 > 1.0 && double.IsFinite(vol180),
            FormattableString.Invariant($"P1/P2 roll 0/180 at tuck station should collide, got {vol180:E3} mm³"));

        // 2. Shared 45° miter common cut: P1(roll 0) -> P2(roll 0) mates at d* ≈ -2R = -32.0 mm.
        using Placed b0 = Placed.Frame(p2, rollDegrees: 0);
        double dStar0 = MinimalSeparation(a, b0, a.LengthMm);
        Assert.True(Math.Abs(dStar0 - -2 * OuterRadiusMm) <= 0.3,
            FormattableString.Invariant($"P1/P2 shared miter touching separation {dStar0:F4} mm, expected -32.0 ± 0.3 mm"));

        double commonCutStation = dStar0 + KerfMm / Math.Cos(Math.PI / 4);
        double commonCutVolume = CommonVolume(a, b0, a.LengthMm + commonCutStation);
        double commonCutDist = MinDistance(a, b0, a.LengthMm + commonCutStation);
        output.WriteLine(FormattableString.Invariant(
            $"P1/P2 shared miter common-cut station d={commonCutStation:F4}: common volume={commonCutVolume:E3} mm³, min 3D distance={commonCutDist:F4} mm"));
        Assert.True(commonCutVolume <= ZeroVolumeMm3, FormattableString.Invariant($"shared miter interferes: {commonCutVolume:E6} mm³"));
        Assert.True(commonCutDist >= KerfMm - 0.2,
            FormattableString.Invariant($"shared miter faces {commonCutDist:F4} mm apart, expected ≈ kerf {KerfMm} mm"));
    }

    [Fact]
    public void Interlock_PartExporter_writes_tucked_P3_pair_within_allowance_and_rejects_overlap_beyond_it()
    {
        string p3 = FixturePath("P3-32x2-TubeProfile.step");
        var recognized = PartRecognizer.RecognizeBatch(new[] { (new PartDefinitionId("P3"), "P3", p3) });
        ImportedPartDefinition def = Assert.Single(recognized).Definition!;
        (_, _, _, EndProfile effRight0) = EndProfileMath.TransformEnds(
            def.LeftEnd, def.RightEnd, def.LeftProfile, def.RightProfile, false, 0);
        (_, _, EndProfile effLeft90, _) = EndProfileMath.TransformEnds(
            def.LeftEnd, def.RightEnd, def.LeftProfile, def.RightProfile, false, 90);
        double allowed = -EndProfileMath.RequiredProfileAdvance(effRight0, effLeft90);
        Assert.True(allowed > 28.0);

        double length;
        using (Placed probe = Placed.Frame(p3, 0))
            length = probe.LengthMm;

        double secondStart = length - allowed + GapMm + KerfMm;
        double stockLength = 2 * length + 100;

        var tucked = new[]
        {
            new ExportPartInput("P3#1", p3, 0, length, IsReversed: false, AllowedOverlapBeforeMm: 0, RollDegrees: 0),
            new ExportPartInput("P3#2", p3, secondStart, length, IsReversed: false, AllowedOverlapBeforeMm: allowed, RollDegrees: 90,
                CommonCutPartnerId: null),
        };

        string stockStep = files.At("tucked_p3_stock_001.step");
        ExportStockOutcome written = PartExporter.WriteStock(1, "TUCK-P3", stockStep, tucked, stockLength);
        Assert.Null(written.FailureReason);
        Assert.Equal(ExportStockOutcome.Written, written.Status);
        Assert.Equal(2, written.SolidCount);
        // The measured spans genuinely overlap by ~25.15 mm, yet the exported solids never touch.
        Assert.True(written.BBoxXMax < 2 * length - (allowed - GapMm - KerfMm) + 0.05);

        using (Shape compound = ShapeExchange.ReadStep(stockStep))
        {
            Shape[] solids = compound.GetSubShapes(ShapeKind.Solid);
            try
            {
                Assert.Equal(2, solids.Length);
                using Shape common = solids[0].Common(solids[1]);
                double v = VolumeOf(common);
                double dist = solids[0].DistanceTo(solids[1]).Distance;
                output.WriteLine(FormattableString.Invariant(
                    $"exported tucked P3 STEP pair: overlap={allowed - GapMm - KerfMm:F2} mm, common volume={v:E3} mm³, min 3D distance={dist:F4} mm"));
                Assert.True(v <= ZeroVolumeMm3, FormattableString.Invariant($"exported tucked pair interferes: {v:E6} mm³"));
                Assert.True(dist >= 0.5 * (GapMm + KerfMm));
            }
            finally
            {
                foreach (Shape s in solids) s.Dispose();
            }
        }

        // Overlap BEYOND the allowance is refused by the measured-span station check (no file left behind).
        string badStep = files.At("over_tucked_p3_stock_001.step");
        var overTucked = new[]
        {
            tucked[0],
            tucked[1] with { StartMm = length - allowed - 0.5 },
        };
        ExportStockOutcome refused = PartExporter.WriteStock(1, "TUCK-P3-BAD", badStep, overTucked, stockLength);
        Assert.Equal(ExportStockOutcome.Failed, refused.Status);
        Assert.Contains("overlaps", refused.FailureReason, StringComparison.Ordinal);
        Assert.False(File.Exists(badStep));

        // The same tucked span WITHOUT an allowance (a plain abutment) is refused too.
        var noAllowance = new[] { tucked[0], tucked[1] with { AllowedOverlapBeforeMm = 0 } };
        ExportStockOutcome refusedNoAllowance = PartExporter.WriteStock(1, "TUCK-P3-NOALLOW", badStep, noAllowance, stockLength);
        Assert.Equal(ExportStockOutcome.Failed, refusedNoAllowance.Status);
        Assert.Contains("overlaps", refusedNoAllowance.FailureReason, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ ExportStationCheck (pure)

    [Fact]
    public void ExportStation_accepts_tuck_within_allowed_overlap()
    {
        const double length = 500;
        double tuck = Analytical90MiterTuckMm;
        var items = new[]
        {
            ("A", 0.0, length, 0.0),
            ("B", length - tuck + GapMm + KerfMm, length, tuck),
        };
        Assert.Empty(ExportStationCheck.Validate(items, 2000));

        // Flush tuck at exactly the allowance (zero clearance) is still inside the plan arithmetic.
        var flush = new[] { ("A", 0.0, length, 0.0), ("B", length - tuck, length, tuck) };
        Assert.Empty(ExportStationCheck.Validate(flush, 2000));

        // Within epsilon of the allowance.
        var eps = new[] { ("A", 0.0, length, 0.0), ("B", length - tuck - ExportStationCheck.EpsilonMm * 0.5, length, tuck) };
        Assert.Empty(ExportStationCheck.Validate(eps, 2000));
    }

    [Fact]
    public void ExportStation_rejects_overlap_beyond_allowed_tuck()
    {
        const double length = 500;
        double tuck = Analytical90MiterTuckMm;
        var items = new[] { ("A", 0.0, length, 0.0), ("B", length - tuck - 0.01, length, tuck) };
        string error = Assert.Single(ExportStationCheck.Validate(items, 2000));
        Assert.Contains("B overlaps A", error, StringComparison.Ordinal);

        // No allowance: a tucked span is an overlap.
        var none = new[] { ("A", 0.0, length, 0.0), ("B", length - tuck + 4, length, 0.0) };
        Assert.Contains("B overlaps A", Assert.Single(ExportStationCheck.Validate(none, 2000)), StringComparison.Ordinal);

        // The allowance belongs to the boundary BEFORE the item: granting it to A does not excuse B.
        var wrongSide = new[] { ("A", 0.0, length, tuck), ("B", length - tuck + 4, length, 0.0) };
        Assert.Single(ExportStationCheck.Validate(wrongSide, 2000));
    }

    [Fact]
    public void ExportStation_rejects_invalid_allowance_and_orders_by_start()
    {
        const double length = 500;
        var nan = new[] { ("A", 0.0, length, 0.0), ("B", length - 5, length, double.NaN) };
        string[] nanErrors = ExportStationCheck.Validate(nan, 2000);
        Assert.Contains(nanErrors, e => e.Contains("must be finite and non-negative", StringComparison.Ordinal));
        Assert.Contains(nanErrors, e => e.Contains("B overlaps A", StringComparison.Ordinal));

        var negative = new[] { ("A", 0.0, length, 0.0), ("B", length + 10, length, -3.0) };
        Assert.Contains(ExportStationCheck.Validate(negative, 2000), e => e.Contains("must be finite and non-negative", StringComparison.Ordinal));

        // Input order does not matter: the tuck is judged on the station-sorted neighbours.
        double tuck = Analytical90MiterTuckMm;
        var shuffled = new[]
        {
            ("C", 2 * (length - tuck + 4), length, tuck),
            ("A", 0.0, length, 0.0),
            ("B", length - tuck + 4, length, tuck),
        };
        Assert.Empty(ExportStationCheck.Validate(shuffled, 2000));

        // Bounds still apply to a tucked part.
        var pastStock = new[] { ("A", 0.0, length, 0.0), ("B", length - tuck + 4, length, tuck) };
        Assert.Contains(ExportStationCheck.Validate(pastStock, 990), e => e.Contains("beyond the", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>A real fixture framed by the exporter at start 0; translated per probe.</summary>
    private sealed class Placed : IDisposable
    {
        private readonly ExportPartOutcome outcome;

        private Placed(ExportPartOutcome outcome) => this.outcome = outcome;

        public Shape Shape => outcome.Shape!;

        public double LengthMm => outcome.MeasuredLengthMm;

        public static Placed Frame(string path, double rollDegrees, bool reversed = false)
        {
            double span;
            using (ExportPartOutcome probe = PartExporter.LoadAndFrame(new ExportPartInput("probe", path, 0, 0, reversed, 0, rollDegrees)))
                span = probe.MeasuredLengthMm;
            Assert.True(double.IsFinite(span) && span > 0, $"could not measure {path}");

            ExportPartOutcome framed = PartExporter.LoadAndFrame(new ExportPartInput("framed", path, 0, span, reversed, 0, rollDegrees));
            Assert.True(framed.Failure is null, framed.Failure);
            return new Placed(framed);
        }

        public void Dispose() => outcome.Dispose();
    }

    private static double CommonVolume(Placed a, Placed b, double bStartMm)
    {
        using Shape moved = b.Shape.Transformed(ShapeTransform.CreateTranslation(bStartMm, 0, 0));
        using Shape common = a.Shape.Common(moved);
        return VolumeOf(common);
    }

    private static double MinDistance(Placed a, Placed b, double bStartMm)
    {
        using Shape moved = b.Shape.Transformed(ShapeTransform.CreateTranslation(bStartMm, 0, 0));
        return a.Shape.DistanceTo(moved).Distance;
    }

    /// <summary>
    /// Smallest separation d (B.start = A.end + d) with zero common volume. Volume is monotone
    /// non-increasing in d (B only moves away), so bisection on the zero-volume predicate converges.
    /// </summary>
    private static double MinimalSeparation(Placed a, Placed b, double lengthA)
    {
        double lo = -2.5 * OuterRadiusMm; // collides
        double hi = 1.0;                  // clear
        Assert.True(CommonVolume(a, b, lengthA + hi) <= ZeroVolumeMm3, "parts collide even when fully separated");
        if (CommonVolume(a, b, lengthA + lo) <= ZeroVolumeMm3)
            return lo;

        while (hi - lo > 1e-3)
        {
            double mid = 0.5 * (lo + hi);
            if (CommonVolume(a, b, lengthA + mid) <= ZeroVolumeMm3) hi = mid;
            else lo = mid;
        }

        return hi;
    }

    /// <summary>
    /// Volume of a boolean result: exactly 0 when it holds no solid. A near-tangent sliver can exceed
    /// the exact integrator's budget; the adaptive integrator is tried next, and a solid that neither
    /// can integrate is reported as +∞ - an unmeasurable overlap is still an overlap, never a pass.
    /// </summary>
    private static double VolumeOf(Shape shape)
    {
        if (shape.GetSubShapes(ShapeKind.Solid).Length == 0)
            return 0;

        double mass;
        try
        {
            mass = shape.InspectProperties(InspectionPropertyKind.Volume).Mass;
        }
        catch (OcctException)
        {
            try
            {
                mass = shape.InspectAdaptiveProperties(InspectionPropertyKind.Volume, 1e-3).Properties.Mass;
            }
            catch (OcctException)
            {
                return double.PositiveInfinity;
            }
        }

        return double.IsFinite(mass) ? Math.Abs(mass) : double.PositiveInfinity;
    }

    private static string FixturePath(string name, [CallerFilePath] string sourceFile = "")
    {
        // The test assembly may be built under an isolated --artifacts-path outside the repo, so the
        // source file location is the fallback anchor for the repository root.
        foreach (string? start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(sourceFile) })
        {
            DirectoryInfo? dir = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Argent.sln")))
                {
                    string path = Path.Combine(dir.FullName, "TestFiles", "32x2TubeProfileFrame", "naming", "STEP", name);
                    Assert.True(File.Exists(path), $"fixture missing: {path}");
                    return path;
                }

                dir = dir.Parent;
            }
        }

        throw new InvalidOperationException("Could not locate Argent.sln above " + AppContext.BaseDirectory);
    }
}
