using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

/// <summary>
/// End profiles are material offsets relative to the end datum, never a bounding box:
/// left <c>L(θ)</c> relative to <c>tMin</c> (normally ≥ 0), right <c>R(θ)</c> relative to
/// <c>tMax</c> (normally ≤ 0). A square end is <see cref="EndProfile.Constant"/> — a real
/// fast path, so square jobs stay bit-identical to the constant-separation kernel.
/// </summary>
public class EndProfileTests
{
    private const int Samples = 360;

    private static double[] Miter(double amplitude, double phaseDeg = 0)
    {
        var values = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double theta = (i * 360.0 / Samples + phaseDeg) * Math.PI / 180.0;
            values[i] = amplitude * (1 - Math.Cos(theta));
        }

        return values;
    }

/// <summary>
    /// Measurement noise must never become a phantom clearance. A contour-cut end profile carries
    /// sub-micron residue from the tessellated arc (the IGES 45x45x2 fixture measures
    /// L.Min = -5.61E-05 mm on a 45 degree miter), and the raw max(R - L) then returns +2.6E-05 mm
    /// for a part against its own twin. That is larger than LengthMath's 1E-06 epsilon, so a
    /// 3.000 mm gap was rejected as a violation of a 3.000 mm requirement and the whole IGES job
    /// failed to write a plan.
    ///
    /// <para>The physical reading is that a saw trim REMOVES material: an offset that small is not a
    /// protrusion, it is the resolution of the measurement.</para>
    /// </summary>
    [Fact]
    public void Sub_micron_profile_noise_demands_no_advance()
    {
        var noisy = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            // A 45 degree miter with the contour-cut residue measured on the real IGES fixture.
            noisy[i] = Miter(45.0)[i] - 5.61e-05;
        }

        EndProfile left = EndProfile.FromSamples(noisy);

        // Right end of the neighbour is the mirror image, so a physically exact pair demands 0.
        var mirrored = new double[Samples];
        for (int i = 0; i < Samples; i++) mirrored[i] = -Miter(45.0)[i] + 2.97e-05;
        EndProfile right = EndProfile.FromSamples(mirrored);

        double advance = EndProfileMath.RequiredProfileAdvance(right, left);

        // The exact threshold the nesting kernel uses to decide "fits". The raw formula returns
        // +8.6E-05 mm on this input, which is ABOVE LengthMath's 1E-06 epsilon, so the validator
        // rejected a 3.000 mm gap against a 3.000 mm requirement and the IGES job wrote no plan.
        Assert.True(advance < LengthMath.EpsilonMm,
            $"facing ends that differ only by measurement residue must demand NO advance, but the " +
            $"model demanded {advance:E6} mm (> epsilon {LengthMath.EpsilonMm:E1}); sub-micron " +
            "residue is the resolution of the cut, not a protrusion");
        Assert.True(advance >= 0,
            $"advance can never be negative, it was {advance:E6}");
    }

    /// <summary>A genuine protrusion of a real size must STILL be paid in full.</summary>
    [Fact]
    public void A_real_protrusion_is_still_demanded()
    {
        // Non-constant by construction (spread 2 mm), protruding 2 mm proud of the datum at its
        // deepest sample. A flat -2.0 array would collapse to Constant and prove nothing.
        var protruding = new double[Samples];
        for (int i = 0; i < Samples; i++) protruding[i] = -2.0 * (1 - Math.Cos(i * 2 * Math.PI / Samples)) / 2;

        EndProfile left = EndProfile.FromSamples(protruding);

        double advance = EndProfileMath.RequiredProfileAdvance(EndProfile.Constant, left);

        // A constant neighbour contributes 0, so this is the exact -L.Min the model documents.
        Assert.Equal(2.0, advance, 6);
    }

    [Fact]
    public void All_zero_samples_collapse_to_the_constant_update()
    {
        EndProfile profile = EndProfile.FromSamples(new double[Samples]);

        Assert.True(profile.IsConstant);
        Assert.Equal(0, profile.Count);
        Assert.Empty(profile.Samples);
        Assert.Equal(0, profile.Min);
        Assert.Equal(0, profile.Max);
        Assert.Equal(0, profile.At(0));
        Assert.Equal(0, profile.At(359));
    }

    [Fact]
    public void A_spread_within_the_constant_tolerance_collapses_and_a_larger_one_does_not()
    {
        var noise = new double[Samples];
        for (int i = 0; i < Samples; i++) noise[i] = i % 2 == 0 ? 0.0 : 0.02;

        EndProfile quiet = EndProfile.FromSamples(noise);

        Assert.True(quiet.IsConstant);
        Assert.True(0.02 <= EndProfile.ConstantToleranceMm);

        var stepped = new double[Samples];
        for (int i = 0; i < Samples; i++) stepped[i] = i % 2 == 0 ? 0.0 : 0.06;

        EndProfile sampled = EndProfile.FromSamples(stepped);

        Assert.False(sampled.IsConstant);
        Assert.Equal(Samples, sampled.Count);
        Assert.Equal(0.0, sampled.Min, 12);
        Assert.Equal(0.06, sampled.Max, 12);
        Assert.Equal(0.0, sampled.At(0), 12);
        Assert.Equal(0.06, sampled.At(1), 12);
    }

    [Fact]
    public void Non_finite_values_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => EndProfile.FromSamples(new[] { 0.0, double.NaN }));
        Assert.Throws<ArgumentException>(() => EndProfile.FromSamples(new[] { 0.0, double.PositiveInfinity }));
        Assert.Throws<ArgumentException>(() => EndProfile.FromSamples(new[] { double.NegativeInfinity }));
        Assert.Throws<ArgumentException>(() => EndProfile.FromSamples(Array.Empty<double>()));
        Assert.Throws<ArgumentNullException>(() => EndProfile.FromSamples(null!));
    }

    [Fact]
    public void Two_square_ends_demand_no_extra_advance()
    {
        Assert.Equal(0, EndProfileMath.RequiredProfileAdvance(EndProfile.Constant, EndProfile.Constant));
        Assert.Equal(0, EndProfileMath.LeftStockClearance(EndProfile.Constant));
        Assert.Equal(0, EndProfileMath.RightStockOvershoot(EndProfile.Constant));
    }

    [Fact]
    public void An_inward_miter_pair_demands_no_extra_advance()
    {
        // Right end trimmed inside its datum: R ∈ [−32, 0]. Left end trimmed inside its
        // datum: L ∈ [0, 32]. The faces meet at the datum plane, so the pair costs nothing
        // beyond span + clearance.
        EndProfile right = EndProfile.FromSamples(Miter(-16));
        EndProfile left = EndProfile.FromSamples(Miter(+16));

        Assert.Equal(-32, right.Min, 9);
        Assert.Equal(0, right.Max, 9);
        Assert.Equal(0, left.Min, 9);
        Assert.Equal(32, left.Max, 9);
        Assert.Equal(0, EndProfileMath.RequiredProfileAdvance(right, left), 9);
    }

    [Fact]
    public void An_outward_right_profile_demands_its_positive_maximum()
    {
        var right = new double[Samples];
        for (int i = 0; i < Samples; i++) right[i] = 2.5 * (1 - Math.Cos(i * 2 * Math.PI / Samples));

        EndProfile rightProfile = EndProfile.FromSamples(right);
        EndProfile leftProfile = EndProfile.FromSamples(
            Enumerable.Range(0, Samples).Select(i => i % 2 == 0 ? 0.0 : 0.06));

        Assert.Equal(5, rightProfile.Max, 9);
        Assert.Equal(5, EndProfileMath.RequiredProfileAdvance(rightProfile, leftProfile), 9);
    }

    [Fact]
    public void A_protruding_left_profile_against_a_square_end_demands_its_negative_minimum()
    {
        // A cut that leaves material BEYOND the left datum (Min < 0) must reserve that
        // material against a square neighbour: max(0 − L) = −Min. The old constant
        // shortcut returned 0 here and would have certified an overlapping plan.
        EndProfile left = EndProfile.FromSamples(
            Enumerable.Range(0, Samples).Select(i => i % 2 == 0 ? -2.0 : 0.0));

        Assert.Equal(-2, left.Min, 9);
        Assert.Equal(2, EndProfileMath.RequiredProfileAdvance(EndProfile.Constant, left), 9);
    }

    [Fact]
    public void A_protruding_right_profile_against_a_square_end_demands_its_positive_maximum()
    {
        EndProfile right = EndProfile.FromSamples(
            Enumerable.Range(0, Samples).Select(i => i % 2 == 0 ? 5.0 : 0.0));

        Assert.Equal(5, right.Max, 9);
        Assert.Equal(5, EndProfileMath.RequiredProfileAdvance(right, EndProfile.Constant), 9);
    }

    [Fact]
    public void Sample_counts_must_agree_when_both_ends_are_sampled()
    {
        EndProfile right = EndProfile.FromSamples(Miter(-16).Take(180));
        EndProfile left = EndProfile.FromSamples(Miter(+16));

        Assert.Throws<ArgumentException>(() => EndProfileMath.RequiredProfileAdvance(right, left));
    }

    [Fact]
    public void Identical_sampled_profiles_compare_by_value()
    {
        EndProfile first = EndProfile.FromSamples(Miter(5));
        EndProfile second = EndProfile.FromSamples(Miter(5));

        Assert.Equal(first, second);
        Assert.NotEqual(first, EndProfile.FromSamples(Miter(6)));
    }
}
