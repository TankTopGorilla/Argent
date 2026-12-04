using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Geometry.Mapping;

/// <summary>
/// Outcome status of one real-file recognition. Environment failures are kept strictly
/// apart from geometry verdicts (integration requirement 6): a fixture is never marked
/// verified because the native runtime failed to load, and never failed because it did.
/// </summary>
public enum RecognitionStatus
{
    /// <summary>File loaded to a valid solid and measurements completed.</summary>
    Observed,

    /// <summary>File missing, unreadable, or empty after transfer (not a geometry verdict).</summary>
    LoadFailed,

    /// <summary>Imported content could not be recovered to exactly one valid solid.</summary>
    NotSingleSolid,

    /// <summary>Solid loaded but section/end measurement failed.</summary>
    MeasurementFailed,

    /// <summary>The native CAD runtime cannot load in this environment (not a geometry verdict).</summary>
    EnvironmentFailed,

    // Process-isolation outcomes (parent-side). NONE of these are geometry verdicts: they
    // say the measurement never happened or its result is unusable — never that the part's
    // geometry is invalid, and none of them may yield a group-ready definition.

    /// <summary>The isolated worker process exited abnormally (crash/AV/unhandled fault) — not a geometry verdict.</summary>
    WorkerCrashed,

    /// <summary>The isolated worker exceeded the configured timeout and was terminated (tree) — not a geometry verdict.</summary>
    WorkerTimeout,

    /// <summary>The isolated worker was cancelled by the caller and was terminated (tree) — not a geometry verdict.</summary>
    WorkerCancelled,

    /// <summary>The worker response failed protocol validation (version/correlation/ids/size/shape) — unusable, not a geometry verdict.</summary>
    ProtocolFailed,

    /// <summary>The worker process could not be started at all (missing binary, OS refusal) — not a geometry verdict.</summary>
    WorkerStartFailed,
}

/// <summary>
/// CAD measurement → domain decimal conversion policy. CAD measurements arrive as IEEE
/// doubles; the domain carries decimal section dimensions so the product's fixed 0.05 mm
/// rule compares exactly. Conversion rounds half-away-from-zero to 1e-6 mm — a documented
/// quantum (five orders of magnitude finer than the 0.05 mm screening tolerance:
/// 0.05 / 1e-6 = 50,000, so conversion can move a value by at most 1/50,000 of the screen,
/// and only in the last digit). The raw doubles are always retained in the observation evidence, so a
/// conversion can never SILENTLY change an exactly-on-boundary comparison: the raw values
/// are reviewable alongside every converted value.
/// </summary>
public static class DomainValue
{
    public const int MillimeterDecimals = 6;
    public const double QuantumMm = 0.000001;

    public static decimal FromMillimeters(double rawMm) =>
        decimal.Round((decimal)rawMm, MillimeterDecimals, MidpointRounding.AwayFromZero);
}

/// <summary>One end of a real part: kind plus the geometric evidence behind it.</summary>
/// <param name="Kind">"SQUARE" | "MITER" | "COMPLEX" | "REVIEW_REQUIRED".</param>
/// <param name="NormalAngleDeg">Normal-vs-stock-axis degrees; set for MITER only.</param>
/// <param name="Regions">Per distinct plane cluster (normal angle, summed face area) — complex ends.</param>
/// <param name="Note">Review evidence.</param>
/// <param name="PlaneNormalX">Winning cut-plane unit normal (the largest-area face of the winning
/// cluster). Zero when the end is complex/review — several or no planes fit one scalar plane.</param>
/// <param name="PlaneNormalY">See <paramref name="PlaneNormalX"/>.</param>
/// <param name="PlaneNormalZ">See <paramref name="PlaneNormalX"/>.</param>
/// <param name="PlaneOffsetMm">Plane offset <c>d</c> in <c>n·x = d</c> (mm, absolute station frame —
/// the normal and the offset are one object; a flipped normal carries a flipped offset).</param>
/// <param name="ProfileMm">360 axial samples of the end surface relative to the end's datum
/// (tMin for A, tMax for B), in the section's θ basis. Empty unless <paramref name="ProfileKind"/>
/// is "PLANAR".</param>
/// <param name="ProfileKind">"CONSTANT" (square end, profile is the datum plane) |
/// "PLANAR" (solved from the cut plane and the measured contour) | "UNMEASURED" (complex, cope,
/// review, or no trustworthy section contour — never faked).</param>
public sealed record EndObservation(
    string Kind,
    double? NormalAngleDeg,
    ImmutableArray<CutFaceRegion> Regions,
    string Note,
    double PlaneNormalX = 0, double PlaneNormalY = 0, double PlaneNormalZ = 0,
    double PlaneOffsetMm = 0,
    ImmutableArray<double> ProfileMm = default,
    string ProfileKind = "UNMEASURED");

