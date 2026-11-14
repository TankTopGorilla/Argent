namespace TPNA_V2.Domain;

/// <summary>
/// The ONE profile-angle rule for a measured tube section: the angle of the section's THIN
/// (minimum-support-width) direction inside the (u, v) section basis.
///
/// <para><b>Why it lives here.</b> Two very different measurements produce that angle and they
/// must not drift apart: the 360-ray classifier
/// (<c>TPNA_V2.Geometry.Recognition.SolidMeasurement.ClassifySection</c>) and the parametric
/// export section (<c>TPNA_V2.Geometry.Export.PartExporter.SectionFromParametric</c>, which reads
/// the analytic 360-sample support-width profile the parametric section already carries). Both
/// call <see cref="FromMinimumIndex"/>, so there is exactly one convention.</para>
///
/// <para><b>The convention, unchanged from the classifier.</b> The minimum-width sample index
/// <c>i</c> maps to <c>i * 2pi / samples</c> degrees, and anything above 90 loses 180 so the angle
/// lands in (-90, 90]. A square end's normal is therefore <b>0</b>, not 90 (EndCuts.cs). The
/// subtraction happens exactly once, as it always has: a symmetric support-width profile
/// (<c>w[i] == w[i + n/2]</c>) always finds its first minimum at or below the half-way sample, so
/// the single subtraction is enough for every measurement either path can produce.</para>
///
/// <para>Pure arithmetic on purpose: no CAD type, no tolerance, no state.</para>
/// </summary>
public static class SectionProfileAngle
{
    /// <summary>Sample count of the section-basis support-width profile both paths sample.</summary>
    public const int Samples = 360;

    /// <summary>
    /// Degrees for the sample at <paramref name="minimumIndex"/> of a
    /// <paramref name="samples"/>-sample profile, flipped by 180 when it exceeds 90.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">for a sample count/index outside the profile.</exception>
    public static double FromMinimumIndex(int minimumIndex, int samples)
    {
        if (samples <= 0)
            throw new ArgumentOutOfRangeException(nameof(samples), samples, "a profile needs at least one sample");
        if (minimumIndex < 0 || minimumIndex >= samples)
            throw new ArgumentOutOfRangeException(nameof(minimumIndex), minimumIndex,
                FormattableString.Invariant($"must be in [0, {samples - 1}]"));

        // The classifier's own arithmetic, in its own order: int * 2 * PI / samples * 180 / PI.
        // Sharing it must not move a single bit of the scan path's numbers.
        double angle = minimumIndex * 2 * Math.PI / samples * 180 / Math.PI;
        return angle > 90 ? angle - 180 : angle;
    }

    /// <summary>
    /// The angle of a SUPPORT-WIDTH profile (360 samples of <c>r(theta) + r(theta + 180)</c>, the
    /// convention both the ray scan's summed widths and
    /// <c>ParametricSection.OuterWidthsMm</c> use): the FIRST sample that carries the minimum
    /// width, through <see cref="FromMinimumIndex"/>.
    /// <para>False - never an invented angle - when the profile is empty or carries a non-finite
    /// sample. The caller must treat that as a reportable defect, not as a reason to measure some
    /// other way.</para>
    /// </summary>
    public static bool TryFromSupportWidths(
        ReadOnlySpan<double> supportWidthsMm, out double angleDeg, out int minimumIndex)
    {
        angleDeg = 0;
        minimumIndex = 0;
        if (supportWidthsMm.Length == 0) return false;

        double minimum = supportWidthsMm[0];
        int index = 0;
        for (int i = 0; i < supportWidthsMm.Length; i++)
        {
            double width = supportWidthsMm[i];
            if (!double.IsFinite(width)) return false;
            // Strict '<' keeps the FIRST occurrence, the same sample Array.IndexOf would return
            // for the classifier's minimum value.
            if (width < minimum)
            {
                minimum = width;
                index = i;
            }
        }

        minimumIndex = index;
        angleDeg = FromMinimumIndex(index, supportWidthsMm.Length);
        return true;
    }
}
