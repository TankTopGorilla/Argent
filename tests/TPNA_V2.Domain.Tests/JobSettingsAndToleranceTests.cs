using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class JobSettingsAndToleranceTests
{
    private static CrossSectionIdentity SqIdentity =>
        new(SectionShape.RectangularTube, new TubeProfileDimensions(40, 40, 4), TestSupport.SqContour);

    private static CrossSectionIdentity RectIdentity =>
        new(SectionShape.RectangularTube, new TubeProfileDimensions(60, 40, 3.2m), TestSupport.RectContour);

    private static CrossSectionIdentity Rect(decimal widthMm, decimal heightMm, decimal wallMm) =>
        new(SectionShape.RectangularTube, new TubeProfileDimensions(widthMm, heightMm, wallMm), TestSupport.ContourTSettings);

    [Fact]
    public void Job_settings_are_independent_per_job()
    {
        Job sqJob = Job.Create(
            new JobId("SQ"), SqIdentity,
            new JobSettings(stockLengthMm: 6000, startGapMm: 100, interPartGapMm: 3, rightClampDeadzoneMm: 500),
            TestSupport.SqRequests());
        Job rectJob = Job.Create(
            new JobId("RECT"), RectIdentity,
            new JobSettings(stockLengthMm: 3000, startGapMm: 0, interPartGapMm: 5, rightClampDeadzoneMm: 250, allowCommonCuts: true),
            TestSupport.RectRequests());

        Assert.Equal(6000, sqJob.Settings.StockLengthMm);
        Assert.Equal(3000, rectJob.Settings.StockLengthMm);
        Assert.False(sqJob.Settings.AllowCommonCuts);
        Assert.True(rectJob.Settings.AllowCommonCuts);

        // Changing one job's settings never touches the other, and never mutates the original.
        Job sqUpdated = sqJob.WithSettings(
            new JobSettings(stockLengthMm: 6000, startGapMm: 200, interPartGapMm: 3, rightClampDeadzoneMm: 500));
        Assert.Equal(100, sqJob.Settings.StartGapMm);
        Assert.Equal(200, sqUpdated.Settings.StartGapMm);
        Assert.Equal(0, rectJob.Settings.StartGapMm);
    }

    [Fact]
    public void Right_clamp_deadzone_constrains_the_usable_span()
    {
        var settings = new JobSettings(
            stockLengthMm: 6000, startGapMm: 300, interPartGapMm: 3, rightClampDeadzoneMm: 500);

        // PRD §4: no part geometry may extend beyond X = L − D; the clamp region is [L − D, L].
        Assert.Equal(5500.0, settings.RightClampStartMm);
        Assert.Equal(5200.0, settings.UsableLengthMm);
    }

    [Fact]
    public void Invalid_settings_are_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new JobSettings(stockLengthMm: 0, startGapMm: 0, interPartGapMm: 0, rightClampDeadzoneMm: 0));
        Assert.Throws<ArgumentException>(() =>
            new JobSettings(stockLengthMm: -6000, startGapMm: 0, interPartGapMm: 0, rightClampDeadzoneMm: 0));
        Assert.Throws<ArgumentException>(() =>
            new JobSettings(stockLengthMm: 6000, startGapMm: -1, interPartGapMm: 0, rightClampDeadzoneMm: 0));
        Assert.Throws<ArgumentException>(() =>
            new JobSettings(stockLengthMm: 6000, startGapMm: 0, interPartGapMm: -1, rightClampDeadzoneMm: 0));
        Assert.Throws<ArgumentException>(() =>
            new JobSettings(stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 0, rightClampDeadzoneMm: -5));

        // Start gap + deadzone must leave a positive usable span (>= L is invalid).
        Assert.Throws<ArgumentException>(() =>
            new JobSettings(stockLengthMm: 6000, startGapMm: 5500, interPartGapMm: 0, rightClampDeadzoneMm: 500));

        // Boundary just inside the limit still works.
        var valid = new JobSettings(stockLengthMm: 6000, startGapMm: 5500, interPartGapMm: 0, rightClampDeadzoneMm: 499);
        Assert.Equal(1.0, valid.UsableLengthMm);
    }

    [Fact]
    public void Invalid_profile_dimensions_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => new TubeProfileDimensions(0, 0, 3));
        Assert.Throws<ArgumentException>(() => new TubeProfileDimensions(60, 40, -3.2m));
        Assert.Throws<ArgumentException>(() => new PipeProfileDimensions(0, 3.2m));
        Assert.Throws<ArgumentException>(() => new PipeProfileDimensions(26.9m, -1));
    }

    [Fact]
    public void Tolerance_constant_is_exactly_0_05()
    {
        Assert.Equal(0.05m, ProfileDimensionTolerance.Mm);
    }

    [Fact]
    public void Exactly_0_05_is_accepted_for_the_specified_section_dimensions()
    {
        // The product rule is "within 0.05 mm" — exactly 0.05 is INSIDE. Decimal
        // data makes the rule exact; binary doubles would wrongly reject some of
        // these pairs (e.g. 3.2 − 3.15 = 0.050000000000000266 in IEEE double).
        Assert.True(CrossSectionMatcher.AreCompatible(Rect(40, 40, 4), Rect(40.05m, 40, 4)));   // width boundary
        Assert.True(CrossSectionMatcher.AreCompatible(Rect(40, 40, 4), Rect(40, 39.95m, 4)));   // height boundary
        Assert.True(CrossSectionMatcher.AreCompatible(Rect(40, 40, 4), Rect(40, 40, 3.95m)));   // wall boundary
        Assert.True(CrossSectionMatcher.AreCompatible(Rect(40, 40, 3.2m), Rect(40, 40, 3.15m))); // wall boundary (binary-trap pair)
    }

    [Fact]
    public void Differences_beyond_0_05_are_rejected()
    {
        Assert.False(CrossSectionMatcher.AreCompatible(Rect(40, 40, 4), Rect(40.0501m, 40, 4)));
        Assert.False(CrossSectionMatcher.AreCompatible(Rect(40, 40, 4), Rect(40, 39.9499m, 4)));
        Assert.False(CrossSectionMatcher.AreCompatible(Rect(40, 40, 4), Rect(40, 40, 3.9499m)));
        Assert.False(CrossSectionMatcher.AreCompatible(Rect(40, 40, 3.2m), Rect(40, 40, 3.1499m)));
    }

    [Fact]
    public void Tolerance_applies_to_the_specified_section_dimensions_only()
    {
        // Same dimensions, different shape: incompatible (PRD §3).
        var rectangular = new CrossSectionIdentity(SectionShape.RectangularTube, new TubeProfileDimensions(60, 40, 3), TestSupport.ContourC);
        var sigma = new CrossSectionIdentity(SectionShape.SigmaProfile, new TubeProfileDimensions(60, 40, 3), TestSupport.ContourC);
        Assert.False(CrossSectionMatcher.AreCompatible(rectangular, sigma));

        // Same shape and dimensions, different verified contour: incompatible (PRD §7 slot).
        var contourA = new CrossSectionIdentity(SectionShape.RectangularTube, new TubeProfileDimensions(60, 40, 3), TestSupport.ContourA);
        var contourB = new CrossSectionIdentity(SectionShape.RectangularTube, new TubeProfileDimensions(60, 40, 3), TestSupport.ContourB);
        Assert.False(CrossSectionMatcher.AreCompatible(contourA, contourB));

        // Full proof present: compatible.
        Assert.True(CrossSectionMatcher.AreCompatible(contourA, contourA));

        // End-cut planarity and solid clearances consume no tolerance here at all:
        // those numerical tolerances are deferred (PRD §7) and live outside this model.
        var complex = new ComplexEndCut(new[] { new CutFaceRegion(54.138, 265.85), new CutFaceRegion(35.862, 179.53) });
        var review = new ReviewRequiredEndCut("residual above vertex-fit gate");
        Assert.False(complex.TryGetMiterAngleDeg(out _));
        Assert.False(review.TryGetMiterAngleDeg(out _));
    }

    [Fact]
    public void Kerf_is_included_in_the_neighbour_separation()
    {
        var settings = new JobSettings(6000, 0, 3, 0, kerfMm: 2);
        Assert.Equal(2, settings.KerfMm);
        Assert.Equal(5, settings.SeparationMm);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void Kerf_must_be_finite_and_non_negative(double kerf)
    {
        Assert.Throws<ArgumentException>(() => new JobSettings(6000, 0, 0, 0, kerfMm: kerf));
    }
}