/// <summary>Measured section at one station, with the raw ray-scan evidence.</summary>
/// <param name="Family">"SQUARE" | "RECT" | "ROUND" (sigma recognition is deferred — no fixture exists).</param>
/// <param name="D1Mm">As-measured extent along the first profile axis (support width).</param>
/// <param name="D2Mm">As-measured extent along the perpendicular axis.</param>
/// <param name="Wall1Mm">Wall thickness derived on the first axis.</param>
/// <param name="Wall2Mm">Wall thickness derived on the second axis.</param>
/// <param name="ProfileAngleDeg">Profile-axis angle in the section plane (measurement gauge).</param>
/// <param name="OuterWidths">360-ray outer support widths (contour evidence).</param>
/// <param name="InnerWidths">360-ray inner support widths (contour evidence).</param>
/// <param name="StationMm">Absolute station along the stock axis where this was sampled.</param>
public sealed record SectionObservation(
    string Family,
    double D1Mm,
    double D2Mm,
    double Wall1Mm,
    double Wall2Mm,
    double ProfileAngleDeg,
    double[] OuterWidths,
    double[] InnerWidths,
    double StationMm);

/// <summary>
/// Contour-equivalence evidence for one part. The identity is present ONLY when this part's
/// own section was measurable and prismatic (see ContourEvidence); null means "not
/// established" and the part must go to review instead of grouping. Pairwise equivalence
/// between two identities is decided later by ContourEquivalence (closed) or
/// OpenContourEquivalence (open) — never by comparing these records, and never by
/// batch-scoped membership.
///
/// <para><b>Exactly one identity slot is ever filled.</b> <see cref="Identity"/> carries a closed
/// tube's support-width profile; <see cref="OpenIdentity"/> carries an open profile's measured
/// outline. A rotated open part is the same part (the user's locked rule: 180° of a channel IS the
/// channel), so the open rule searches that one pose; it does no reflection search, because on these
/// achiral profiles a reflection is indistinguishable from a rotation. An open section has no bore, so a <see cref="ContourIdentity"/> cannot be minted for one
/// (its constructor demands equal-length outer and inner arrays) and <see cref="Identity"/> is null
/// there; a closed section never fills <see cref="OpenIdentity"/>. The two are different kinds of
/// measurement, and <see cref="Domain.ContourProof.TryCreate"/> is where the pairing is enforced when
/// the domain definition is built.</para>
/// </summary>
public sealed record ContourEvidenceRecord(
    ContourIdentity? Identity,
    string Reason,
    string CanonicalForm)
{
    /// <summary>
    /// The measured OPEN profile outline identity, when this part has one. Null for a closed section
    /// and for any part whose contour was not established. Init-only so every existing construction
    /// site keeps its arity and a closed part cannot acquire an open identity by accident.
    /// </summary>
    public OpenContourIdentity? OpenIdentity { get; init; }
}

