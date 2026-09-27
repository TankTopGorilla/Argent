using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class StockOrientationTests
{
    [Fact]
    public void Rectangular_40x60_contract_puts_wide_faces_up_and_down()
    {
        // PRD §4: "For rectangular stock, the wide face points up/down: on a 40×60
        // profile, the 60 mm faces are upper and lower." — domain-contract level only;
        // no 3D rotation is implemented here.
        bool found = StockOrientationContract.TryGetCanonicalFrame(
            SectionShape.RectangularTube,
            new TubeProfileDimensions(40, 60, 3m),
            out StockSectionFrame frame);

        Assert.True(found);
        Assert.Equal(60m, frame.HorizontalMm);
        Assert.Equal(40m, frame.VerticalMm);
    }

    [Fact]
    public void Canonical_frame_ignores_as_measured_axis_order()
    {
        bool found = StockOrientationContract.TryGetCanonicalFrame(
            SectionShape.RectangularTube,
            new TubeProfileDimensions(60, 40, 3m),
            out StockSectionFrame frame);

        Assert.True(found);
        Assert.Equal(60m, frame.HorizontalMm);
        Assert.Equal(40m, frame.VerticalMm);
    }

    [Fact]
    public void As_measured_axes_are_stored_verbatim()
    {
        // As-measured dimensions/axes carry no orientation claim and are never
        // silently swapped; the canonical frame is a separate contract.
        var dims = new TubeProfileDimensions(40, 60, 3.2m);

        Assert.Equal(40m, dims.WidthMm);
        Assert.Equal(60m, dims.HeightMm);
    }

    [Fact]
    public void Orientation_contract_is_rectangular_only()
    {
        // PRD §4 states the rule for rectangular stock only — sigma and round pipe
        // orientation stays undefined here on purpose (do not invent rules).
        Assert.False(StockOrientationContract.TryGetCanonicalFrame(
            SectionShape.SigmaProfile, new TubeProfileDimensions(60, 40, 3m), out _));
        Assert.False(StockOrientationContract.TryGetCanonicalFrame(
            SectionShape.RoundPipe, new PipeProfileDimensions(26.9m, 3.2m), out _));
    }

    [Fact]
    public void Round_pipe_dimensions_are_representable()
    {
        ProfileData pipe = TestSupport.VerifiedPipe(outsideDiameterMm: 26.9m, wallMm: 3.2m);

        MeasuredProfile measured = pipe.Measured;
        Assert.Equal(SectionShape.RoundPipe, measured.Shape);
        var dims = Assert.IsType<PipeProfileDimensions>(measured.Dimensions);
        Assert.Equal(26.9m, dims.OutsideDiameterMm);
        Assert.Equal(3.2m, dims.WallThicknessMm);

        // Pipe recognition (CAD) is intentionally NOT implemented — representation only.
        var identity = new CrossSectionIdentity(
            SectionShape.RoundPipe, dims, new ContourIdentity("contour-pipe-26.9"));
        Assert.Equal(SectionShape.RoundPipe, identity.Shape);
    }

    [Fact]
    public void Pipe_section_screening_uses_od_and_wall_with_0_05()
    {
        ContourIdentity contour = new("contour-pipe-26.9");
        CrossSectionIdentity Pipe(decimal od, decimal wall) =>
            new(SectionShape.RoundPipe, new PipeProfileDimensions(od, wall), contour);

        // Exactly 0.05 mm differences are inside the tolerance (decimal-exact rule).
        Assert.True(CrossSectionMatcher.AreCompatible(Pipe(26.9m, 3.2m), Pipe(26.85m, 3.2m)));
        Assert.True(CrossSectionMatcher.AreCompatible(Pipe(26.9m, 3.2m), Pipe(26.9m, 3.15m)));

        // Beyond 0.05 mm is outside.
        Assert.False(CrossSectionMatcher.AreCompatible(Pipe(26.9m, 3.2m), Pipe(26.8499m, 3.2m)));
        Assert.False(CrossSectionMatcher.AreCompatible(Pipe(26.9m, 3.2m), Pipe(26.9m, 3.1499m)));
    }

    [Fact]
    public void Dimension_kind_must_match_the_shape_family()
    {
        ContourIdentity contour = new("contour-x");
        var tubeDims = new TubeProfileDimensions(60, 40, 3m);
        var pipeDims = new PipeProfileDimensions(26.9m, 3.2m);

        Assert.Throws<ArgumentException>(() =>
            new CrossSectionIdentity(SectionShape.RoundPipe, tubeDims, contour));
        Assert.Throws<ArgumentException>(() =>
            new CrossSectionIdentity(SectionShape.RectangularTube, pipeDims, contour));
        Assert.Throws<ArgumentException>(() =>
            new CrossSectionIdentity(SectionShape.SigmaProfile, pipeDims, contour));
    }

    [Fact]
    public void Round_pipe_stays_separate_from_tube_families()
    {
        var pipe = new CrossSectionIdentity(
            SectionShape.RoundPipe, new PipeProfileDimensions(40m, 4m), new ContourIdentity("contour-c"));
        var rectangular = new CrossSectionIdentity(
            SectionShape.RectangularTube, new TubeProfileDimensions(40, 40, 4), new ContourIdentity("contour-c"));

        Assert.False(CrossSectionMatcher.AreCompatible(pipe, rectangular));
    }
}
