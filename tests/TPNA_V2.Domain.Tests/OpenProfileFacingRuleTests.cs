using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

/// <summary>
/// PHASE 4 — the ONE rule that turns a measured OPEN profile into a stock-frame orientation.
///
/// <para><b>Why this exists at all.</b> A closed tube is oriented by its THIN (minimum-support-width)
/// direction, and that scalar is meaningless for an open profile: its area centroid lies outside the
/// steel, so there is no support-width profile at all (measured on both real fixtures: 0 samples, not
/// 360). An open profile is oriented by its <b>facing</b> — where the mouth / the open corner points —
/// and the facing is a fact about the outline's own minimum-area frame, which the recognition reader
/// measures but (before this phase) threw away.</para>
///
/// <para><b>The rule is FIXED, not inferred per part (D1, locked 2026-11-14).</b> User's words:
/// <i>"Imagine it like real U and make the up face the bottom one."</i></para>
/// <list type="bullet">
/// <item><b>UNP / channel:</b> the OPEN FACE POINTS DOWN, the web is UP.</item>
/// <item><b>ANGLE:</b> one leg lies flat (its outer face is the bottom face) and the open corner
/// faces UP. For the equal-leg fixture in this repo (110 x 110) the two legs are identical, so
/// "long leg horizontal" selects neither of them; laying the leg that runs along the outline's LONG
/// axis flat is the same rule, and it IS the long leg on an unequal-leg angle (where the long axis is
/// the long leg's length).</item>
/// </list>
///
/// <para><b>Every number below is measured, not copied from a brief.</b> The occupancy and the world
/// direction literals come from <c>out/p4/probe1.txt</c> (probe <c>scratch/p4-probe/</c>), taken on the
/// real STEP fixtures at mid-span. The frame rotation (<c>longAxis</c>) differs by POSE — it is
/// 0 deg on all four channels but 0 / 90 / -90 / 90 on the four angles — which is why the rule must
/// consume it instead of assuming it.</para>
/// </summary>
public class OpenProfileFacingRuleTests
{
    private const double DirectionTolerance = 1e-9;
    private const double DotTolerance = 1e-9;

    /// <summary>
    /// One real fixture's measured facts, in the outline's own frame, plus the (u, v) section basis and
    /// the world directions the plate must land on. All literals: see <c>out/p4/probe1.txt</c>.
    /// </summary>
    /// <param name="OccupancyAtShortPlus">Outline coverage of the side at Short = +half (runs along LONG).
    /// This is the side the WEB of a channel and the FLAT LEG of an angle lie on.</param>
    /// <param name="WebOrLegNormalWorld">World outward normal of that side (the web's, or the flat
    /// leg's outer face).</param>
    /// <param name="LongAxisWorld">World direction of the outline's LONG axis (the mouth width of a
    /// channel; a leg's length on an angle).</param>
    public sealed record Fixture(
        string Part,
        OpenProfileFamily Family,
        double LongAxisU,
        double LongAxisV,
        double OccupancyAtShortPlus,
        double OccupancyAtShortMinus,
        double OccupancyAtLongPlus,
        double OccupancyAtLongMinus,
        (double X, double Y, double Z) BasisU,
        (double X, double Y, double Z) BasisV,
        (double X, double Y, double Z) WebOrLegNormalWorld,
        (double X, double Y, double Z) LongAxisWorld);