/// <summary>
/// A measured OPEN profile (channel or angle) as it crosses the process boundary.
///
/// <para><b>Why this is not four more fields on <see cref="SectionObservation"/>.</b> That record's
/// <c>D1Mm/D2Mm/Wall1Mm/Wall2Mm</c> are tube semantics — two walls around a void — and it is validated
/// as such: every field strictly positive, and both support-width arrays exactly 360 samples. An open
/// section has no bore, so it has no wall and no inner width, and a payload claiming either is lying.
/// Carrying it here keeps that invariant intact instead of making four fields nullable for every part in
/// the system.</para>
///
/// <para><b>Deliberately WPF-free and Geometry-free.</b> This assembly references the domain only, so the
/// child process can stamp an open section without touching a UI type — the same reason
/// <see cref="PreviewPalette"/> lives here.</para>
/// </summary>
public sealed record OpenSectionObservation(
    /// <summary>"CHANNEL" | "ANGLE" | "IBEAM" — the open-profile family vocabulary.</summary>
    string Family,
    /// <summary>Overall extent along the profile's long axis, mm (a channel's mouth, an angle's leg).</summary>
    double HeightMm,
    /// <summary>Overall extent along the short axis, mm.</summary>
    double WidthMm,
    /// <summary>Web thickness, mm. <b>Absent for an angle</b>, which has no web at all.</summary>
    double? WebThicknessMm,
    /// <summary>Flange (or leg) thickness at mid-depth, mm. Real flanges are drafted — see the taper.</summary>
    double FlangeThicknessMm,
    /// <summary>Measured draft of the flange/leg faces away from parallel, degrees.</summary>
    double TaperDeg,
    /// <summary>The clear span the profile presents, mm.</summary>
    double ClearSpanMm,
    /// <summary>
    /// 360-ray OUTER support widths, same convention as <see cref="SectionObservation.OuterWidths"/>.
    /// Outer only: an open section has no bore, so there is no inner profile and this record carries none.
    /// <b>Legitimately EMPTY for a real open profile</b>: the support profile casts rays from the
    /// outline's AREA CENTROID, which for a channel sits in the mouth cavity and for an angle in the
    /// notch — OUTSIDE the steel — so a ray finds no boundary. Measured on both real fixtures: 0
    /// samples, not 360. It is evidence only and is NEVER the open identity basis (a channel and its
    /// bounding rectangle have identical width profiles — measured difference 0.000 mm).
    /// </summary>
    double[] OuterWidths,
    /// <summary>Absolute station along the stock axis where this was sampled, mm.</summary>
    double StationMm)
{
    /// <summary>
    /// The measured contour outline, in the section frame, mm — one closed ring WITHOUT a duplicated
    /// final point.
    ///
    /// <para><b>This is the open profile's identity basis.</b> <see cref="OpenContourIdentity"/>
    /// normalises it (CCW, area centroid at the origin, 360 equal-arc samples anchored at the extremal
    /// +X vertex for its VALUE, plus the centred loop's own vertices as <c>OverlayMm</c> for the
    /// pairwise rule) and <see cref="OpenContourEquivalence"/> compares the overlay by a symmetric
    /// point-to-polyline Hausdorff distance over the two poses — as drawn and rotated 180°.
    /// The outline is the only basis that can see the mouth: the width profile cannot (see
    /// <see cref="OuterWidths"/>).</para>
    ///
    /// <para>Empty means "not measured": no open identity can be issued and the part must go to
    /// review rather than acquire a fabricated section. Init-only so every existing construction site
    /// keeps its arity.</para>
    /// </summary>
    public ImmutableArray<(double X, double Y)> LoopMm { get; init; } =
        ImmutableArray<(double X, double Y)>.Empty;
}

/// <summary>Everything measured from one real file, with review evidence.</summary>
public sealed record PartObservation(
    string SourcePath,
    string Format,
    RecognitionStatus Status,
    string? FailureReason,
    SectionObservation? Section,
    EndObservation? EndA,
    EndObservation? EndB,
    /// <summary>False when the sampled section is not prismatic between stations — contour equivalence can then never be established.</summary>
    bool ContourSampleValid,
    ContourEvidenceRecord? Contour,
    double? LengthMm,
    ImmutableArray<string> Evidence)
{
    /// <summary>
    /// The measured open profile, when this part has one. Exactly one of this and <see cref="Section"/> is
    /// ever non-null: they are different kinds of measurement, not two views of the same one.
    ///
    /// <para>Added as an init-only member rather than a constructor parameter so every existing
    /// construction site — including the two dozen in the test suites — keeps its current arity, and so a
    /// closed tube literally cannot carry a well-formed open measurement by accident: both set is rejected
    /// by <see cref="HasExactlyOneSectionKind"/>.</para>
    /// </summary>
    public OpenSectionObservation? OpenSection { get; init; }

    /// <summary>
    /// Measured uninterrupted clean raw-stock span inward from EndA (<c>tMin</c>), mm.
    /// <c>0</c> when EndA is not a clean square end; <c>null</c> when unmeasured (fail-closed).
    /// </summary>
    public double? LeftEndCleanSpanMm { get; init; }

    /// <summary>
    /// Measured uninterrupted clean raw-stock span inward from EndB (<c>tMax</c>), mm.
    /// <c>0</c> when EndB is not a clean square end; <c>null</c> when unmeasured (fail-closed).
    /// </summary>
    public double? RightEndCleanSpanMm { get; init; }

    /// <summary>True when this observation carries one section kind and not the other.</summary>
    public bool HasExactlyOneSectionKind => (Section is null) ^ (OpenSection is null);
}

/// <summary>The mapping outcome: a domain definition when provable, otherwise a review reason.</summary>
public sealed record RecognitionOutcome(
    PartObservation Observation,
    ImportedPartDefinition? Definition,
    string? ReviewReason)
{
    public bool IsReview => Definition is null || ReviewReason is not null;
}
