using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class EndCutTests
{
    [Fact]
    public void ReviewRequired_end_is_not_a_valid_miter()
    {
        var end = new ReviewRequiredEndCut("vertex-fit residual 1.16e-2");

        Assert.Equal(EndCutKind.ReviewRequired, end.Kind);
        Assert.False(end.TryGetMiterAngleDeg(out double angle));
        Assert.Equal(0.0, angle);

        // Contrast: a real simple miter does answer.
        var miter = new SimpleEndCut(45);
        Assert.True(miter.TryGetMiterAngleDeg(out double miterAngle));
        Assert.Equal(45.0, miterAngle);
    }

    [Fact]
    public void Complex_end_is_never_reduced_to_one_angle()
    {
        var end = new ComplexEndCut(new[]
        {
            new CutFaceRegion(54.138, 265.85),
            new CutFaceRegion(35.862, 179.53),
        });

        Assert.False(end.TryGetMiterAngleDeg(out _));
        Assert.Equal(2, end.Regions.Length);
        Assert.Equal(54.138, end.Regions[0].NormalAngleDeg);
        Assert.Equal(35.862, end.Regions[1].NormalAngleDeg);
    }

    [Fact]
    public void Square_end_is_not_a_miter()
    {
        var end = new SquareEndCut();

        Assert.Equal(EndCutKind.Square, end.Kind);
        Assert.False(end.TryGetMiterAngleDeg(out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    [InlineData(90)]
    [InlineData(120)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Simple_end_angle_must_be_finite_and_inside_0_90(double normalAngleDeg)
    {
        Assert.Throws<ArgumentException>(() => new SimpleEndCut(normalAngleDeg));
    }

    [Fact]
    public void Complex_end_requires_at_least_two_regions()
    {
        Assert.Throws<ArgumentException>(() => new ComplexEndCut(new[]
        {
            new CutFaceRegion(45, 100),
        }));
    }

    [Fact]
    public void ReviewRequired_end_requires_a_reason()
    {
        Assert.Throws<ArgumentException>(() => new ReviewRequiredEndCut(""));
        Assert.Throws<ArgumentException>(() => new ReviewRequiredEndCut("   "));
    }

    [Fact]
    public void Cut_face_region_angles_are_normal_vs_axis()
    {
        // 0° = square-cut orientation is allowed as a region of a complex end;
        // 90° (face parallel to the bar axis) is not a cut face.
        Assert.Equal(0.0, new CutFaceRegion(0, 10).NormalAngleDeg);
        Assert.Throws<ArgumentException>(() => new CutFaceRegion(90, 10));
        Assert.Throws<ArgumentException>(() => new CutFaceRegion(45, 0));
    }
}
