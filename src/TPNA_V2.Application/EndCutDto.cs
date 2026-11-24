using System.Collections.Immutable;
using System.Globalization;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>
/// How measured cut angles are rendered in operator reports, cut schedules, CSV exports, and labels.
/// Measured angles are cut-plane normal against the tube axis (0° = square, 45° = 45° miter);
/// saw setting is the complement <c>90° − normal</c> (90° = square, 45° = 45° miter).
/// </summary>
public enum CutAngleDisplayMode
{
    NormalVsAxis = 0,
    SawSetting = 1,
    Both = 2,
}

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

    /// <summary>The unit token a self-contained angle needs (a bullet with no schedule header above it).</summary>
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
    /// The operator text for one CUT-SCHEDULE CELL, shared by the Markdown and HTML writers so the
    /// two deliverables cannot describe a cut differently. Angles are normal-vs-axis degrees; a
    /// square end says <c>Square</c> and a complex end lists every region, never one angle.
    ///
    /// <para><b>The unit is NOT repeated here.</b> Both deliverables state the convention ONCE in
    /// the schedule's header (<c>ReportWriter</c>'s §3 paragraph, <c>HtmlReportWriter</c>'s
    /// <c>.convention</c> paragraph): "measured cut-plane normal against the tube axis
    /// (normal-vs-axis), in degrees: 0° is a square end … saw = 90° - normal". Carrying
    /// <c>(normal-vs-axis)</c> on every cell as well repeated it 13 times in one report and wrapped
    /// the table, saying nothing the header had not already said. A cell is therefore the measured
    /// number and the degree sign, nothing else.</para>
    ///
    /// <para>For text that has NO such header above it — a report warning bullet — use
    /// <see cref="DescribeWithUnit"/>, which names the convention at the point of use.</para>
    /// </summary>
    public string Describe() => Describe(unit: false);

    /// <summary>
    /// The same text with the unit named at the point of use (<c>45.000° (normal-vs-axis)</c>), for a
    /// context that has no schedule header to define it — the mirror-risk warning bullet, which
    /// travels inside <c>plan.json</c>'s warnings as well as the report and must be self-contained.
    /// </summary>
    public string DescribeWithUnit() => Describe(unit: true);

    /// <summary>
    /// Formats this end cut using the requested operator angle convention (<see cref="CutAngleDisplayMode"/>).
    /// <see cref="CutAngleDisplayMode.NormalVsAxis"/> delegates directly to <see cref="Describe()"/>.
    /// </summary>
    public string Describe(CutAngleDisplayMode mode) => mode switch
    {
        CutAngleDisplayMode.NormalVsAxis => Describe(unit: false),
        CutAngleDisplayMode.SawSetting => DescribeSawSetting(),
        CutAngleDisplayMode.Both => DescribeBoth(),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown cut angle display mode."),
    };

    private string DescribeSawSetting() => Kind switch
    {
        SquareKind => "90° (Square)",
        SimpleKind => NormalAngleDeg is { } angle
            ? Format(90.0 - angle)
            : "REVIEW: a simple end without its measured angle",
        ComplexKind => Regions.IsDefaultOrEmpty
            ? "REVIEW: a complex end without its regions"
            : $"{Regions.Length} regions: " + string.Join(" / ", Regions.Select(r => Format(90.0 - r.NormalAngleDeg))),
        ReviewRequiredKind => "REVIEW: " + (Reason ?? "no reason recorded"),
        _ => "REVIEW: " + (Reason ?? $"unrecognised end-cut kind '{Kind}'"),
    };

    private string DescribeBoth() => Kind switch
    {
        SquareKind => "Square (saw 90°)",
        SimpleKind => NormalAngleDeg is { } angle
            ? $"{Format(angle)} (saw {Format(90.0 - angle)})"
            : "REVIEW: a simple end without its measured angle",
        ComplexKind => Regions.IsDefaultOrEmpty
            ? "REVIEW: a complex end without its regions"
            : $"{Regions.Length} regions: " + string.Join(
                " / ",
                Regions.Select(r => $"{Format(r.NormalAngleDeg)} (saw {Format(90.0 - r.NormalAngleDeg)})")),
        ReviewRequiredKind => "REVIEW: " + (Reason ?? "no reason recorded"),
        _ => "REVIEW: " + (Reason ?? $"unrecognised end-cut kind '{Kind}'"),
    };

    private string Describe(bool unit) => Kind switch
    {
        SquareKind => "Square",
        SimpleKind => NormalAngleDeg is { } angle
            ? Format(angle) + (unit ? NormalVsAxisSuffix : string.Empty)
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
