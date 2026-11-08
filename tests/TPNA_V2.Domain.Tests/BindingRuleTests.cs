using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class BindingRuleTests
{
    private static BindingFacts Facts(
        double? sectionMinMm = 40,
        double? wallMm = 4,
        bool profileVerified = true,
        bool contourEstablished = true,
        double? lengthMm = 1200,
        bool leftClassified = true,
        bool rightClassified = true,
        double? cuttingListLengthMm = 1200) =>
        new("A", sectionMinMm, wallMm, profileVerified, contourEstablished, lengthMm,
            leftClassified, rightClassified, cuttingListLengthMm);

    [Fact]
    public void All_facts_present_means_placement_ready()
    {
        BindingDecision decision = BindingDecision.Evaluate(Facts());

        Assert.True(decision.PlacementReady);
        Assert.Empty(decision.Failures);
        Assert.Empty(decision.Warnings);
    }

    [Theory]
    [InlineData("profile")]
    [InlineData("contour")]
    [InlineData("length")]
    [InlineData("left-end")]
    [InlineData("right-end")]
    [InlineData("wall")]
    public void Each_missing_fact_fails_its_own_rule(string defect)
    {
        BindingFacts facts = defect switch
        {
            "profile" => Facts(profileVerified: false),
            "contour" => Facts(contourEstablished: false),
            "length" => Facts(lengthMm: null),
            "left-end" => Facts(leftClassified: false),
            "right-end" => Facts(rightClassified: false),
            "wall" => Facts(wallMm: 20.5, sectionMinMm: 40),
            _ => throw new ArgumentOutOfRangeException(nameof(defect)),
        };

        BindingDecision decision = BindingDecision.Evaluate(facts);

        Assert.False(decision.PlacementReady);
        Assert.NotEmpty(decision.Failures);
    }

    [Fact]
    public void Multiple_defects_are_all_reported_in_rule_order()
    {
        BindingDecision decision = BindingDecision.Evaluate(
            Facts(contourEstablished: false, lengthMm: null));

        Assert.Equal(2, decision.Failures.Length);
        Assert.Equal(BindingRule.ContourEstablished, decision.Failures[0].Rule);
        Assert.Equal(BindingRule.LengthKnown, decision.Failures[1].Rule);
    }

    [Fact]
    public void A_cutting_list_length_mismatch_is_a_warning_not_a_rejection()
    {
        BindingDecision decision = BindingDecision.Evaluate(Facts(cuttingListLengthMm: 1205));

        Assert.True(decision.PlacementReady);
        BindingWarning warning = Assert.Single(decision.Warnings);
        Assert.Contains("cutting list", warning.Message);
    }

    [Fact]
    public void A_non_prismatic_contour_is_reported_as_not_established()
    {
        BindingDecision decision = BindingDecision.Evaluate(Facts(contourEstablished: false));

        Assert.Contains(decision.Failures, f => f.Rule == BindingRule.ContourEstablished);
    }
}
