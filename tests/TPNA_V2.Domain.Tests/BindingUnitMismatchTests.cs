using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class BindingUnitMismatchTests
{
    private static BindingFacts Facts(double measured, double listed) =>
        new("A", 40, 4, true, true, measured, true, true, listed);

    [Fact]
    public void A_measurement_25_4_times_the_cutting_list_is_a_unit_mismatch()
    {
        BindingDecision decision = BindingDecision.Evaluate(Facts(39.37, 1000));

        Assert.False(decision.PlacementReady);
        BindingFailure failure = Assert.Single(decision.Failures);
        Assert.Equal(BindingRule.LengthUnitSuspect, failure.Rule);
        Assert.Contains("25.4", failure.Detail);
        Assert.Empty(decision.Warnings);
    }

    [Fact]
    public void A_cutting_list_25_4_times_the_measurement_is_a_unit_mismatch()
    {
        BindingDecision decision = BindingDecision.Evaluate(Facts(1000, 39.37));

        Assert.False(decision.PlacementReady);
        BindingFailure failure = Assert.Single(decision.Failures);
        Assert.Equal(BindingRule.LengthUnitSuspect, failure.Rule);
        Assert.Contains("25.4", failure.Detail);
    }

    [Fact]
    public void A_metre_scale_difference_is_a_unit_mismatch()
    {
        BindingDecision decision = BindingDecision.Evaluate(Facts(1, 1000));

        Assert.False(decision.PlacementReady);
        BindingFailure failure = Assert.Single(decision.Failures);
        Assert.Equal(BindingRule.LengthUnitSuspect, failure.Rule);
        Assert.Contains("1000", failure.Detail);
    }
}
