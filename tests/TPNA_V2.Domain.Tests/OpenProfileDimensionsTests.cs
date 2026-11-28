using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

/// <summary>
/// Phase 3: the domain can HOLD an open section, and the type refuses to carry a wall.
///
/// <para>An open profile (channel, angle) has no bore. That is not a missing measurement — it is the
/// shape. These cases pin the type-level consequence: there is no wall and no inner width anywhere in
/// the open dimensions, so a consumer cannot read a fabricated value out of one.</para>
/// </summary>
public class OpenProfileDimensionsTests
{
    /// <summary>A channel: a web joins two flanges, and there is a clear mouth between them.</summary>
    private static OpenProfileDimensions Channel() => new(
        heightMm: 80.000m, widthMm: 45.000m, webThicknessMm: 5.500m,
        flangeThicknessMm: 7.789m, taperDeg: 6.070m, clearSpanMm: 76.355m);

    /// <summary>An equal-leg angle: no web at all, and nothing to draft.</summary>
    private static OpenProfileDimensions Angle() => new(
        heightMm: 110.000m, widthMm: 110.000m, webThicknessMm: null,
        flangeThicknessMm: 9.000m, taperDeg: 0m, clearSpanMm: 101.000m);

    /// <summary>A wide-flange I-beam (HE100A: depth 96, flange width 100 > depth, web 5, flange 8).</summary>
    private static OpenProfileDimensions IBeam() => new(
        heightMm: 96.000m, widthMm: 100.000m, webThicknessMm: 5.000m,
        flangeThicknessMm: 8.000m, taperDeg: 0m, clearSpanMm: 80.000m);

    [Fact]
    public void A_channel_keeps_every_measured_number()
    {
        OpenProfileDimensions d = Channel();

        Assert.Equal(80.000m, d.HeightMm);
        Assert.Equal(45.000m, d.WidthMm);
        Assert.Equal(5.500m, d.WebThicknessMm);
        Assert.Equal(7.789m, d.FlangeThicknessMm);
        Assert.Equal(6.070m, d.TaperDeg);
        Assert.Equal(76.355m, d.ClearSpanMm);
    }

    /// <summary>
    /// The angle's absent web must be ABSENT, never zero. A zero would be indistinguishable from a web
    /// measured as nothing, which is the class of defect this project keeps finding.
    /// </summary>
    [Fact]
    public void An_angle_has_no_web_and_says_so_by_absence_rather_than_zero()
    {
        Assert.Null(Angle().WebThicknessMm);
    }

