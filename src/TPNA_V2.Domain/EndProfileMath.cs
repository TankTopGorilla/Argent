namespace TPNA_V2.Domain;

/// <summary>
/// Verdict of checking whether two facing simple miter ends are parallel and flush enough to
/// share one saw cut.
/// </summary>
public readonly record struct MiterMatingResult(
    bool CanMate,
    double ProfileAdvanceMm,
    double AxialKerfMm,
    double FlatnessErrorMm);

/// <summary>
/// The pure arithmetic of <see cref="EndProfile"/>: what one profile costs against another,
/// and what a profile costs against a square stock end. No CAD, no bounding boxes — every
/// term is derived from the material offsets themselves.
/// </summary>
public static class EndProfileMath
{
    /// <summary>Maximum allowed angle difference between two mating miter ends (degrees).</summary>
    public const double MiterAngleToleranceDeg = 0.5;

    /// <summary>Maximum allowed perimeter flatness error between two facing miter planes (mm).</summary>
    public const double MiterFlatnessToleranceMm = 0.5;
    /// <summary>
    /// Profile offset below which a difference between two facing ends is treated as measurement
    /// resolution rather than a protrusion (mm). A saw trim removes material, so residue this small
    /// is not a cut: contour-cut profiles carry ~1E-04 mm of tessellation noise, while a real
    /// protrusion (cope, weld bevel) is millimetres. Well above <c>LengthMath.EpsilonMm</c> (1E-06)
    /// so the kernel's fit test cannot be tripped by noise, and far below any real feature.
    /// </summary>
    public const double ResolutionMm = 1e-3;

    /// <summary>
    /// <c>max_θ [ right(θ) − left(θ) ]</c> — the extra advance the two facing ends demand, with
    /// no clearance added. This is the exact non-overlap condition: the next part may start
    /// <c>span</c> plus this term after the previous one, and the clearance policy is on top.
    ///
    /// <para>A constant side contributes 0 at every θ, so the term is the OTHER profile's
    /// extreme: <c>max(0 − L) = −L.Min</c> against a square neighbour, and
    /// <c>max(R − 0) = R.Max</c> when the next end is square. Both are 0 for the usual
    /// inward profiles; a protruding cut (L.Min &lt; 0 or R.Max &gt; 0) demands its overhang.</para>
    /// </summary>
    /// <param name="leftNeighbourRight">The right end profile of the part on the left.</param>
    /// <param name="nextLeft">The left end profile of the next part to the right.</param>
    public static double RequiredProfileAdvance(EndProfile leftNeighbourRight, EndProfile nextLeft)
    {
        ArgumentNullException.ThrowIfNull(leftNeighbourRight);
        ArgumentNullException.ThrowIfNull(nextLeft);

        if (leftNeighbourRight.IsConstant && nextLeft.IsConstant)
            return 0;
        if (leftNeighbourRight.IsConstant)
            return -nextLeft.Min;
        if (nextLeft.IsConstant)
            return leftNeighbourRight.Max;

        if (leftNeighbourRight.Count != nextLeft.Count)
        {
            throw new ArgumentException(
                "Profiles must be sampled on the same θ basis: the facing ends have " +
                $"{leftNeighbourRight.Count} and {nextLeft.Count} samples.",
                nameof(nextLeft));
        }

        double advance = double.NegativeInfinity;
        for (int sample = 0; sample < leftNeighbourRight.Count; sample++)
        {
            double difference = leftNeighbourRight.At(sample) - nextLeft.At(sample);
            if (difference > advance)
                advance = difference;
        }

        // A saw trim REMOVES material, so an offset inside the measurement resolution is not a
        // protrusion. A contour-cut end carries sub-micron tessellation residue (the IGES 45x45x2
        // fixture measures L.Min = -5.61E-05 mm on a 45 degree miter), and the raw max returned
        // +8.6E-05 mm for a part against its own twin. That is above LengthMath's 1E-06 epsilon, so
        // the validator rejected a 3.000 mm gap as a violation of a 3.000 mm requirement and the
        // whole job wrote no plan. Clamp the residue to zero; a real protrusion (a cope, a weld
        // bevel) is millimetres and is still paid in full.
        return advance > 0 && advance < ResolutionMm ? 0 : advance;
    }

