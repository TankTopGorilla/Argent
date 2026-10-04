using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// Fail-closed review outcomes on real runs: unproven data never becomes verified data,
/// load/parse failures stay distinct from geometry verdicts and from environment
/// failures, and a corrected measurement must be re-validated before grouping (PRD §3).
/// </summary>
public class FailClosedTests
{
    [Fact]
    public void Garbage_step_content_is_a_load_failure_never_verified()
    {
        string path = Path.Combine(Path.GetTempPath(), "garbage-" + Guid.NewGuid().ToString("N") + ".step");
        // Header-only STEP: parses as an empty model (0 transferable roots) — the
        // fail-closed path. Note: PROSE-JUNK input is excluded from in-process tests on
        // purpose — STEPControl_Reader native-crashes the host on it (uncatchable AV,
        // same hazard the Phase-0 spike handled via process isolation); see the report.
        File.WriteAllText(path, "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION(('empty'),'2;1');\nENDSEC;\nDATA;\nENDSEC;\nEND-ISO-10303-21;\n");
        try
        {
            var outcome = PartRecognizer.Recognize(new PartDefinitionId("X/BAD"), "garbage", path);

            Assert.Equal(RecognitionStatus.LoadFailed, outcome.Observation.Status);
            Assert.Null(outcome.Definition);
            Assert.NotNull(outcome.ReviewReason);
            Assert.Contains("LoadFailed", outcome.ReviewReason);
            Assert.NotEqual(RecognitionStatus.EnvironmentFailed, outcome.Observation.Status);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_file_is_a_load_failure()
    {
        var outcome = PartRecognizer.Recognize(new PartDefinitionId("X/GONE"), "gone",
            Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N") + ".step"));

        Assert.Equal(RecognitionStatus.LoadFailed, outcome.Observation.Status);
        Assert.Null(outcome.Definition);
    }

    [Fact]
    public void Non_cad_files_are_rejected_as_unsupported_format()
    {
        // The committed manifest CSV is a project record, not a CAD fixture.
        var outcome = PartRecognizer.Recognize(new PartDefinitionId("X/CSV"), "manifest",
            TestPaths.ManifestPath);

        Assert.Equal(RecognitionStatus.LoadFailed, outcome.Observation.Status);
        Assert.Contains("unsupported format", outcome.Observation.FailureReason);
    }

    [Fact]
    public void A_corrected_measurement_requires_revalidation_before_grouping()
    {
        // Real recognition output, then a user correction: the corrected profile must
        // return to Pending and land in explicit review — it can never silently group.
        var outcome = RealFixtures.For("SQ", "P1", "STEP");
        var original = outcome.Definition!;

        ProfileData corrected = original.Profile.ApplyCorrection(
            new ProfileCorrection(SectionShape.RectangularTube,
                new TubeProfileDimensions(40.02m, 40.00m, 4.00m),
                "operator fix"));
        Assert.Equal(ProfileValidationStatus.Pending, corrected.Status);

        var correctedDef = new ImportedPartDefinition(
            original.Id, original.Name, original.SourceFileName,
            corrected, original.LeftEnd, original.RightEnd, original.Contour);

        var grouping = CrossSectionGrouper.Group(new[] { correctedDef });
        Assert.Empty(grouping.Groups);
        var review = Assert.Single(grouping.Reviews);
        Assert.Equal(GroupingReviewReason.ProfileNotVerified, review.Reason);
    }

    [Fact]
    public void Unproven_contour_maps_to_an_explicit_review_reason()
    {
        // The mapper must never group-ready a definition whose contour equivalence is
        // unproven: identity absent ⇒ review reason present.
        var observed = RealFixtures.For("SQ", "P1", "STEP").Observation;
        var stripped = observed with { Contour = observed.Contour with { Identity = null, Reason = "synthetic test" } };

        var outcome = DomainMapper.ToOutcome(stripped, new PartDefinitionId("SQ/P1"), "P1");

        Assert.NotNull(outcome.Definition);
        Assert.NotNull(outcome.ReviewReason);
        Assert.Null(outcome.Definition!.Contour);
        Assert.Contains("do not group", outcome.ReviewReason);
    }
}
