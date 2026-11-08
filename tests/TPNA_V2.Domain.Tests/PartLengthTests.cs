using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class PartLengthTests
{
    private static ProfileData Profile => TestSupport.Verified(SectionShape.RectangularTube, 40, 40, 4);

    [Fact]
    public void A_definition_without_a_measured_length_is_allowed_but_not_placement_ready()
    {
        ImportedPartDefinition definition =
            TestSupport.Def("A", "A", Profile, contour: TestSupport.SqContour);

        Assert.Null(definition.LengthMm);
    }

    [Fact]
    public void A_measured_length_must_be_finite_and_positive()
    {
        Assert.Throws<ArgumentException>(() =>
            TestSupport.Def("A", "A", Profile, contour: TestSupport.SqContour, lengthMm: 0));
        Assert.Throws<ArgumentException>(() =>
            TestSupport.Def("A", "A", Profile, contour: TestSupport.SqContour, lengthMm: -1));
        Assert.Throws<ArgumentException>(() =>
            TestSupport.Def("A", "A", Profile, contour: TestSupport.SqContour, lengthMm: double.NaN));
    }

    [Fact]
    public void Replacing_the_profile_keeps_length_ends_and_contour()
    {
        ImportedPartDefinition original =
            TestSupport.Def("A", "A", Profile, contour: TestSupport.SqContour, lengthMm: 1234.5);

        ImportedPartDefinition replaced = original.WithProfile(Profile);

        Assert.Equal(1234.5, replaced.LengthMm);
        Assert.Same(original.Contour, replaced.Contour);
        Assert.Same(original.LeftEnd, replaced.LeftEnd);
        Assert.Same(original.RightEnd, replaced.RightEnd);
        Assert.Equal("A", replaced.Id.Value);
    }
}
