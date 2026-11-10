using System.Collections.Immutable;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;

namespace TPNA_V2.Recognition.Isolation.Tests;

/// <summary>
/// The wire carries each end's measured axial profile relative to its own datum. The mapper
/// must carry it into the domain verbatim, and must fall back to the conservative square
/// profile whenever the producer did not measure one — never to a bounding box.
/// </summary>
public class DomainProfileMappingTests
{
    private static double[] Miter(double amplitude)
    {
        var values = new double[360];
        for (int i = 0; i < 360; i++)
            values[i] = amplitude * (1 - Math.Cos(i * Math.PI / 180.0));

        return values;
    }

    private static EndObservation End(string profileKind, double[]? profile = null) =>
        new(
            Kind: "SQUARE",
            NormalAngleDeg: null,
            Regions: ImmutableArray<CutFaceRegion>.Empty,
            Note: string.Empty,
            ProfileMm: profile is null ? default : ImmutableArray.Create(profile),
            ProfileKind: profileKind);

    private static PartObservation Observation(EndObservation? endA, EndObservation? endB) =>
        new(
            SourcePath: "/fixtures/part.step",
            Format: "STEP",
            Status: RecognitionStatus.Observed,
            FailureReason: null,
            Section: new SectionObservation("SQUARE", 40, 40, 4, 4, 0, new double[360], new double[360], 100),
            EndA: endA,
            EndB: endB,
            ContourSampleValid: true,
            Contour: null,
            LengthMm: 682,
            Evidence: ImmutableArray<string>.Empty);

    private static ImportedPartDefinition Map(PartObservation observation) =>
        DomainMapper.ToOutcome(observation, new PartDefinitionId("P1"), "P1").Definition!;

    [Fact]
    public void A_planar_end_maps_its_datum_relative_samples()
    {
        ImportedPartDefinition definition = Map(Observation(
            End("PLANAR", Miter(+16)),
            End("PLANAR", Miter(-16))));

        Assert.False(definition.LeftProfile.IsConstant);
        Assert.Equal(360, definition.LeftProfile.Count);
        Assert.Equal(0, definition.LeftProfile.Min, 9);
        Assert.Equal(32, definition.LeftProfile.Max, 9);

        Assert.Equal(-32, definition.RightProfile.Min, 9);
        Assert.Equal(0, definition.RightProfile.Max, 9);
    }

    [Theory]
    [InlineData("CONSTANT")]
    [InlineData("UNMEASURED")]
    public void An_unmeasured_profile_kind_maps_to_the_conservative_constant(string profileKind)
    {
        // The producer's samples (if any) are ignored: a non-PLANAR kind is not a measurement.
        ImportedPartDefinition definition = Map(Observation(
            End(profileKind, Miter(-16)),
            End(profileKind)));

        Assert.Same(EndProfile.Constant, definition.LeftProfile);
        Assert.Same(EndProfile.Constant, definition.RightProfile);
    }

    [Fact]
    public void A_missing_end_maps_to_the_conservative_constant()
    {
        ImportedPartDefinition definition = Map(Observation(endA: null, endB: null));

        Assert.Same(EndProfile.Constant, definition.LeftProfile);
        Assert.Same(EndProfile.Constant, definition.RightProfile);
    }

    [Fact]
    public void A_planar_kind_without_samples_maps_to_the_conservative_constant()
    {
        ImportedPartDefinition definition = Map(Observation(End("PLANAR"), End("PLANAR")));

        Assert.Same(EndProfile.Constant, definition.LeftProfile);
        Assert.Same(EndProfile.Constant, definition.RightProfile);
    }
}
