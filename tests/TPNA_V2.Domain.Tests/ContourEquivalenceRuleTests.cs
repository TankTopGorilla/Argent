using System.Reflection;
using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

/// <summary>
/// Pairwise contour-rule and trust-boundary tests. In the correction pass the equivalence
/// decision moved from the geometry adapter into the domain (<see cref="ContourEquivalence"/>),
/// because only a rule evaluated over the full set being grouped is independent of batch
/// composition; the adapter now only supplies measured evidence.
/// </summary>
public class ContourEquivalenceRuleTests
{
    [Fact]
    public void ContourIdentity_has_no_public_constructor()
    {
        // Nothing in the normal public API can mint a "verified" identity from arbitrary text.
        ConstructorInfo[] publicCtors =
            typeof(ContourIdentity).GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        Assert.Empty(publicCtors);

        // The single internal constructor takes the measured evidence — the profile itself —
        // so a value can never be handed in directly.
        ConstructorInfo ctor = Assert.Single(
            typeof(ContourIdentity).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance));
        Assert.False(ctor.IsPublic);
        Assert.Equal(
            new[] { typeof(double[]), typeof(double[]) },
            ctor.GetParameters().Select(p => p.ParameterType).ToArray());
    }

    [Fact]
    public void Identity_is_issued_only_from_valid_measured_evidence()
    {
        // Missing, mismatched, non-finite or non-positive evidence is rejected outright.
        Assert.Throws<ArgumentException>(() => new ContourIdentity(Array.Empty<double>(), Array.Empty<double>()));
        Assert.Throws<ArgumentException>(() => new ContourIdentity(new double[] { 40 }, new double[] { 40, 32 }));
        Assert.Throws<ArgumentException>(() => new ContourIdentity(new double[] { 40, double.NaN }, new double[] { 40, 32 }));
        Assert.Throws<ArgumentException>(() => new ContourIdentity(new double[] { 40, 0 }, new double[] { 40, 32 }));

        // A valid measurement is accepted and derives its Value from that measurement.
        ContourIdentity issued = TestSupport.ContourA;
        Assert.StartsWith(ContourIdentity.ValuePrefix, issued.Value, StringComparison.Ordinal);
        Assert.Equal(360, issued.OuterWidthsMm.Length);
        Assert.Equal(360, issued.InnerWidthsMm.Length);
    }

    [Fact]
    public void Identical_profiles_are_equivalent_but_distinct_profiles_are_not()
    {
        Assert.Equal(ContourRelation.Equivalent,
            ContourEquivalence.Compare(TestSupport.ContourA, TestSupport.ContourA));

        // Distinct synthetic profiles differ by 1 mm everywhere — far beyond the working
        // threshold, and no in-plane rotation can cancel a uniform offset.
        Assert.Equal(ContourRelation.Different,
            ContourEquivalence.Compare(TestSupport.ContourA, TestSupport.ContourB));
    }

    [Fact]
    public void Mirror_only_matches_fail_closed_to_review()
    {
        // Rule-level test (no fixture claim): a chiral contour and its mirror must NOT be
        // declared equivalent — mirrored sections are an open product decision.
        var (outer, inner) = ChiralProfile();
        var a = new ContourIdentity(outer, inner);
        var b = new ContourIdentity(outer.Reverse().ToArray(), inner.Reverse().ToArray());

        Assert.Equal(ContourRelation.MirrorOnly, ContourEquivalence.Compare(a, b));
        Assert.Equal(ContourRelation.MirrorOnly, ContourEquivalence.Compare(b, a));
        Assert.NotEqual(a.Value, b.Value);

        ImportedPartDefinition defA = TestSupport.Def(
            "M/A", "M/A", TestSupport.Verified(SectionShape.RectangularTube, 60, 40, 3.2m), contour: a);
        ImportedPartDefinition defB = TestSupport.Def(
            "M/B", "M/B", TestSupport.Verified(SectionShape.RectangularTube, 60, 40, 3.2m), contour: b);

        GroupingOutcome outcome = CrossSectionGrouper.Group(new[] { defA, defB });

        // Neither a silent merge nor a silent split: both parts go to explicit review.
        Assert.Empty(outcome.Groups);
        Assert.Equal(2, outcome.Reviews.Length);
        Assert.All(outcome.Reviews, r => Assert.Equal(GroupingReviewReason.ContourEquivalenceUnknown, r.Reason));
        Assert.All(outcome.Reviews, r => Assert.Contains("mirrored", r.Detail));
    }

    [Fact]
    public void Non_transitive_contour_chains_fail_closed_to_review()
    {
        // Profiles differing by 0.07 mm steps: A ≈ B and B ≈ C but A ≉ C (0.14 > 0.1) —
        // membership is ambiguous, so every member goes to review instead of import order
        // deciding. Dimensions are identical, so the contour rule alone drives the chain.
        var a = WithDelta(0.0);
        var b = WithDelta(0.07);
        var c = WithDelta(0.14);

        var ia = new ContourIdentity(a.Outer, a.Inner);
        var ib = new ContourIdentity(b.Outer, b.Inner);
        var ic = new ContourIdentity(c.Outer, c.Inner);

        Assert.Equal(ContourRelation.Equivalent, ContourEquivalence.Compare(ia, ib));
        Assert.Equal(ContourRelation.Equivalent, ContourEquivalence.Compare(ib, ic));
        Assert.Equal(ContourRelation.Different, ContourEquivalence.Compare(ia, ic));

        ProfileData profile = TestSupport.Verified(SectionShape.RectangularTube, 60, 40, 3.2m);
        ImportedPartDefinition defA = TestSupport.Def("T/A", "T/A", profile, contour: ia);
        ImportedPartDefinition defB = TestSupport.Def("T/B", "T/B", profile, contour: ib);
        ImportedPartDefinition defC = TestSupport.Def("T/C", "T/C", profile, contour: ic);

        GroupingOutcome outcome = CrossSectionGrouper.Group(new[] { defA, defB, defC });

        Assert.Empty(outcome.Groups);
        Assert.Equal(3, outcome.Reviews.Length);
        Assert.All(outcome.Reviews, r => Assert.Equal(GroupingReviewReason.AmbiguousToleranceChain, r.Reason));
        Assert.All(outcome.Reviews, r => Assert.Contains("T/A", r.Detail));
        Assert.All(outcome.Reviews, r => Assert.Contains("T/C", r.Detail));
    }

    /// <summary>A deliberately chiral (one-sided) support-width profile.</summary>
    private static (double[] Outer, double[] Inner) ChiralProfile()
    {
        var outer = new double[360];
        var inner = new double[360];
        for (int i = 0; i < 360; i++)
        {
            double bump = i >= 40 && i < 60 ? 1.5 : 0; // one-sided feature = chirality
            outer[i] = 30 + 10 * Math.Abs(Math.Cos(i * Math.PI / 180)) + bump;
            inner[i] = 20 + 6 * Math.Abs(Math.Cos(i * Math.PI / 180)) + (bump > 0 ? 0.5 : 0);
        }

        return (outer, inner);
    }

    private static (double[] Outer, double[] Inner) WithDelta(double delta)
    {
        var (outer, inner) = ChiralProfile();
        for (int i = 0; i < outer.Length; i++)
        {
            outer[i] += delta;
            inner[i] += delta;
        }

        return (outer, inner);
    }
}