    /// <summary>
    /// The eight real parts (both open fixtures, every pose cluster). <c>longAxis</c> is the frame
    /// rotation inside (u, v); the occupancies are the four sides of that frame.
    /// </summary>
    public static readonly Fixture[] Measured =
    {
        // ---- U profile - 80x8 : channel, web 5.500, frame angle 0.000000 on every part.
        new("U P1", OpenProfileFamily.Channel, 1.000000, 0.000000,
            1.0000, 0.0456, 1.0000, 1.0000,
            (0.000000, 0.000000, 1.000000), (-0.866025, -0.500000, 0.000000),
            (-0.866025, -0.500000, 0.000000), (-0.000000, 0.000000, 1.000000)),
        new("U P2", OpenProfileFamily.Channel, 1.000000, 0.000000,
            0.0456, 1.0000, 1.0000, 1.0000,
            (0.000000, 0.000000, -1.000000), (-1.000000, 0.000000, -0.000000),
            (1.000000, -0.000000, 0.000000), (0.000000, -0.000000, -1.000000)),
        new("U P3", OpenProfileFamily.Channel, 1.000000, -0.000000,
            1.0000, 0.0456, 1.0000, 1.0000,
            (0.000000, 0.000000, 1.000000), (0.000000, -1.000000, 0.000000),
            (0.000000, -1.000000, 0.000000), (-0.000000, 0.000000, 1.000000)),
        new("U P4", OpenProfileFamily.Channel, 1.000000, -0.000000,
            1.0000, 0.0456, 1.0000, 1.0000,
            (0.000000, 0.000000, 1.000000), (-0.470588, -0.882353, 0.000000),
            (-0.470588, -0.882353, 0.000000), (0.000000, 0.000000, 1.000000)),

        // ---- L Profile : equal-leg angle 110.000 x 110.000, leg 9.000, frame angle 0 / 90 / -90 / 90.
        new("L P1", OpenProfileFamily.Angle, 1.000000, 0.000000,
            1.0000, 0.0273, 0.0273, 1.0000,
            (-0.000000, 0.000000, 1.000000), (-0.470588, -0.882353, 0.000000),
            (-0.470588, -0.882353, -0.000000), (-0.000000, -0.000000, 1.000000)),
        new("L P2", OpenProfileFamily.Angle, 0.000000, 1.000000,
            0.0273, 1.0000, 0.0273, 1.0000,
            (0.000000, 0.000000, -1.000000), (-1.000000, 0.000000, -0.000000),
            (0.000000, 0.000000, -1.000000), (-1.000000, 0.000000, -0.000000)),
        new("L P3", OpenProfileFamily.Angle, 0.000000, -1.000000,
            0.0273, 1.0000, 0.0273, 1.0000,
            (0.000000, 0.000000, 1.000000), (0.000000, -1.000000, -0.000000),
            (-0.000000, 0.000000, -1.000000), (0.000000, 1.000000, 0.000000)),
        new("L P4", OpenProfileFamily.Angle, -0.000000, 1.000000,
            0.0273, 1.0000, 0.0273, 1.0000,
            (0.000000, 0.000000, -1.000000), (-0.866025, 0.500000, -0.000000),
            (-0.000000, -0.000000, -1.000000), (-0.866025, 0.500000, -0.000000)),
    };

    public static TheoryData<string> ChannelParts()
    {
        var data = new TheoryData<string>();
        foreach (Fixture f in Measured.Where(f => f.Family == OpenProfileFamily.Channel)) data.Add(f.Part);
        return data;
    }

    public static TheoryData<string> AngleParts()
    {
        var data = new TheoryData<string>();
        foreach (Fixture f in Measured.Where(f => f.Family == OpenProfileFamily.Angle)) data.Add(f.Part);
        return data;
    }

    private static Fixture Part(string part) => Measured.Single(f => f.Part == part);

    // ------------------------------------------------------------------ the two locked rules