    /// <summary>
    /// Start clearance a left profile demands: <c>leftMaterial = start + Min</c> must stay at or
    /// right of the start gap, so the placement needs <c>start ≥ startGap − Min</c>. 0 for a
    /// square end, and 0 for sub-micron residue (see <see cref="ResolutionMm"/>): a saw trim removes
    /// material, so a contour-cut profile's −5.6E-05 mm is the resolution of the cut, not a
    /// protrusion before the start datum.
    /// </summary>
    public static double LeftStockClearance(EndProfile left)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.Min > -ResolutionMm ? 0 : left.Min;
    }

    /// <summary>
    /// Right overshoot a right profile demands: <c>rightMaterial = start + span + Max</c> must
    /// stay at or left of the right clamp boundary. 0 for a square end, and 0 for sub-micron
    /// residue (see <see cref="ResolutionMm"/>).
    /// </summary>
    public static double RightStockOvershoot(EndProfile right)
    {
        ArgumentNullException.ThrowIfNull(right);
        return right.Max < ResolutionMm ? 0 : right.Max;
    }

    /// <summary>
    /// Maps an end profile under a 180° axial turn-around about the vertical stock (+Z) axis:
    /// <c>(x, y, z) -&gt; (-x, -y, +z)</c>.
    ///
    /// <para><b>Convention (<c>ReverseForZFlip</c>).</b> With section basis <c>u = +Y</c>,
    /// <c>v = +Z</c>, sample index <c>i</c> at angle <c>θ</c> maps to
    /// <c>j = (half - i + count) % count</c> (angle <c>180° - θ</c>, which negates <c>cos θ</c>
    /// and preserves <c>sin θ</c>), and axial offsets negate (<c>sample -&gt; -sample</c>). Thus
    /// an old Right end (<c>R(θ) &lt;= 0</c> inward from <c>tMax</c>) becomes the new Left end
    /// (<c>-R(180° - θ) &gt;= 0</c> inward from the new <c>tMin</c>), and an old Left end becomes
    /// the new Right end. A constant profile stays <see cref="EndProfile.Constant"/>.</para>
    /// </summary>
    public static EndProfile ReverseAxial(EndProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.IsConstant)
            return EndProfile.Constant;

        int count = profile.Count;
        int half = count / 2;
        var reversed = new double[count];
        for (int i = 0; i < count; i++)
        {
            int sourceIndex = (half - i + count) % count;
            reversed[i] = -profile.At(sourceIndex);
        }

        return EndProfile.FromSamples(reversed);
    }

    /// <summary>
    /// Checks whether two facing simple miter ends are parallel and flush across the whole
    /// perimeter and can therefore share a single saw cut of blade thickness
    /// <paramref name="kerfMm"/>.
    ///
    /// <para>Requires both cuts to be <see cref="SimpleEndCut"/> within
    /// <see cref="MiterAngleToleranceDeg"/> (0.5°), both profiles non-constant with matching
    /// sample counts, and <c>flatness = max(d) - min(d) &lt;= 0.5 mm</c> where
    /// <c>d[i] = leftNeighbourRightProfile.At(i) - rightNeighbourLeftProfile.At(i)</c>. When
    /// parallel, <c>ProfileAdvanceMm = max(d)</c> (typically negative, recovering the triangular
    /// miter overlap) and <c>AxialKerfMm = kerfMm / cos(avgAngle)</c>.</para>
    /// </summary>
    public static MiterMatingResult TryCheckMiterMating(
        EndCut leftNeighbourRightCut,
        EndProfile leftNeighbourRightProfile,
        EndCut rightNeighbourLeftCut,
        EndProfile rightNeighbourLeftProfile,
        double kerfMm)
    {
        ArgumentNullException.ThrowIfNull(leftNeighbourRightCut);
        ArgumentNullException.ThrowIfNull(leftNeighbourRightProfile);
        ArgumentNullException.ThrowIfNull(rightNeighbourLeftCut);
        ArgumentNullException.ThrowIfNull(rightNeighbourLeftProfile);
        if (!double.IsFinite(kerfMm) || kerfMm < 0)
            throw new ArgumentException("Kerf must be finite and non-negative.", nameof(kerfMm));

        if (leftNeighbourRightCut is not SimpleEndCut leftSimple
            || rightNeighbourLeftCut is not SimpleEndCut rightSimple)
        {
            return new MiterMatingResult(false, 0, 0, double.PositiveInfinity);
        }

        if (Math.Abs(leftSimple.NormalAngleDeg - rightSimple.NormalAngleDeg) > MiterAngleToleranceDeg)
        {
            return new MiterMatingResult(false, 0, 0, double.PositiveInfinity);
        }

        if (leftNeighbourRightProfile.IsConstant
            || rightNeighbourLeftProfile.IsConstant
            || leftNeighbourRightProfile.Count != rightNeighbourLeftProfile.Count)
        {
            return new MiterMatingResult(false, 0, 0, double.PositiveInfinity);
        }

        int count = leftNeighbourRightProfile.Count;
        double minD = double.PositiveInfinity;
        double maxD = double.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            double d = leftNeighbourRightProfile.At(i) - rightNeighbourLeftProfile.At(i);
            if (d < minD) minD = d;
            if (d > maxD) maxD = d;
        }

        double flatness = maxD - minD;
        if (!double.IsFinite(flatness) || flatness > MiterFlatnessToleranceMm)
        {
            return new MiterMatingResult(false, 0, 0, flatness);
        }

        double avgAngleRad = 0.5 * (leftSimple.NormalAngleDeg + rightSimple.NormalAngleDeg) * Math.PI / 180.0;
        double cosAngle = Math.Cos(avgAngleRad);
        if (!double.IsFinite(cosAngle) || cosAngle <= 1e-6)
        {
            return new MiterMatingResult(false, 0, 0, flatness);
        }

        double axialKerf = kerfMm / cosAngle;
        return new MiterMatingResult(true, maxD, axialKerf, flatness);
    }
}
