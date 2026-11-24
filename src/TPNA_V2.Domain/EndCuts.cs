using System.Collections.Immutable;

namespace TPNA_V2.Domain;

/// <summary>
/// Classification of a part end (Phase-0.1 vocabulary: SQUARE / MITER / COMPLEX_CUT /
/// REVIEW_REQUIRED). Angles are the measured cut-plane <b>normal-vs-axis</b> angles
/// in degrees; the CSV saw angle is 90 − normal and belongs to import/export edges only.
/// </summary>
public enum EndCutKind
{
    /// <summary>No cut; square end (normal angle 0°).</summary>
    Square,

    /// <summary>One planar cut face at a single angle in (0°, 90°).</summary>
    Simple,

    /// <summary>Two or more planar cut regions with individual angles (COMPLEX_CUT).</summary>
    Complex,

    /// <summary>End could not be classified; never treated as a valid cut.</summary>
    ReviewRequired,
}

/// <summary>
/// An end-cut description. Deliberately exposes NO single angle at the base type:
/// complex ends keep every region's angle and review-required ends keep none
/// (a cut is never silently reduced to one angle).
/// </summary>
public abstract record EndCut(EndCutKind Kind)
{
    /// <summary>
    /// True only for a simple single-planar miter end: answers its normal-vs-axis angle.
    /// Square, complex and review-required ends never answer with an angle — in
    /// particular a REVIEW_REQUIRED end is never silently treated as a valid miter
    /// (PRD §4: equal angle values alone never prove a valid mating cut).
    /// </summary>
    public virtual bool TryGetMiterAngleDeg(out double normalAngleDeg)
    {
        normalAngleDeg = 0;
        return false;
    }
}

/// <summary>Untouched square end.</summary>
public sealed record SquareEndCut : EndCut
{
    public SquareEndCut() : base(EndCutKind.Square) { }
}

/// <summary>A simple end: one planar cut face at one angle (0° &lt; angle &lt; 90°, normal-vs-axis).</summary>
public sealed record SimpleEndCut : EndCut
{
    public double NormalAngleDeg { get; }

    /// <summary>
    /// Optional cut-plane azimuth in the section plane (degrees, finite when present).
    /// <c>null</c> when unspecified so legacy callers stay source- and value-compatible.
    /// </summary>
    public double? AzimuthDeg { get; }

    public SimpleEndCut(double normalAngleDeg, double? azimuthDeg = null) : base(EndCutKind.Simple)
    {
        if (!double.IsFinite(normalAngleDeg) || normalAngleDeg <= 0 || normalAngleDeg >= 90)
        {
            throw new ArgumentException(
                "A simple end's normal-vs-axis angle must be finite and in (0°, 90°).",
                nameof(normalAngleDeg));
        }

        if (azimuthDeg is double azimuth && !double.IsFinite(azimuth))
        {
            throw new ArgumentException(
                "A simple end's azimuth must be finite when specified.",
                nameof(azimuthDeg));
        }

        NormalAngleDeg = normalAngleDeg;
        AzimuthDeg = azimuthDeg;
    }

    public override bool TryGetMiterAngleDeg(out double normalAngleDeg)
    {
        normalAngleDeg = NormalAngleDeg;
        return true;
    }
}

/// <summary>One planar region of a complex end (area in mm², angle normal-vs-axis).</summary>
public sealed record CutFaceRegion
{
    public double NormalAngleDeg { get; }
    public double AreaMm2 { get; }

    public CutFaceRegion(double normalAngleDeg, double areaMm2)
    {
        if (!double.IsFinite(normalAngleDeg) || normalAngleDeg < 0 || normalAngleDeg >= 90)
        {
            throw new ArgumentException(
                "A cut-face region's normal-vs-axis angle must be finite and in [0°, 90°).",
                nameof(normalAngleDeg));
        }

        if (!double.IsFinite(areaMm2) || areaMm2 <= 0)
            throw new ArgumentException("A cut-face region's area must be finite and positive.", nameof(areaMm2));

        NormalAngleDeg = normalAngleDeg;
        AreaMm2 = areaMm2;
    }
}

/// <summary>
/// A complex end (COMPLEX_CUT): two or more planar regions, each with its own
/// angle and area. The regions are never collapsed into one angle — e.g. the
/// Phase-0.1 P6 right end stays {265.85 mm² @ 54.138°, 179.53 mm² @ 35.862°}.
/// </summary>
public sealed record ComplexEndCut : EndCut
{
    public ImmutableArray<CutFaceRegion> Regions { get; }

    public ComplexEndCut(IEnumerable<CutFaceRegion> regions) : base(EndCutKind.Complex)
    {
        ArgumentNullException.ThrowIfNull(regions);
        ImmutableArray<CutFaceRegion> collected = regions.ToImmutableArray();
        if (collected.Length < 2)
        {
            throw new ArgumentException(
                "A complex end needs at least two cut-face regions; one region is a simple end.",
                nameof(regions));
        }

        Regions = collected;
    }

    // No TryGetMiterAngleDeg override: a complex end has no single miter angle.
}

/// <summary>
/// An end the classifier could not resolve (REVIEW_REQUIRED). Carries the reason;
/// it is never a valid miter and never yields an angle.
/// </summary>
public sealed record ReviewRequiredEndCut : EndCut
{
    public string Reason { get; }

    public ReviewRequiredEndCut(string reason) : base(EndCutKind.ReviewRequired)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A review-required end needs a non-empty reason.", nameof(reason));
        Reason = reason;
    }

    // No TryGetMiterAngleDeg override: explicitly not a valid miter.
}
