using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// Contour-equivalence evidence on real approved fixtures. After the correction pass the
/// adapter issues a per-part identity (its own measured profile) and the DOMAIN decides
/// pairwise equivalence over the full set being grouped — so these tests assert GROUPING
/// outcomes, which are what must be invariant, rather than shared identity labels.
/// </summary>
public class ContourIdentityTests
{
    private static List<ImportedPartDefinition> DefinitionsFor(string prefix) =>
        RealFixtures.All.Value
            .Where(o => o.Definition!.Id.Value.StartsWith(prefix))
            .Select(o => o.Definition!)
            .ToList();

    [Fact]
    public void All_square_fixtures_form_one_cross_section_group()
    {
        List<ImportedPartDefinition> square = DefinitionsFor("SQ/");
        Assert.Equal(14, square.Count);

        // Every real SQ fixture carries measured contour evidence and no fail-closed reason.
        Assert.All(square, d => Assert.NotNull(d.Contour));

        GroupingOutcome outcome = CrossSectionGrouper.Group(square);

        Assert.Empty(outcome.Reviews);
        CrossSectionGroup group = Assert.Single(outcome.Groups);
        Assert.Equal(14, group.Definitions.Length);
    }

    [Fact]
    public void All_rectangular_fixtures_form_one_cross_section_group()
    {
        List<ImportedPartDefinition> rect = DefinitionsFor("RECT/");
        Assert.Equal(12, rect.Count);

        Assert.All(rect, d => Assert.NotNull(d.Contour));

        GroupingOutcome outcome = CrossSectionGrouper.Group(rect);

        Assert.Empty(outcome.Reviews);
        CrossSectionGroup group = Assert.Single(outcome.Groups);
        Assert.Equal(12, group.Definitions.Length);
    }

    [Fact]
    public void The_whole_approved_set_yields_exactly_the_two_real_sections()
    {
        // 26 real fixtures, one batch: square and rectangular profiles must separate into
        // exactly two proven groups with nothing left in review.
        List<ImportedPartDefinition> all = RealFixtures.All.Value
            .Select(o => o.Definition ?? throw new InvalidOperationException(o.ReviewReason))
            .ToList();

        GroupingOutcome outcome = CrossSectionGrouper.Group(all);

        Assert.Empty(outcome.Reviews);
        Assert.Equal(2, outcome.Groups.Length);
        Assert.Equal(14, outcome.Groups.Single(g => g.Definitions.Length == 14).Definitions.Length);
        Assert.Equal(12, outcome.Groups.Single(g => g.Definitions.Length == 12).Definitions.Length);
    }

    [Fact]
    public void Square_and_rectangular_contours_are_different_sections()
    {
        RecognitionOutcome sq = RealFixtures.For("SQ", "P1", "STEP");
        RecognitionOutcome rect = RealFixtures.For("RECT", "P1", "STEP");

        ContourIdentity sqContour = sq.Observation.Contour!.Identity!;
        ContourIdentity rectContour = rect.Observation.Contour!.Identity!;
        Assert.NotNull(sqContour);
        Assert.NotNull(rectContour);

        // Same shape family, genuinely different section → never equivalent, never merged.
        Assert.Equal(ContourRelation.Different, ContourEquivalence.Compare(sqContour, rectContour));
        Assert.NotEqual(sqContour.Value, rectContour.Value);

        GroupingOutcome outcome = CrossSectionGrouper.Group(new[] { sq.Definition!, rect.Definition! });
        Assert.Empty(outcome.Reviews);
        Assert.Equal(2, outcome.Groups.Length);
    }

    [Fact]
    public void Identity_is_geometric_not_derived_from_the_file_name_or_location()
    {
        string original = TestPaths.ManifestRows.First(r => r.Group == "SQ" && r.Part == "P1" && r.Format == "STEP").Path;
        string renamed = Path.Combine(Path.GetTempPath(), "ZZZ-totally-different-name-" + Guid.NewGuid().ToString("N") + ".step");
        File.Copy(original, renamed);
        try
        {
            var outcomes = PartRecognizer.RecognizeBatch(new[]
            {
                (new PartDefinitionId("SQ/P1"), "original", original),
                (new PartDefinitionId("COPY"), "renamed copy", renamed),
            });

            ContourIdentity? a = outcomes[0].Observation.Contour!.Identity;
            ContourIdentity? b = outcomes[1].Observation.Contour!.Identity;
            Assert.NotNull(a);
            Assert.NotNull(b);

            // Byte-identical input ⇒ identical measured profile ⇒ identical value, even under
            // a completely different name and location.
            Assert.Equal(a!.Value, b!.Value);

            // ...and they are still proven equivalent by the pairwise rule.
            Assert.Equal(ContourRelation.Equivalent, ContourEquivalence.Compare(a, b));

            GroupingOutcome outcome = CrossSectionGrouper.Group(new[]
            {
                outcomes[0].Definition!,
                outcomes[1].Definition!,
            });
            Assert.Empty(outcome.Reviews);
            Assert.Single(outcome.Groups);
        }
        finally
        {
            File.Delete(renamed);
        }
    }
}