    /// <summary>
    /// THE LOCKED CHANNEL RULE (D1, the user's own words: "make the up face the bottom one"):
    /// the WEB is UP and the OPEN FACE POINTS DOWN.
    ///
    /// <para>The assertion is made in WORLD coordinates through the SAME arithmetic
    /// <c>StockFrameBuilder.Build</c> uses (<c>thin = cos(angle)*u + sin(angle)*v</c>), against the
    /// web's measured world normal, so it cannot be satisfied by a rule that merely returns the sign
    /// the caller happened to expect.</para>
    ///
    /// <para>Two independent geometric claims, identical for all four measured poses:</para>
    /// <list type="number">
    /// <item>the web's outward normal maps to the stock's <b>+Z</b> (the web is the top face);</item>
    /// <item>the section's own LONG axis (the mouth width) maps <b>horizontal</b> (perpendicular to Z),
    /// so the two flanges are vertical and the mouth looks straight down.</item>
    /// </list>
    /// </summary>
    [Theory]
    [MemberData(nameof(ChannelParts))]
    public void A_channel_exports_with_the_web_UP_and_the_mouth_DOWN(string part)
    {
        Fixture f = Part(part);
        Assert.Equal(OpenProfileFamily.Channel, f.Family);

        bool ok = OpenProfileFacingRule.TryThinDirectionAngleDeg(
            f.Family, f.LongAxisU, f.LongAxisV,
            f.OccupancyAtShortPlus, f.OccupancyAtShortMinus,
            f.OccupancyAtLongPlus, f.OccupancyAtLongMinus,
            out double angleDeg, out string? refusal);

        Assert.True(ok, $"{part}: the measured channel must be orientable, refused: {refusal}");
        Assert.Null(refusal);
        Assert.True(double.IsFinite(angleDeg), $"{part}: angle must be finite, got {angleDeg}");

        (double X, double Y, double Z) thin = Direction(f, angleDeg);
        double toZ = Dot(thin, f.WebOrLegNormalWorld);
        double longAxisToZ = Dot(thin, f.LongAxisWorld);

        // 1) the web's outer face is the TOP face
        Assert.True(Math.Abs(toZ - 1.0) <= 1e-6,
            $"{part}: the web's outward normal must map to " +
            $"({F(thin.X)},{F(thin.Y)},{F(thin.Z)}) = stock +Z; measured dot={toZ:F9}");

        // 2) the mouth width is horizontal, so the mouth opens straight DOWN
        Assert.True(Math.Abs(longAxisToZ) <= 1e-6,
            $"{part}: the section's long axis must be horizontal (0 mm vertical run); measured " +
            $"dot={longAxisToZ:F9}");
    }

    /// <summary>
    /// THE LOCKED ANGLE RULE: one leg lies FLAT (its outer face is the bottom face) and the open
    /// corner faces UP.
    ///
    /// <para>For these fixtures both legs are 110 mm (measured 110.000 x 110.000 on every part), so
    /// "long leg horizontal" distinguishes nothing here; the decidable form — and the one that
    /// generalises to an unequal-leg angle — is <b>the leg that runs along the outline's LONG axis
    /// lies flat</b>. On an unequal-leg angle that leg IS the long leg, because its length is the long
    /// extent.</para>
    ///
    /// <para>Claims, in world coordinates, for all four measured poses (frame angles 0 / 90 / -90 / 90):</para>
    /// <list type="number">
    /// <item>the flat leg's outward normal maps to the stock's <b>-Z</b> (it is the bottom face);</item>
    /// <item>the section's LONG axis maps <b>horizontal</b> — so the other leg stands vertical and the
    /// open corner is at the top, never at the side.</item>
    /// </list>
    /// </summary>
    [Theory]
    [MemberData(nameof(AngleParts))]
    public void An_angle_exports_with_a_leg_FLAT_and_the_open_corner_UP(string part)
    {
        Fixture f = Part(part);
        Assert.Equal(OpenProfileFamily.Angle, f.Family);

        bool ok = OpenProfileFacingRule.TryThinDirectionAngleDeg(
            f.Family, f.LongAxisU, f.LongAxisV,
            f.OccupancyAtShortPlus, f.OccupancyAtShortMinus,
            f.OccupancyAtLongPlus, f.OccupancyAtLongMinus,
            out double angleDeg, out string? refusal);

        Assert.True(ok, $"{part}: the measured angle must be orientable, refused: {refusal}");
        Assert.Null(refusal);

        (double X, double Y, double Z) thin = Direction(f, angleDeg);
        double legToZ = Dot(thin, f.WebOrLegNormalWorld);
        double longAxisToZ = Dot(thin, f.LongAxisWorld);

        // 1) the flat leg's outer face is the BOTTOM face
        Assert.True(Math.Abs(legToZ + 1.0) <= 1e-6,
            $"{part}: the flat leg's outward normal must map to stock -Z; measured dot={legToZ:F9}");

        // 2) the leg that runs along the long axis is horizontal (the other one stands vertical),
        //    which is what puts the OPEN CORNER up rather than at the side.
        Assert.True(Math.Abs(longAxisToZ) <= 1e-6,
            $"{part}: the section's long axis must be horizontal; measured dot={longAxisToZ:F9}");
    }

