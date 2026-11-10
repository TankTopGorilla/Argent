using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// A1 — the pure end-profile builder. NO CAD in this file: the builder is a closed-form
/// cut-plane solve over the section's own support radii, so its arithmetic is proven
/// without importing a fixture or loading the native runtime.
///
/// <para><b>The θ basis is the section's basis.</b> <c>SolidMeasurement.SectionBasis(axis)</c>
/// picks u deterministically from the axis (for axis = Z, u = Y and v = −X; for axis = X,
/// u = Z and v = −Y). The tests therefore put the axis on X where a hand-computed sample
/// index is wanted, and assert the basis-independent invariants (amplitude = ρ·tanα,
/// a pure cosine in θ) where it is not.</para>
/// </summary>
public sealed class EndProfileBuilderTests
{
    private static readonly (double X, double Y, double Z) AxisX = (1, 0, 0);
    private static readonly (double X, double Y, double Z) AxisZ = (0, 0, 1);
    private static readonly double Sin45 = Math.Sin(Math.PI / 4);

    private static double[] ConstantRadii(double r) =>
        Enumerable.Repeat(r, EndProfileBuilder.Samples).ToArray();

    [Fact]
    public void A_plane_perpendicular_to_the_axis_is_a_constant_zero_profile()
    {
        // A square end: the cut plane IS the datum plane, so every sample is 0.
        BuiltEndProfile p = EndProfileBuilder.Build(
            normal: AxisZ, planeStationMm: 10, outerRadii: ConstantRadii(16), axis: AxisZ, datumMm: 10);

        Assert.True(p.IsConstant);
        Assert.Equal(EndProfileBuilder.Samples, p.Samples.Length);
        Assert.All(p.Samples, s => Assert.Equal(0.0, s));
        Assert.Equal(0.0, p.Min);
        Assert.Equal(0.0, p.Max);
    }

    [Fact]
    public void A_45_degree_plane_has_the_tangent_amplitude_and_a_cosine_shape()
    {
        // Ø32 tube (ρ = 16) cut at 45°: the axial half-flare is ρ·tan45 = 16 mm.
        // axis = X so u(0) = Z and the plane's steepest direction falls on θ = 0.
        BuiltEndProfile p = EndProfileBuilder.Build(
            normal: (Sin45, 0, Sin45), planeStationMm: 0, outerRadii: ConstantRadii(16), axis: AxisX, datumMm: 0);

        Assert.False(p.IsConstant);
        Assert.Equal(-16.0, p.Samples[0], 0.01);    // exactly −ρ·tan45
        Assert.Equal(0.0, p.Samples[90], 0.01);     // θ = π/2, on the plane's neutral line
        Assert.Equal(+16.0, p.Samples[180], 0.01);  // θ = π, opposite side
        Assert.Equal(-16.0, p.Min, 0.01);
        Assert.Equal(+16.0, p.Max, 0.01);
        // A planar end is a cosine: mean 0 and 180°-antisymmetric.
        Assert.Equal(0.0, p.Samples.Average(), 0.01);
        for (int i = 0; i < EndProfileBuilder.Samples; i++)
            Assert.Equal(-p.Samples[i], p.Samples[(i + 180) % EndProfileBuilder.Samples], 0.01);
    }

    [Fact]
    public void A_non_uniform_support_radius_changes_the_sample_exactly_by_the_formula()
    {
        // ρ(θ) = 16 + cos θ. Each sample is then −ρ(θ)·cos θ = −16cosθ − cos²θ:
        //   θ = 0   → −17      (max support radius, steepest downhill side)
        //   θ = π/2 → 0
        //   θ = π   → +15      (min support radius)
        // and min/max over θ are the parabola's endpoints: −17 / +15.
        double[] radii = Enumerable.Range(0, EndProfileBuilder.Samples)
            .Select(i => 16 + Math.Cos(2 * Math.PI * i / EndProfileBuilder.Samples))
            .ToArray();

        BuiltEndProfile p = EndProfileBuilder.Build(
            normal: (Sin45, 0, Sin45), planeStationMm: 0, outerRadii: radii, axis: AxisX, datumMm: 0);

        Assert.False(p.IsConstant);
        Assert.Equal(-17.0, p.Samples[0], 1e-9);
        Assert.Equal(0.0, p.Samples[90], 1e-9);
        Assert.Equal(+15.0, p.Samples[180], 1e-9);
        Assert.Equal(-17.0, p.Min, 1e-9);
        Assert.Equal(+15.0, p.Max, 1e-9);
    }

    [Fact]
    public void A_plane_parallel_to_the_axis_is_refused_and_the_radius_count_is_guarded()
    {
        // A plane containing the part axis never crosses the section — not a part end.
        Assert.Throws<ArgumentException>(() => EndProfileBuilder.Build(
            normal: AxisX, planeStationMm: 0, outerRadii: ConstantRadii(16), axis: AxisZ, datumMm: 0));

        // The profile is defined ONLY in the section's 360-sample basis.
        Assert.Throws<ArgumentException>(() => EndProfileBuilder.Build(
            normal: AxisX, planeStationMm: 0, outerRadii: ConstantRadii(16).Take(359).ToArray(), axis: AxisX, datumMm: 0));

        // Non-finite input is never a measurement.
        Assert.Throws<ArgumentException>(() => EndProfileBuilder.Build(
            normal: (double.NaN, 0, 1), planeStationMm: 0, outerRadii: ConstantRadii(16), axis: AxisZ, datumMm: 0));
    }

    [Fact]
    public void A_plane_that_is_almost_square_collapses_to_the_constant_case()
    {
        // 16 mm radius with a 0.001 rad tilt → ±0.016 mm, a 0.032 mm spread: under the
        // 0.05 mm constant tolerance (the same screen the dimension check uses).
        BuiltEndProfile p = EndProfileBuilder.Build(
            normal: (1, 0, 0.001), planeStationMm: 0, outerRadii: ConstantRadii(16), axis: AxisX, datumMm: 0);

        Assert.True(p.IsConstant);
        Assert.All(p.Samples, s => Assert.Equal(0.0, s));

        // Twice the tilt is a real miter: 0.064 mm of spread must NOT be collapsed.
        BuiltEndProfile real = EndProfileBuilder.Build(
            normal: (1, 0, 0.002), planeStationMm: 0, outerRadii: ConstantRadii(16), axis: AxisX, datumMm: 0);
        Assert.False(real.IsConstant);
        Assert.Equal(0.064, real.Max - real.Min, 1e-6);
    }
}
