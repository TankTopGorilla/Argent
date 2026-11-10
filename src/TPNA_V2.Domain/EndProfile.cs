using System.Collections.Immutable;

namespace TPNA_V2.Domain;

/// <summary>
/// The true shape of ONE part end, as material offsets relative to that end's datum
/// (<c>tMin</c> for the left end, <c>tMax</c> for the right): <c>L(θ)</c> normally ≥ 0 and
/// <c>R(θ)</c> normally ≤ 0, because a saw cut removes material and never extends the part.
///
/// <para><b>Never a bounding box.</b> A profile is not an extent and not a reserved blank
/// length: the measured station span stays the datum length, and the physical extent
/// <c>span + max R − min L</c> is a reported diagnostic. See the tube-nesting contract.</para>
///
/// <para><b>Constant is a real fast path.</b> A square end, an unmeasured end and any spread
/// within <see cref="ConstantToleranceMm"/> are all <see cref="Constant"/> (all zeros): the
/// datum plane is assumed to be the maximum material extent, which is conservative and keeps
/// square-ended jobs bit-identical to the constant-separation kernel.</para>
/// </summary>
public sealed record EndProfile
{
    /// <summary>
    /// Profile spread (<c>max − min</c>) at or below which the end is treated as square (mm).
    /// The same tolerance the dimension screen uses: numerical noise must never create a
    /// phantom end shape (and therefore never a phantom clearance).
    /// </summary>
    public const double ConstantToleranceMm = 0.05;

    /// <summary>The square / unknown-conservative profile: every sample 0, empty evidence.</summary>
    public static EndProfile Constant { get; } = new(ImmutableArray<double>.Empty, 0, 0);

    /// <summary>Per-θ material offsets in mm, in the section's own θ basis; empty when constant.</summary>
    public ImmutableArray<double> Samples { get; }

    /// <summary>True for a square end (no sampled shape); <see cref="Min"/> and <see cref="Max"/> are 0.</summary>
    public bool IsConstant => Samples.IsEmpty;

    /// <summary>Number of θ samples; 0 when constant.</summary>
    public int Count => Samples.Length;

    /// <summary>Smallest offset in mm (the deep side of the end); 0 when constant.</summary>
    public double Min { get; }

    /// <summary>Largest offset in mm (the material reaching furthest toward the neighbour); 0 when constant.</summary>
    public double Max { get; }

    private EndProfile(ImmutableArray<double> samples, double min, double max)
    {
        Samples = samples;
        Min = min;
        Max = max;
    }

    /// <summary>
    /// The material offset at one θ sample. A constant profile answers 0 for any index (it has
    /// no samples); a sampled profile is bounds-checked so a mismatched θ basis fails loudly
    /// instead of silently reading a neighbouring sample.
    /// </summary>
    public double At(int sample)
    {
        if (IsConstant)
            return 0;

        if (sample < 0 || sample >= Samples.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sample), sample, $"The profile has {Samples.Length} samples (0..{Samples.Length - 1}).");
        }

        return Samples[sample];
    }

    /// <summary>
    /// Builds a profile from measured per-θ offsets. Empty or non-finite input is rejected (a
    /// fabricated sample is worse than a refused part); a spread within
    /// <see cref="ConstantToleranceMm"/> collapses to <see cref="Constant"/>.
    /// </summary>
    public static EndProfile FromSamples(IEnumerable<double> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);

        ImmutableArray<double> collected = samples.ToImmutableArray();
        if (collected.IsEmpty)
            throw new ArgumentException("An end profile needs at least one sample.", nameof(samples));

        double min = double.PositiveInfinity;
        double max = double.NegativeInfinity;
        foreach (double value in collected)
        {
            if (!double.IsFinite(value))
                throw new ArgumentException("End-profile samples must be finite millimetres.", nameof(samples));

            if (value < min) min = value;
            if (value > max) max = value;
        }

        if (max - min <= ConstantToleranceMm)
            return Constant;

        return new EndProfile(collected, min, max);
    }

    /// <summary>
    /// Value equality over the samples. The default record equality would compare the
    /// immutable array by reference, so two identical measurements would not match.
    /// </summary>
    public bool Equals(EndProfile? other) =>
        other is not null && (ReferenceEquals(this, other) || Samples.SequenceEqual(other.Samples));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Samples.Length);
        foreach (double value in Samples)
            hash.Add(value);
        return hash.ToHashCode();
    }
}