    /// <summary>
    /// An open profile carries NO wall. This is checked structurally — the property must not exist — so
    /// that no future edit can quietly add one and have every test still pass.
    /// </summary>
    [Fact]
    public void An_open_profile_exposes_no_wall_thickness_property_at_all()
    {
        Type t = typeof(OpenProfileDimensions);

        Assert.Null(t.GetProperty("WallThicknessMm"));
        Assert.Null(t.GetProperty("WallMm"));
        Assert.Null(t.GetProperty("InnerWidth"));
        Assert.DoesNotContain(
            t.GetProperties().Select(p => p.Name),
            n => n.Contains("Wall", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_shape_and_dimension_kind_must_agree_in_both_directions()
    {
        // The right pair, for each open member.
        Assert.True(SectionShapeRules.Accepts(SectionShape.Channel, Channel()));
        Assert.True(SectionShapeRules.Accepts(SectionShape.Angle, Angle()));
        Assert.True(SectionShapeRules.Accepts(SectionShape.IBeam, IBeam()));
        // An I-beam requires a web thickness; absent web is rejected.
        Assert.False(SectionShapeRules.Accepts(SectionShape.IBeam, Angle()));

        // The tolerant arm would be a lie: an open SHAPE given tube dimensions would hand it a wall.
        Assert.False(SectionShapeRules.Accepts(
            SectionShape.Channel, new TubeProfileDimensions(80.000m, 45.000m, 8.000m)));
        Assert.False(SectionShapeRules.Accepts(
            SectionShape.Angle, new TubeProfileDimensions(110.000m, 110.000m, 9.000m)));
        Assert.False(SectionShapeRules.Accepts(
            SectionShape.IBeam, new TubeProfileDimensions(96.000m, 100.000m, 8.000m)));
        Assert.False(SectionShapeRules.Accepts(
            SectionShape.Channel, new PipeProfileDimensions(32.000m, 2.000m)));

        // And a closed shape must not accept open dimensions, or a tube would lose its wall.
        Assert.False(SectionShapeRules.Accepts(SectionShape.RectangularTube, Channel()));
        Assert.False(SectionShapeRules.Accepts(SectionShape.RectangularTube, IBeam()));
        Assert.False(SectionShapeRules.Accepts(SectionShape.RoundPipe, Channel()));
    }

    /// <summary>
    /// The rule a consumer must consult before computing a wall or a closed contour identity.
    /// </summary>
    [Fact]
    public void IsOpen_names_exactly_the_boreless_families()
    {
        Assert.True(SectionShapeRules.IsOpen(SectionShape.Channel));
        Assert.True(SectionShapeRules.IsOpen(SectionShape.Angle));
        Assert.True(SectionShapeRules.IsOpen(SectionShape.IBeam));

        Assert.False(SectionShapeRules.IsOpen(SectionShape.RoundPipe));
        Assert.False(SectionShapeRules.IsOpen(SectionShape.RectangularTube));
        Assert.False(SectionShapeRules.IsOpen(SectionShape.SigmaProfile));
    }

    [Fact]
    public void IBeam_allowed_orientations_match_2_fold_roll_and_end_reversal_symmetry()
    {
        IReadOnlyList<PartAxialOrientation> orientations =
            EndProfileMath.AllowedOrientations(SectionShape.IBeam, IBeam());

        Assert.Equal(4, orientations.Count);
        Assert.Contains(new PartAxialOrientation(false, 0), orientations);
        Assert.Contains(new PartAxialOrientation(true, 0), orientations);
        Assert.Contains(new PartAxialOrientation(false, 180), orientations);
        Assert.Contains(new PartAxialOrientation(true, 180), orientations);
        Assert.DoesNotContain(orientations, o => Math.Abs(o.NormalizedRollDegrees - 90.0) < 1e-6);
    }

    /// <summary>A measured profile cannot be built from a mismatched pair — the guard is not advisory.</summary>
    [Fact]
    public void AMeasuredProfileRejectsAnOpenShapeCarryingTubeDimensions()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            new MeasuredProfile(SectionShape.Channel, new TubeProfileDimensions(80.000m, 45.000m, 8.000m)));

        Assert.Contains("does not fit section shape", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A taper of exactly zero is the normal, correct answer for a hot-rolled profile — it must not be
    /// rejected as a non-positive dimension.
    /// </summary>
    [Fact]
    public void A_taper_of_zero_is_accepted_because_it_is_the_normal_case()
    {
        Assert.Equal(0m, Angle().TaperDeg);

        // A draft the other way is a real measurement too.
        var reverseDraft = new OpenProfileDimensions(80.000m, 45.000m, 5.500m, 7.789m, -2.500m, 76.355m);
        Assert.Equal(-2.500m, reverseDraft.TaperDeg);
    }

    [Fact]
    public void Non_positive_dimensions_are_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new OpenProfileDimensions(0m, 45.000m, 5.500m, 7.789m, 0m, 76.355m));
        Assert.Throws<ArgumentException>(() =>
            new OpenProfileDimensions(80.000m, 45.000m, 5.500m, 7.789m, 0m, 0m));

        // A web of zero is as impossible as a negative one.
        Assert.Throws<ArgumentException>(() =>
            new OpenProfileDimensions(80.000m, 45.000m, 0m, 7.789m, 0m, 76.355m));
    }
}
