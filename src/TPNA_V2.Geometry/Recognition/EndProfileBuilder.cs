namespace TPNA_V2.Geometry.Recognition;

/// <summary>
/// 360 axial samples of ONE end surface, relative to that end's datum.
/// <para><b>Datum.</b> The left end is relative to <c>tMin</c>, the right end to <c>tMax</c>
/// (the measured axial stations). Both profiles may cross 0: a mitered cut face extends
/// beyond its datum at some θ, which is exactly why the station span alone cannot describe
/// the part.</para>
/// <para><b>Constant fast path.</b> A square end (spread ≤ <see cref="EndProfileBuilder.ConstantToleranceMm"/>)
/// reports <see cref="IsConstant"/> and 360 zeros — the profile IS the datum plane, and the
/// residual is measurement noise, not end shape.</para>
/// </summary>
/// <param name="Samples">360 axial samples (mm) in the section's θ basis; all 0 when constant.</param>
/// <param name="IsConstant">True when the end is square within the constant tolerance.</param>
/// <param name="Min">Minimum sample (0 for a constant end).</param>
/// <param name="Max">Maximum sample (0 for a constant end).</param>
public readonly record struct BuiltEndProfile(
    double[] Samples, bool IsConstant, double Min, double Max);

/// <summary>
/// Closed-form axial profile of a PLANAR part end, sampled 360 times in the measured
/// section's θ basis.
///
/// <para><b>Why a closed form.</b> When the cut plane is known (fitted from the end face),
/// the profile must not be fitted to sampled points: for each section direction u(θ) the
/// cut plane's axial position is exact,</para>
///
/// <code>t(θ) = s − ρ(θ)·(n·u(θ)) / (n·axis)</code>
///
/// <para>with <c>s</c> the plane's <b>axial station</b> (where the plane crosses the part axis),
/// the section's outer support radius <c>ρ(θ)</c> and the part axis. The sample is
/// <c>t(θ) − datum</c>.</para>
///
/// <para><b>Why a station and not the plane offset d.</b> The plane <c>n·x = d</c> lives in the
/// fixture's own coordinates, but the section is centred on the AXIS LINE, so d alone says
/// nothing about the axial position: P1 sits at y = 225, and solving with
/// <c>(d − ρ·(n·u))/(n·axis)</c> moved every sample by exactly 225 mm (measured, then
/// corrected). <c>s = centroid·axis</c> is the origin-free form of the same plane, and equals
/// <c>(d − n·C⊥)/(n·axis)</c> for a section centred on the axis. The wire still carries the
/// world-referenced <c>(n, d)</c> pair — this builder just does not need it.</para>
///
/// <para><b>Basis.</b> <c>(u, v) = SolidMeasurement.SectionBasis(axis)</c> — the SAME basis the
/// section scan and <c>ParametricSection</c> use. A profile in any other basis would silently
/// roll the part about the stock axis.</para>
///
/// <para><b>ρ is a RADIUS, not a support width.</b> <c>SectionObservation.OuterWidths</c> stores
/// the support WIDTH <c>w(θ) = ρ(θ) + ρ(θ+180°)</c> (a Ø32 tube measures 32), which is 2ρ for a
/// centrally symmetric tube section. Callers convert once (halve) — never pass raw widths here,
/// or every miter flare doubles.</para>
/// </summary>
public static class EndProfileBuilder
{
    /// <summary>Samples per end profile — the section's own 360-ray basis.</summary>
    public const int Samples = 360;

    /// <summary>Spread below which an end is square (same 0.05 mm quantum as the dimension screen).</summary>
    public const double ConstantToleranceMm = 0.05;

    /// <summary>Smallest |normal·axis| accepted: a plane parallel to the axis never crosses the section.</summary>
    private const double MinAxialComponent = 1e-6;

