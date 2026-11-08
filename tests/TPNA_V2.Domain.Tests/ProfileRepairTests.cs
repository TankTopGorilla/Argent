using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class ProfileRepairTests
{
    private static ImportedPartDefinition Definition() =>
        TestSupport.Def(
            "A", "A",
            TestSupport.Verified(SectionShape.RectangularTube, 40, 40, 4),
            contour: TestSupport.SqContour,
            lengthMm: 1000);

    [Fact]
    public void A_correction_that_agrees_with_the_measurement_is_verified()
    {
        ImportedPartDefinition original = Definition();

        bool applied = ProfileRepair.TryApply(
            original,
            new ProfileCorrection(null, new TubeProfileDimensions(40.01m, 39.99m, 4.0m), "operator confirmed"),
            out ImportedPartDefinition repaired,
            out string reason);

        Assert.True(applied, reason);
        Assert.Equal(ProfileValidationStatus.Verified, repaired.Profile.Status);
        Assert.Equal(1000, repaired.LengthMm);
        Assert.Same(original.Contour, repaired.Contour);
    }

    [Fact]
    public void A_correction_that_contradicts_the_measurement_is_refused()
    {
        bool applied = ProfileRepair.TryApply(
            Definition(),
            new ProfileCorrection(null, new TubeProfileDimensions(50, 40, 4), "guess"),
            out _,
            out string reason);

        Assert.False(applied);
        Assert.Contains("contradict", reason);
    }

    [Fact]
    public void A_shape_only_correction_keeps_the_measured_dimensions()
    {
        bool applied = ProfileRepair.TryApply(
            Definition(),
            new ProfileCorrection(SectionShape.RectangularTube, null, "family confirmed"),
            out ImportedPartDefinition repaired,
            out string reason);

        Assert.True(applied, reason);
        Assert.Equal(SectionShape.RectangularTube, repaired.Profile.Effective.Shape);
    }

    [Fact]
    public void A_shape_family_change_is_refused()
    {
        bool applied = ProfileRepair.TryApply(
            Definition(),
            new ProfileCorrection(SectionShape.SigmaProfile, null, "operator says sigma"),
            out _,
            out string reason);

        Assert.False(applied);
        Assert.Contains("shape-family", reason);
    }
}
