using System.Collections.Immutable;
using System.Text;

namespace TPNA_V2.Domain;

/// <summary>
/// A VERIFIED cross-section contour observation: the measured support-width profile of one
/// part's section, plus a <see cref="Value"/> derived from that profile.
///
/// <para><b>Trust boundary (correction pass, item 3).</b> The ONLY way to obtain one is the
/// internal constructor below, which is visible to the geometry adapter
/// (<c>TPNA_V2.Geometry</c>, via <c>InternalsVisibleTo</c>) and to the domain tests. There is
/// no public constructor and no public string factory, so arbitrary text can no longer be
/// promoted to "verified" through the normal public API. The adapter issues an identity only
/// after it has measured a prismatic section away from the cut ends — that measurement is the
/// evidence this object carries. The type name alone proves nothing; the adapter's issuance
/// plus the retained profile do.</para>
///
/// <para><b>Equality is not equivalence.</b> Two identities are EQUAL only when their
/// serialized profiles are byte-identical. Whether two different measurements denote the same
/// cross-section is a separate, tolerance-based, pairwise decision made by
/// <see cref="ContourEquivalence.Compare"/> — never by <c>==</c> on this type alone.</para>
/// </summary>
public sealed class ContourIdentity : IEquatable<ContourIdentity>
{
    /// <summary>Serialization prefix, marking the canonical-form format version.</summary>
    internal const string ValuePrefix = "cray1:";

    /// <summary>Serialization quantum (0.0001 mm) — below the contour tolerance, unchanged.</summary>
    private const double QuantumMm = 0.0001;

    /// <summary>Canonical serialization of the measured profile (identity value as data).</summary>
    public string Value { get; }

    /// <summary>Measured outer support widths, one per ray, in mm (the evidence).</summary>
    public ImmutableArray<double> OuterWidthsMm { get; }

    /// <summary>Measured inner support widths, one per ray, in mm (the evidence).</summary>
    public ImmutableArray<double> InnerWidthsMm { get; }

    /// <param name="outerWidthsMm">Outer support widths measured by the adapter.</param>
    /// <param name="innerWidthsMm">Inner support widths measured by the adapter.</param>
    /// <remarks>
    /// Internal by design: only the CAD adapter may issue a verified identity, and only from
    /// an actual measurement. The arrays are copied, so later caller mutation cannot rewrite
    /// the evidence behind an already-issued identity.
    /// </remarks>
    internal ContourIdentity(double[] outerWidthsMm, double[] innerWidthsMm)
    {
        ArgumentNullException.ThrowIfNull(outerWidthsMm);
        ArgumentNullException.ThrowIfNull(innerWidthsMm);

        if (outerWidthsMm.Length == 0 || outerWidthsMm.Length != innerWidthsMm.Length)
            throw new ArgumentException("Contour evidence must be non-empty outer/inner profiles of equal length.");
        if (outerWidthsMm.Any(v => double.IsNaN(v) || double.IsInfinity(v) || v <= 0))
            throw new ArgumentException("Contour evidence must be finite, strictly positive widths in mm.");

        OuterWidthsMm = ImmutableArray.Create(outerWidthsMm);
        InnerWidthsMm = ImmutableArray.Create(innerWidthsMm);
        Value = ValuePrefix + CanonicalForm(OuterWidthsMm, InnerWidthsMm);
    }

    /// <summary>
    /// Canonical form of the measured profile: quantized to <see cref="QuantumMm"/>, rotated to
    /// its lexicographic minimum and run-length encoded. Deterministic and independent of
    /// caller/array order. A label only — equivalence is decided by <see cref="ContourEquivalence"/>.
    /// </summary>
    private static string CanonicalForm(ImmutableArray<double> outer, ImmutableArray<double> inner)
    {
        int n = outer.Length;
        var q = new long[2 * n];
        for (int i = 0; i < n; i++)
        {
            q[i] = (long)Math.Round(outer[i] / QuantumMm, MidpointRounding.AwayFromZero);
            q[n + i] = (long)Math.Round(inner[i] / QuantumMm, MidpointRounding.AwayFromZero);
        }

        int best = 0;
        for (int s = 1; s < 2 * n; s++)
        {
            if (ShiftCompare(q, s, q, best) < 0) best = s;
        }

        var sb = new StringBuilder();
        long runValue = q[best];
        int runLen = 1;
        for (int k = 1; k < 2 * n; k++)
        {
            long v = q[(best + k) % (2 * n)];
            if (v == runValue) runLen++;
            else
            {
                sb.Append(runValue).Append('x').Append(runLen).Append(';');
                runValue = v;
                runLen = 1;
            }
        }

        sb.Append(runValue).Append('x').Append(runLen).Append(';');
        return sb.ToString();
    }

    private static int ShiftCompare(long[] q, int shiftA, long[] qRef, int shiftB)
    {
        int n = q.Length;
        for (int k = 0; k < n; k++)
        {
            long va = q[(shiftA + k) % n];
            long vb = qRef[(shiftB + k) % n];
            if (va != vb) return va < vb ? -1 : 1;
        }

        return 0;
    }

    public bool Equals(ContourIdentity? other) =>
        other is not null && string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is ContourIdentity other && Equals(other);

    public override int GetHashCode() => Value.GetHashCode(StringComparison.Ordinal);

    public static bool operator ==(ContourIdentity? left, ContourIdentity? right) =>
        ReferenceEquals(left, right) || (left is not null && left.Equals(right));

    public static bool operator !=(ContourIdentity? left, ContourIdentity? right) => !(left == right);

    public override string ToString() => Value;
}
