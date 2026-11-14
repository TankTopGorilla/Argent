using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

/// <summary>
/// The ONE profile-angle rule. Both the 360-ray classifier
/// (<c>SolidMeasurement.ClassifySection</c>) and the parametric export section
/// (<c>PartExporter.SectionFromParametric</c>) call these members, so the two conventions cannot
/// drift: the scan path cannot change its numbers and the export path cannot invent an angle.
///
/// <para><b>The convention.</b> The angle of a section's thin (first/minimum-support-width)
/// direction inside the (u, v) section basis: <c>i * 2pi/n</c> degrees, then <c>- 180</c> when
/// that exceeds 90 — exactly the arithmetic the classifier has always used. A square end is
/// normal angle <b>0</b>, not 90 (<c>EndCuts.cs:12</c>).</para>
/// </summary>
public class SectionProfileAngleRuleTests
{
    [Fact]
    public void The_rule_is_the_same_arithmetic_the_scan_path_uses()
    {
        // Bit-for-bit: the classifier's literal expression, with no tolerance, for every sample.
        // If the extraction into SectionProfileAngle moved a single bit, this fails.
        for (int i = 0; i < SectionProfileAngle.Samples; i++)
        {
            double expected = i * 2 * Math.PI / SectionProfileAngle.Samples * 180 / Math.PI;
            if (expected > 90) expected -= 180;

            Assert.Equal(expected, SectionProfileAngle.FromMinimumIndex(i, SectionProfileAngle.Samples));
        }
    }

    [Fact]
    public void A_minimum_inside_the_first_quadrant_stays_positive_and_past_it_turns_negative()
    {
        // 12 decimals, not exact: the degrees come from the classifier's own arithmetic
        // (i * 2 * PI / n * 180 / PI), which is why 60 reads 59.999999999999993. Exactness is
        // pinned where it matters, in The_rule_is_the_same_arithmetic_the_scan_path_uses.
        Assert.Equal(0.0, SectionProfileAngle.FromMinimumIndex(0, 360));
        Assert.Equal(60.0, SectionProfileAngle.FromMinimumIndex(60, 360), 12);
        // 90 is the boundary of the strict "> 90" flip: it stays positive.
        Assert.Equal(90.0, SectionProfileAngle.FromMinimumIndex(90, 360), 12);
        // Past the flip the angle is negative: the thin direction is on the other side of u.
        Assert.Equal(-89.0, SectionProfileAngle.FromMinimumIndex(91, 360), 12);
        Assert.Equal(-30.0, SectionProfileAngle.FromMinimumIndex(150, 360), 12);
    }

    [Fact]
    public void A_minimum_past_index_180_subtracts_180_exactly_once()
    {
        // 200 degrees - 180 = 20 degrees, NOT 200 - 360. The rule subtracts once, like the
        // classifier's single `if (profileAngle > 90) profileAngle -= 180;`.
        Assert.Equal(20.0, SectionProfileAngle.FromMinimumIndex(200, 360));
        Assert.Equal(179.0, SectionProfileAngle.FromMinimumIndex(359, 360));

        // Production profiles can never take this branch with an index above 179: a support
        // WIDTH is symmetric, w[i] == w[i + n/2], so the first minimum is always found at or
        // below the half-way sample.
    }

    [Fact]
    public void A_profile_whose_minimum_is_at_a_known_index_yields_that_index_and_its_angle()
    {
        double[] widths = new double[SectionProfileAngle.Samples];
        Array.Fill(widths, 50.0);
        widths[200] = 40.0;

        bool ok = SectionProfileAngle.TryFromSupportWidths(widths, out double angle, out int index);

        Assert.True(ok);
        Assert.Equal(200, index);
        Assert.Equal(20.0, angle);
    }

    [Fact]
    public void A_profile_with_no_samples_yields_no_angle()
    {
        Assert.False(SectionProfileAngle.TryFromSupportWidths(ReadOnlySpan<double>.Empty, out _, out _));
        Assert.False(SectionProfileAngle.TryFromSupportWidths(Array.Empty<double>(), out double angle, out _));
        Assert.Equal(0.0, angle); // never an invented angle
    }

    [Fact]
    public void A_profile_with_a_non_finite_sample_yields_no_angle()
    {
        double[] widths = new double[SectionProfileAngle.Samples];
        Array.Fill(widths, 50.0);
        widths[7] = double.NaN;

        Assert.False(SectionProfileAngle.TryFromSupportWidths(widths, out double angle, out _));
        Assert.Equal(0.0, angle);
    }
}
