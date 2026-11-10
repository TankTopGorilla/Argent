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
/// between two identities is decided later by ContourEquivalence — never by comparing
/// these records, and never by batch-scoped membership.
/// </summary>
public sealed record ContourEvidenceRecord(
    ContourIdentity? Identity,
    string Reason,
    string CanonicalForm);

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
    ImmutableArray<string> Evidence);

/// <summary>The mapping outcome: a domain definition when provable, otherwise a review reason.</summary>
public sealed record RecognitionOutcome(
    PartObservation Observation,
    ImportedPartDefinition? Definition,
    string? ReviewReason)
{
    public bool IsReview => Definition is null || ReviewReason is not null;
}
