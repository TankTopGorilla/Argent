namespace TPNA_V2.Domain;

/// <summary>
/// The pure arithmetic of <see cref="EndProfile"/>: what one profile costs against another,
/// and what a profile costs against a square stock end. No CAD, no bounding boxes — every
/// term is derived from the material offsets themselves.
/// </summary>
public static class EndProfileMath
{
    /// <summary>
    /// <c>max_θ [ right(θ) − left(θ) ]</c> — the extra advance the two facing ends demand, with
    /// no clearance added. This is the exact non-overlap condition: the next part may start
    /// <c>span</c> plus this term after the previous one, and the clearance policy is on top.
    ///
    /// <para>A constant end on either side contributes 0: the datum plane is the maximum
    /// material extent, so a square × mitered boundary pays no profile term at all rather than
    /// a negative one.</para>
    /// </summary>
    /// <param name="leftNeighbourRight">The right end profile of the part on the left.</param>
    /// <param name="nextLeft">The left end profile of the next part to the right.</param>
    public static double RequiredProfileAdvance(EndProfile leftNeighbourRight, EndProfile nextLeft)
    {
        ArgumentNullException.ThrowIfNull(leftNeighbourRight);
        ArgumentNullException.ThrowIfNull(nextLeft);

        if (leftNeighbourRight.IsConstant || nextLeft.IsConstant)
            return 0;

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

        return advance;
    }

    /// <summary>
    /// Start clearance a left profile demands: <c>leftMaterial = start + Min</c> must stay at or
    /// right of the start gap, so the placement needs <c>start ≥ startGap − Min</c>. 0 for a
    /// square end.
    /// </summary>
    public static double LeftStockClearance(EndProfile left) =>
        (left ?? throw new ArgumentNullException(nameof(left))).Min;

    /// <summary>
    /// Right overshoot a right profile demands: <c>rightMaterial = start + span + Max</c> must
    /// stay at or left of the right clamp boundary. 0 for a square end.
    /// </summary>
    public static double RightStockOvershoot(EndProfile right) =>
        (right ?? throw new ArgumentNullException(nameof(right))).Max;
}