    // ------------------------------------------------------------------ the angle is CARRIED, not assumed

    /// <summary>
    /// The frame rotation must be USED. The same occupancy pattern read at frame angle 0 deg and at
    /// 90 deg describes the same profile in two different poses, so the thin direction must come out
    /// 90 deg apart — a rule that hard-codes 0 (or any constant) cannot satisfy this, and the channel
    /// fixture alone could not catch it (its own frame angle measures 0.000000 on all four parts).
    /// </summary>
    [Fact]
    public void The_frame_rotation_is_CARRIED_into_the_angle_not_assumed()
    {
        const double sp = 1.0000, sm = 0.0456, lp = 1.0000, lm = 1.0000;   // U P1's measured pattern

        Assert.True(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            OpenProfileFamily.Channel, 1.0, 0.0, sp, sm, lp, lm, out double atZero, out _));
        Assert.True(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            OpenProfileFamily.Channel, 0.0, 1.0, sp, sm, lp, lm, out double atNinety, out _));

        double delta = Math.Abs(atNinety - atZero);
        Assert.True(Math.Abs(delta - 90.0) <= 1e-9,
            $"the same profile at frame angle 0 and 90 must differ by 90 degrees; measured " +
            $"{atZero:F9} -> {atNinety:F9} (delta {delta:F9})");
    }

    /// <summary>
    /// A MIRRORED channel is a different part (D2) — and the rule must express that as a ROTATION of
    /// the facing, never as a lookup that happens to return the same answer. U P1 and U P2 are the two
    /// measured mirror poses: opposite web signs at the same frame angle, so their thin directions are
    /// opposite, and both still put the web up.
    /// </summary>
    [Fact]
    public void A_mirrored_channel_gets_the_OPPOSITE_angle_and_still_faces_DOWN()
    {
        Fixture a = Part("U P1");
        Fixture b = Part("U P2");

        Assert.True(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            a.Family, a.LongAxisU, a.LongAxisV, a.OccupancyAtShortPlus, a.OccupancyAtShortMinus,
            a.OccupancyAtLongPlus, a.OccupancyAtLongMinus, out double angleA, out _));
        Assert.True(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            b.Family, b.LongAxisU, b.LongAxisV, b.OccupancyAtShortPlus, b.OccupancyAtShortMinus,
            b.OccupancyAtLongPlus, b.OccupancyAtLongMinus, out double angleB, out _));

        // Opposite direction in the frame's Short axis, expressed as a 180 degree roll of the facing.
        Assert.Equal(-1.0, Math.Cos(Radians(angleB - angleA)), 9);
        Assert.Equal(0.0, Math.Sin(Radians(angleB - angleA)), 9);

        // ... and the physical outcome is unchanged: the web is up on BOTH poses.
        Assert.True(Math.Abs(Dot(Direction(a, angleA), a.WebOrLegNormalWorld) - 1.0) <= 1e-6);
        Assert.True(Math.Abs(Dot(Direction(b, angleB), b.WebOrLegNormalWorld) - 1.0) <= 1e-6);
    }

    /// <summary>
    /// An EQUAL-LEG angle must not be refused: <c>HeightMm == WidthMm</c> (110.000 x 110.000 measured)
    /// is the fixture's real shape, and a rule that demanded a strictly longer leg would refuse the
    /// only angle the project has.
    /// </summary>
    [Fact]
    public void An_equal_leg_angle_is_supported_rather_than_refused()
    {
        Assert.True(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            OpenProfileFamily.Angle, 1.0, 0.0, 1.0000, 0.0273, 0.0273, 1.0000,
            out double angleDeg, out string? refusal));

        Assert.Null(refusal);
        Assert.True(double.IsFinite(angleDeg));
    }

    // ------------------------------------------------------------------ refusals, BY NAME

    /// <summary>
    /// THE NEGATIVE CONTROL the brief asks for (§8 item 5): an occupancy that matches NEITHER locked
    /// rule is refused with a reason a machinist can act on, and no angle is produced.
    ///
    /// <para>The four patterns are real shape classes, each of which a looser rule would have
    /// oriented arbitrarily:</para>
    /// <list type="number">
    /// <item>all four sides bare: nothing to orient (not a profile at all);</item>
    /// <item>two OPPOSITE full sides (both web/mouth sides, both flange sides bare): a slot seen
    /// edge-on, not a corner and not a channel;</item>
    /// <item>three full sides but NO bare mouth: the slotted-flange silhouette (a notch in a face is
    /// not a mouth), so "3 full + 1 not-full" is not enough;</item>
    /// <item>one full side: an open shape with no second datum — nowhere to put the facing.</item>
    /// </list>
    /// <para>Note what is deliberately NOT in this list: two ADJACENT full sides with the other two
    /// bare IS a valid angle (a corner at that quadrant), so it must not be refused here.</para>
    /// </summary>
    [Theory]
    [InlineData(0.0000, 0.0000, 0.0000, 0.0000, "four bare sides")]
    [InlineData(1.0000, 1.0000, 0.0000, 0.0000, "two opposite full sides")]
    [InlineData(1.0000, 0.4000, 1.0000, 1.0000, "three full sides, no bare mouth")]
    [InlineData(1.0000, 0.0000, 0.0000, 0.0000, "one full side")]
    public void An_occupancy_matching_neither_locked_rule_is_REFUSED_by_name(
        double atShortPlus, double atShortMinus, double atLongPlus, double atLongMinus, string what)
    {
        foreach (OpenProfileFamily family in new[] { OpenProfileFamily.Channel, OpenProfileFamily.Angle })
        {
            bool ok = OpenProfileFacingRule.TryThinDirectionAngleDeg(
                family, 1.0, 0.0, atShortPlus, atShortMinus, atLongPlus, atLongMinus,
                out double angleDeg, out string? refusal);

            Assert.False(ok, $"{family}/{what}: must be REFUSED, got angle {angleDeg:F6}");
            Assert.Equal(0.0, angleDeg);            // never a fabricated orientation
            Assert.False(string.IsNullOrWhiteSpace(refusal), $"{family}/{what}: a refusal must carry a reason");

            // The reason states the measured occupancy and both expected patterns, so the shape that
            // was refused is visible without a debugger.
            Assert.Contains("occupancy", refusal, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("channel", refusal, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("angle", refusal, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// A measurement that cannot be oriented AT ALL — a non-finite occupancy, a frame axis that is not
    /// a unit vector, a family the rule does not know — is refused by name too. These are the values a
    /// half-carried measurement produces (the reader's new fields default to NaN), and reading a NaN
    /// as "not full, not bare" must never yield a default orientation.
    /// </summary>
    [Fact]
    public void A_non_finite_occupancy_or_a_broken_frame_is_REFUSED_by_name()
    {
        // NaN occupancy: the default of a measurement whose frame was never carried.
        Assert.False(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            OpenProfileFamily.Channel, 1.0, 0.0, double.NaN, 0.0456, 1.0, 1.0,
            out double nanAngle, out string? nanWhy));
        Assert.Equal(0.0, nanAngle);
        Assert.Contains("finite", nanWhy, StringComparison.OrdinalIgnoreCase);

        // A frame axis that is not unit length: the rotation is not a rotation.
        Assert.False(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            OpenProfileFamily.Channel, 2.0, 0.0, 1.0, 0.0456, 1.0, 1.0,
            out double badFrameAngle, out string? frameWhy));
        Assert.Equal(0.0, badFrameAngle);
        Assert.Contains("unit", frameWhy, StringComparison.OrdinalIgnoreCase);

        // An unknown family: never defaulted onto one of the two rules.
        Assert.False(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            (OpenProfileFamily)99, 1.0, 0.0, 1.0, 0.0456, 1.0, 1.0,
            out double unknownAngle, out string? unknownWhy));
        Assert.Equal(0.0, unknownAngle);
        Assert.False(string.IsNullOrWhiteSpace(unknownWhy));
    }

    [Fact]
    public void An_IBeam_orients_flanges_horizontal_for_both_wide_flange_HEA_and_narrow_flange_IPE()
    {
        // Wide-flange HE100A (B=100 > H=96): flanges run along longAxis (short+ and short- are full),
        // mouths on long+ and long- measure 16/96 = 0.1667.
        Assert.True(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            OpenProfileFamily.IBeam, 1.0, 0.0, 1.0000, 1.0000, 0.1667, 0.1667,
            out double heaAngle, out string? heaRefusal));
        Assert.Null(heaRefusal);
        // Short axis of (1, 0) is (0, 1) -> +90 deg so flange normals map to ±Z.
        Assert.Equal(90.0, heaAngle, 9);

        // Narrow-flange IPE200 (H=200 > B=100): flanges run along shortAxis (long+ and long- are full),
        // mouths on short+ and short- measure 17/200 = 0.0850.
        Assert.True(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            OpenProfileFamily.IBeam, 1.0, 0.0, 0.0850, 0.0850, 1.0000, 1.0000,
            out double ipeAngle, out string? ipeRefusal));
        Assert.Null(ipeRefusal);
        // Long axis of (1, 0) is (1, 0) -> 0 deg so flange normals map to ±Z.
        Assert.Equal(0.0, ipeAngle, 9);

        // Negative controls for IBeam: adjacent full sides (angle), 3 full sides (channel), shallow notch (> 0.50).
        Assert.False(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            OpenProfileFamily.IBeam, 1.0, 0.0, 1.0, 0.02, 1.0, 0.02, out _, out _));
        Assert.False(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            OpenProfileFamily.IBeam, 1.0, 0.0, 1.0, 0.05, 1.0, 1.0, out _, out _));
        Assert.False(OpenProfileFacingRule.TryThinDirectionAngleDeg(
            OpenProfileFamily.IBeam, 1.0, 0.0, 1.0, 1.0, 0.70, 0.70, out _, out _));
    }

    // ------------------------------------------------------------------ helpers

    /// <summary><c>StockFrameBuilder.Build</c>'s own arithmetic: direction = cos(angle)*u + sin(angle)*v.</summary>
    private static (double X, double Y, double Z) Direction(Fixture f, double angleDeg)
    {
        double radians = Radians(angleDeg);
        double cos = Math.Cos(radians), sin = Math.Sin(radians);
        return (
            cos * f.BasisU.X + sin * f.BasisV.X,
            cos * f.BasisU.Y + sin * f.BasisV.Y,
            cos * f.BasisU.Z + sin * f.BasisV.Z);
    }

    private static double Radians(double degrees) => degrees * Math.PI / 180.0;

    private static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
        a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static string F(double value) => value.ToString("F9", System.Globalization.CultureInfo.InvariantCulture);
}