    /// <summary>
    /// Builds the 360-sample axial profile of one planar end.
    /// </summary>
    /// <param name="normal">Cut-plane normal (need not be unit — it is normalized, so the sign
    /// convention of the fitted face is free: flipping n flips what "axial station" is measured
    /// from only through <c>n·axis</c>, which cancels).</param>
    /// <param name="planeStationMm">Axial station of the cut plane on the part axis (mm): the axial
    /// coordinate where the plane crosses the axis line (<c>centroid·axis</c> for an end face that
    /// covers the section). NOT the global plane offset d — see the type remarks.</param>
    /// <param name="outerRadii">360 outer support RADII ρ(θ) of the measured section (mm) — half the
    /// stored support widths, see the type remarks.</param>
    /// <param name="axis">Unit part (stock) axis.</param>
    /// <param name="datumMm"><c>tMin</c> for a left end, <c>tMax</c> for a right end (mm).</param>
    /// <exception cref="ArgumentException">The radii are not exactly 360 finite non-negative
    /// values, an input is non-finite, or the plane is (near) parallel to the axis.</exception>
    public static BuiltEndProfile Build(
        (double X, double Y, double Z) normal, double planeStationMm,
        IReadOnlyList<double> outerRadii,
        (double X, double Y, double Z) axis,
        double datumMm)
    {
        if (outerRadii is null)
            throw new ArgumentException("outer support radii are required", nameof(outerRadii));
        if (outerRadii.Count != Samples)
            throw new ArgumentException(
                $"the profile is defined in the section's {Samples}-sample basis; got {outerRadii.Count} radii",
                nameof(outerRadii));
        if (!IsFinite(normal))
            throw new ArgumentException("cut-plane normal must be finite", nameof(normal));
        if (!double.IsFinite(planeStationMm))
            throw new ArgumentException("cut-plane axial station must be finite", nameof(planeStationMm));
        if (!IsFinite(axis))
            throw new ArgumentException("part axis must be finite", nameof(axis));
        if (!double.IsFinite(datumMm))
            throw new ArgumentException("datum must be finite", nameof(datumMm));

        double nLen = Length(normal);
        double aLen = Length(axis);
        if (nLen <= MinAxialComponent)
            throw new ArgumentException("cut-plane normal is degenerate", nameof(normal));
        if (aLen <= MinAxialComponent)
            throw new ArgumentException("part axis is degenerate", nameof(axis));

        var n = (X: normal.X / nLen, Y: normal.Y / nLen, Z: normal.Z / nLen);
        var ax = (X: axis.X / aLen, Y: axis.Y / aLen, Z: axis.Z / aLen);

        double nAxis = Dot(n, ax);
        if (Math.Abs(nAxis) <= MinAxialComponent)
            throw new ArgumentException(
                "cut plane is parallel to the part axis — a plane containing the axis is not a valid part end",
                nameof(normal));

        var (u, v) = SolidMeasurement.SectionBasis(ax);

        var samples = new double[Samples];
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int i = 0; i < Samples; i++)
        {
            double rho = outerRadii[i];
            if (!double.IsFinite(rho) || rho < 0)
                throw new ArgumentException(
                    $"outer support radius[{i}] must be finite and non-negative (was {rho})", nameof(outerRadii));

            double th = 2 * Math.PI * i / Samples;
            double cos = Math.Cos(th), sin = Math.Sin(th);
            var ux = (X: cos * u.X + sin * v.X, Y: cos * u.Y + sin * v.Y, Z: cos * u.Z + sin * v.Z);

            // Axial coordinate where the cut plane crosses the section at ρ(θ)·u(θ).
            double t = planeStationMm - rho * Dot(n, ux) / nAxis;
            double sample = t - datumMm;

            samples[i] = sample;
            if (sample < min) min = sample;
            if (sample > max) max = sample;
        }

        // Constant fast path: a square end is the datum plane; the spread is measurement noise
        // and must not become a phantom end shape downstream.
        if (max - min <= ConstantToleranceMm)
            return new BuiltEndProfile(new double[Samples], true, 0, 0);

        return new BuiltEndProfile(samples, false, min, max);
    }

    private static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
        a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static double Length((double X, double Y, double Z) a) =>
        Math.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z);

    private static bool IsFinite((double X, double Y, double Z) a) =>
        double.IsFinite(a.X) && double.IsFinite(a.Y) && double.IsFinite(a.Z);
}
