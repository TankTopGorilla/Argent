using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class JobGroupingTests
{
    private static readonly JobSettings AnySettings = new(6000, 0, 3, 0);

    private static CrossSectionIdentity SqIdentity =>
        new(SectionShape.RectangularTube, new TubeProfileDimensions(40, 40, 4), TestSupport.SqContour);

    private static CrossSectionIdentity RectIdentity =>
        new(SectionShape.RectangularTube, new TubeProfileDimensions(60, 40, 3.2m), TestSupport.RectContour);

    [Fact]
    public void Square_40x40x4_and_rect_60x40x3_2_form_separate_jobs()
    {
        List<ImportedPartDefinition> all = TestSupport.SqRequests()
            .Concat(TestSupport.RectRequests())
            .Select(r => r.Definition)
            .ToList();

        GroupingOutcome outcome = CrossSectionGrouper.Group(all);

        Assert.Empty(outcome.Reviews);
        Assert.Equal(2, outcome.Groups.Length);
        Assert.All(all, d => Assert.Equal(1, outcome.Groups.Count(g => g.Definitions.Contains(d))));

        ImmutableArray<PartRequest> sqRequests = TestSupport.SqRequests().ToImmutableArray();
        ImmutableArray<PartRequest> rectRequests = TestSupport.RectRequests().ToImmutableArray();
        Job sqJob = Job.Create(new JobId("SQ"), SqIdentity, AnySettings, sqRequests);
        Job rectJob = Job.Create(new JobId("RECT"), RectIdentity, AnySettings, rectRequests);

        Assert.Equal(new TubeProfileDimensions(40, 40, 4), sqJob.CrossSection.Dimensions);
        Assert.Equal(new TubeProfileDimensions(60, 40, 3.2m), rectJob.CrossSection.Dimensions);
    }

    [Fact]
    public void Rectangular_sigma_and_50x50x3_form_three_separate_jobs()
    {
        // PRD §3 / acceptance scenario 5: matching outside dimensions do NOT make
        // unlike cross-sectional shapes compatible.
        var rectangular = TestSupport.Def("R1", "rect",
            TestSupport.Verified(SectionShape.RectangularTube, 60, 40, 3), contour: TestSupport.SigmaContour);
        var sigma = TestSupport.Def("S1", "sigma",
            TestSupport.Verified(SectionShape.SigmaProfile, 60, 40, 3), contour: TestSupport.SigmaContour);
        var small = TestSupport.Def("R2", "rect-50",
            TestSupport.Verified(SectionShape.RectangularTube, 50, 50, 3), contour: TestSupport.FiftyContour);

        GroupingOutcome outcome = CrossSectionGrouper.Group(new[] { rectangular, sigma, small });

        Assert.Empty(outcome.Reviews);
        Assert.Equal(3, outcome.Groups.Length);
        Assert.All(outcome.Groups, g => Assert.Single(g.Definitions));
    }

    [Fact]
    public void Shape_mismatch_rejects_identical_dimensions_and_contour()
    {
        // Isolates the shape-family rule: even an identical contour identity and
        // identical dimensions never merge unlike shapes.
        ContourIdentity shared = TestSupport.ContourShared;
        var rectangular = new CrossSectionIdentity(SectionShape.RectangularTube, new TubeProfileDimensions(60, 40, 3), shared);
        var sigma = new CrossSectionIdentity(SectionShape.SigmaProfile, new TubeProfileDimensions(60, 40, 3), shared);

        Assert.False(CrossSectionMatcher.AreCompatible(rectangular, sigma));
    }

    [Fact]
    public void P6_complex_end_stays_in_its_rectangular_job()
    {
        List<PartRequest> rectRequests = TestSupport.RectRequests();
        ImportedPartDefinition p6 = rectRequests.Single(r => r.Definition.Id.Value == "RECT/P6").Definition;

        GroupingOutcome outcome =
            CrossSectionGrouper.Group(rectRequests.Select(r => r.Definition));

        Assert.Empty(outcome.Reviews);
        CrossSectionGroup group = Assert.Single(outcome.Groups);
        Assert.Contains(p6, group.Definitions);

        Job job = Job.Create(new JobId("RECT"), RectIdentity, AnySettings, rectRequests);
        Assert.Contains(job.Instances, i => i.DefinitionId.Value == "RECT/P6");

        // The end stays COMPLEX_CUT with its regions intact — never reduced to one angle.
        Assert.Equal(EndCutKind.Complex, p6.RightEnd.Kind);
        var complex = Assert.IsType<ComplexEndCut>(p6.RightEnd);
        Assert.Equal(2, complex.Regions.Length);
        Assert.Equal(new CutFaceRegion(54.138, 265.85), complex.Regions[0]);
        Assert.Equal(new CutFaceRegion(35.862, 179.53), complex.Regions[1]);
        Assert.False(complex.TryGetMiterAngleDeg(out _));
    }

    [Fact]
    public void Job_rejects_unverified_or_unproven_definitions()
    {
        var cannotVerify = TestSupport.Def("X1", "red-part",
            TestSupport.Verified(SectionShape.RectangularTube, 60, 40, 3.2m)
                .WithStatus(ProfileValidationStatus.CannotVerify),
            contour: TestSupport.RectContour);
        var unknownContour = TestSupport.Def("X2", "no-contour",
            TestSupport.Verified(SectionShape.RectangularTube, 60, 40, 3.2m),
            contour: null);

        Assert.Throws<ArgumentException>(() => Job.Create(
            new JobId("X"), RectIdentity, AnySettings, new[] { new PartRequest(cannotVerify, 1) }));
        Assert.Throws<ArgumentException>(() => Job.Create(
            new JobId("X"), RectIdentity, AnySettings, new[] { new PartRequest(unknownContour, 1) }));
    }

    [Fact]
    public void Job_rejects_a_definition_of_a_different_cross_section()
    {
        PartRequest sqRequest = TestSupport.SqRequests()[0];

        Assert.Throws<ArgumentException>(() =>
            Job.Create(new JobId("mix"), RectIdentity, AnySettings, new[] { sqRequest }));
    }
}
