using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class ContourEquivalenceTests
{
    private sealed record Def3(ImportedPartDefinition A, ImportedPartDefinition B, ImportedPartDefinition C);

    private static ImportedPartDefinition Part(string id, decimal width, ContourIdentity? contour) =>
        TestSupport.Def(
            id,
            id,
            TestSupport.Verified(SectionShape.RectangularTube, width, 40, 4),
            contour: contour);

    private static string Snapshot(GroupingOutcome outcome) =>
        "G:" + string.Join("|", outcome.Groups.Select(g => "[" + string.Join(",", g.Definitions.Select(d => d.Id.Value)) + "]"))
        + " R:" + string.Join("|", outcome.Reviews.Select(r => r.Definition.Id.Value + ":" + r.Reason));

    [Fact]
    public void Different_contours_with_identical_dimensions_are_separate_sections()
    {
        // Same shape family, same nominal dimensions — still different sections
        // until the geometry adapter verifies their contours equivalent (PRD §3/§7).
        ImportedPartDefinition a = Part("A", 60, new ContourIdentity("contour-A"));
        ImportedPartDefinition b = Part("B", 60, new ContourIdentity("contour-B"));

        Assert.True(a.TryGetVerifiedCrossSection(out CrossSectionIdentity idA));
        Assert.True(b.TryGetVerifiedCrossSection(out CrossSectionIdentity idB));
        Assert.False(CrossSectionMatcher.AreCompatible(idA, idB));

        GroupingOutcome outcome = CrossSectionGrouper.Group(new[] { a, b });

        Assert.Empty(outcome.Reviews);
        Assert.Equal(2, outcome.Groups.Length);
        Assert.All(outcome.Groups, g => Assert.Single(g.Definitions));
    }

    [Fact]
    public void Same_contour_identity_proves_equivalence_within_tolerance()
    {
        ImportedPartDefinition a = Part("A", 60, new ContourIdentity("contour-A"));
        ImportedPartDefinition b = Part("B", 60.04m, new ContourIdentity("contour-A"));

        GroupingOutcome outcome = CrossSectionGrouper.Group(new[] { a, b });

        Assert.Empty(outcome.Reviews);
        CrossSectionGroup group = Assert.Single(outcome.Groups);
        Assert.Equal(2, group.Definitions.Length);
    }

    [Fact]
    public void Unknown_contour_equivalence_is_never_silently_grouped()
    {
        ImportedPartDefinition unknown = Part("A", 60, contour: null);
        ImportedPartDefinition b = Part("B", 60, new ContourIdentity("contour-A"));
        ImportedPartDefinition c = Part("C", 60, new ContourIdentity("contour-A"));

        GroupingOutcome outcome = CrossSectionGrouper.Group(new[] { unknown, b, c });

        GroupingReview review = Assert.Single(outcome.Reviews);
        Assert.Same(unknown, review.Definition);
        Assert.Equal(GroupingReviewReason.ContourEquivalenceUnknown, review.Reason);

        CrossSectionGroup group = Assert.Single(outcome.Groups);
        Assert.Equal(2, group.Definitions.Length);
        Assert.DoesNotContain(unknown, group.Definitions);
    }

    [Fact]
    public void Non_transitive_tolerance_chain_goes_to_review_not_to_import_order()
    {
        // A ≈ B (0.04) and B ≈ C (0.04) but A ≉ C (0.08): membership is ambiguous.
        var chain = new Def3(
            Part("T/A", 40.00m, new ContourIdentity("contour-T")),
            Part("T/B", 40.04m, new ContourIdentity("contour-T")),
            Part("T/C", 40.08m, new ContourIdentity("contour-T")));

        GroupingOutcome outcome = CrossSectionGrouper.Group(new[] { chain.A, chain.B, chain.C });

        Assert.Empty(outcome.Groups);
        Assert.Equal(3, outcome.Reviews.Length);
        Assert.All(outcome.Reviews, r => Assert.Equal(GroupingReviewReason.AmbiguousToleranceChain, r.Reason));
        Assert.All(outcome.Reviews, r => Assert.Contains("T/A", r.Detail));
        Assert.All(outcome.Reviews, r => Assert.Contains("T/C", r.Detail));
    }

    [Fact]
    public void Grouping_result_is_independent_of_input_order()
    {
        var chain = new List<ImportedPartDefinition>
        {
            Part("T/A", 40.00m, new ContourIdentity("contour-T")),
            Part("T/B", 40.04m, new ContourIdentity("contour-T")),
            Part("T/C", 40.08m, new ContourIdentity("contour-T")),
        };

        string? expected = null;
        foreach (List<ImportedPartDefinition> permutation in Permutations(chain))
        {
            string snapshot = Snapshot(CrossSectionGrouper.Group(permutation));
            expected ??= snapshot;
            Assert.Equal(expected, snapshot);
        }

        // Clean batches keep the same groups across orders too.
        List<ImportedPartDefinition> clean = TestSupport.SqRequests()
            .Concat(TestSupport.RectRequests())
            .Select(r => r.Definition)
            .ToList();
        string forward = Snapshot(CrossSectionGrouper.Group(clean));
        string reversed = Snapshot(CrossSectionGrouper.Group(Enumerable.Reverse(clean)));
        Assert.Equal(forward, reversed);
    }

    [Fact]
    public void Profile_not_verified_goes_to_review()
    {
        ImportedPartDefinition red = TestSupport.Def(
            "X1",
            "red-part",
            TestSupport.Verified(SectionShape.RectangularTube, 60, 40, 3.2m)
                .WithStatus(ProfileValidationStatus.CannotVerify),
            contour: new ContourIdentity("contour-rect"));

        GroupingOutcome outcome = CrossSectionGrouper.Group(new[] { red });

        Assert.Empty(outcome.Groups);
        GroupingReview review = Assert.Single(outcome.Reviews);
        Assert.Equal(GroupingReviewReason.ProfileNotVerified, review.Reason);
    }

    private static IEnumerable<List<T>> Permutations<T>(List<T> items)
    {
        if (items.Count <= 1)
        {
            yield return items;
            yield break;
        }

        for (int i = 0; i < items.Count; i++)
        {
            List<T> rest = items.Where((_, index) => index != i).ToList();
            foreach (List<T> permutation in Permutations(rest))
            {
                yield return new List<T> { items[i] }.Concat(permutation).ToList();
            }
        }
    }
}
