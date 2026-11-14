using System.Collections.Immutable;
using System.Globalization;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>One planar cut-face region of a reported end (normal-vs-axis degrees, mm²).</summary>
public sealed record CutFaceDto(double NormalAngleDeg, double AreaMm2);

/// <summary>
/// The report projection of one measured <see cref="EndCut"/>.
///
/// <para>The domain hierarchy is abstract with four shapes; a report must carry all of them
/// without asking its readers to special-case the domain. <see cref="Kind"/> is a stable
/// literal vocabulary (<see cref="SquareKind"/>, <see cref="SimpleKind"/>, <see cref="ComplexKind"/>,
/// <see cref="ReviewRequiredKind"/>), a single angle is only present for a
/// <see cref="SimpleEndCut"/>, and regions are only present for a <see cref="ComplexEndCut"/>:
/// nothing is ever collapsed into one angle.</para>
/// </summary>
public sealed record EndCutDto(
    string Kind,
    double? NormalAngleDeg,
    ImmutableArray<CutFaceDto> Regions,
    string? Reason)
{
    public const string SquareKind = "SQUARE";
    public const string SimpleKind = "SIMPLE";
    public const string ComplexKind = "COMPLEX";
    public const string ReviewRequiredKind = "REVIEW_REQUIRED";

    private const string NormalVsAxisSuffix = " (normal-vs-axis)";

    /// <summary>
    /// The row for an end that was never recorded (a hand-built placement): reportable and
    /// reviewable, never certifiable as square.
    /// </summary>
    public static EndCutDto Unknown { get; } = new(
        ReviewRequiredKind,
        null,
        ImmutableArray<CutFaceDto>.Empty,
        "no end-cut was recorded for this placement");

    /// <summary>
    /// The operator text for one end, shared by the Markdown and HTML writers so the two
    /// deliverables cannot describe a cut differently. Angles are normal-vs-axis degrees;
    /// a square end says <c>Square</c> and a complex end lists every region, never one angle.
    /// </summary>
    public string Describe() => Kind switch
    {
        SquareKind => "Square",
        SimpleKind => NormalAngleDeg is { } angle
            ? Format(angle) + NormalVsAxisSuffix
            : "REVIEW: a simple end without its measured angle",
        ComplexKind => Regions.IsDefaultOrEmpty
            ? "REVIEW: a complex end without its regions"
            : $"{Regions.Length} regions: " + string.Join(" / ", Regions.Select(Region)),
        ReviewRequiredKind => "REVIEW: " + (Reason ?? "no reason recorded"),
        // Fail closed: an unknown vocabulary value is never described as a cut angle.
        _ => "REVIEW: " + (Reason ?? $"unrecognised end-cut kind '{Kind}'"),
    };

    /// <summary>
    /// Projects any measured end into its report shape. Dispatch is on the runtime type, not
    /// on <see cref="EndCut.Kind"/>: a subtype this converter does not know must become
    /// <see cref="ReviewRequiredKind"/> naming its actual type, never silently <c>SQUARE</c>.
    /// </summary>
    public static EndCutDto From(EndCut? cut) => cut switch
    {
        SquareEndCut => new EndCutDto(SquareKind, null, ImmutableArray<CutFaceDto>.Empty, null),
        SimpleEndCut simple => new EndCutDto(
            SimpleKind, simple.NormalAngleDeg, ImmutableArray<CutFaceDto>.Empty, null),
        ComplexEndCut complex => new EndCutDto(
            ComplexKind,
            null,
            complex.Regions.Select(r => new CutFaceDto(r.NormalAngleDeg, r.AreaMm2)).ToImmutableArray(),
            null),
        ReviewRequiredEndCut review => new EndCutDto(
            ReviewRequiredKind, null, ImmutableArray<CutFaceDto>.Empty, review.Reason),
        null => Unknown,
        _ => new EndCutDto(
            ReviewRequiredKind,
            null,
            ImmutableArray<CutFaceDto>.Empty,
            $"unrecognised end-cut type '{cut.GetType().Name}' — the report cannot certify this end"),
    };

    private static string Region(CutFaceDto region) => Format(region.NormalAngleDeg);

    private static string Format(double degrees) =>
        degrees.ToString("F3", CultureInfo.InvariantCulture) + "°";
}
