using System.Collections.Immutable;

namespace TPNA_V2.Recognition.Isolation.Protocol;

/// <summary>
/// Wire request (parent → child): ask the isolated worker to recognize the given parts.
///
/// <para><b>Primitives-only boundary.</b> Every field here is a primitive (string/int/double/bool),
/// an array of primitives, or a nested plain DTO of this same namespace. There is deliberately
/// <b>no</b> reference to any <c>TPNA_V2.Domain</c> type, no polymorphic serialization and —
/// critically — no <see cref="ContourIdentity"/> and no identity/“verified” string anywhere in
/// the graph. The parent mints identity from the profile arrays it receives; the wire never
/// carries a value that could be mistaken for one.</para>
/// </summary>
public sealed record RecognitionRequest(
    /// <summary>Wire contract version (see <see cref="RecognitionProtocol.ProtocolVersion"/>).</summary>
    string ProtocolVersion,
    /// <summary>Correlation id: echoed back verbatim in the response so the parent can match them.</summary>
    string CorrelationId,
    /// <summary>One entry per requested part.</summary>
    PartRequestInput[] Inputs);

/// <summary>A single part the worker is asked to recognize. Mirrors the parent-owned inputs.</summary>
public sealed record PartRequestInput(
    /// <summary>Parent-defined part-definition id (never derived from file order or names).</summary>
    string PartDefinitionId,
    /// <summary>Human-readable part name.</summary>
    string Name,
    /// <summary>Absolute path to the source STEP/IGES file the worker must measure.</summary>
    string SourcePath);

/// <summary>
/// Wire response (child → parent): the worker's per-part results.
///
/// <para><b>Primitives-only boundary.</b> Same rule as <see cref="RecognitionRequest"/> — primitives,
/// arrays of primitives and plain nested DTOs only. The response carries the measured profile
/// arrays (<see cref="PartRecognitionResult.Section"/>) but <b>never</b> a <see cref="ContourIdentity"/>
/// or its <c>cray1:</c> canonical form: the parent derives identity from those arrays itself.</para>
/// </summary>
public sealed record RecognitionResponse(
    /// <summary>Wire contract version the worker serialized with.</summary>
    string ProtocolVersion,
    /// <summary>Correlation id echoed from the matching request.</summary>
    string CorrelationId,
    /// <summary>One result per requested input, keyed by <see cref="PartRecognitionResult.PartDefinitionId"/>.</summary>
    PartRecognitionResult[] Results);

/// <summary>
/// Per-part outcome on the wire. Field semantics mirror
/// <see cref="PartObservation"/> but with primitive types: <see cref="Status"/> is the
/// <see cref="RecognitionStatus"/> name as a string (validated structurally, never trusted as a
/// geometry verdict), and the measured section carries the raw support-width arrays the parent
/// needs to mint identity.
/// </summary>
public sealed record PartRecognitionResult(
    /// <summary>Parent-defined part-definition id; must match an expected input id.</summary>
    string PartDefinitionId,
    string Name,
    string SourcePath,
    /// <summary>The <see cref="RecognitionStatus"/> name (e.g. "Observed", "WorkerCrashed") as a string.</summary>
    string Status,
    /// <summary>Human-readable failure evidence when <see cref="Status"/> is not <c>Observed</c>.</summary>
    string? FailureReason,
    /// <summary>Source format, e.g. "STEP" or "IGES".</summary>
    string? Format,
    /// <summary>Measured length along the stock axis, in mm, when known.</summary>
    double? LengthMm,
    /// <summary>Measured section, present only when the part was observed.</summary>
    SectionWireDto? Section,
    /// <summary>End at the minimum station, when measured.</summary>
    EndWireDto? EndA,
    /// <summary>End at the maximum station, when measured.</summary>
    EndWireDto? EndB,
    /// <summary>False when the sampled section is not prismatic between stations — contour equivalence can then never be established.</summary>
    bool ContourSampleValid,
    /// <summary>Raw ray-scan / review evidence strings, retained verbatim.</summary>
    string[] Evidence)
{
    /// <summary>
    /// The measured OPEN profile, when this part has one. Exactly one of this and <see cref="Section"/> is
    /// non-null — they are different kinds of measurement, not two views of one.
    ///
    /// <para>Init-only so every existing construction site keeps its arity, and so the wire cannot carry a
    /// closed section and an open section on the same part by accident.</para>
    /// </summary>
    public OpenSectionWireDto? OpenSection { get; init; }

    /// <summary>
    /// Measured uninterrupted clean raw-stock span inward from EndA (<c>tMin</c>), mm.
    /// Null when unmeasured (older payload or measurement unavailable — fail-closed).
    /// </summary>
    public double? LeftEndCleanSpanMm { get; init; }

    /// <summary>
    /// Measured uninterrupted clean raw-stock span inward from EndB (<c>tMax</c>), mm.
    /// Null when unmeasured (older payload or measurement unavailable — fail-closed).
    /// </summary>
    public double? RightEndCleanSpanMm { get; init; }
}

/// <summary>Measured section at one station, primitive form of <see cref="SectionObservation"/>.</summary>
public sealed record SectionWireDto(
    /// <summary>"SQUARE" | "RECT" | "ROUND".</summary>
    string Family,
    /// <summary>As-measured extent along the first profile axis (support width), mm.</summary>
    double D1Mm,
    double D2Mm,
    double Wall1Mm,
    double Wall2Mm,
    /// <summary>Profile-axis angle in the section plane (measurement gauge), degrees.</summary>
    double ProfileAngleDeg,
    /// <summary>360-ray outer support widths (contour evidence), mm.</summary>
    double[] OuterWidths,
    /// <summary>360-ray inner support widths (contour evidence), mm.</summary>
    double[] InnerWidths,
    /// <summary>Absolute station along the stock axis where this was sampled, mm.</summary>
    double StationMm);

/// <summary>
/// A measured OPEN profile (channel or angle) on the wire. Carries OUTER support widths only and no wall.
///
/// <para>It is a separate DTO rather than nullable fields on <see cref="SectionWireDto"/> because that
/// record's contract is "a bore exists": both width arrays are required to be exactly 360 samples, and
/// <c>Wall1Mm</c>/<c>Wall2Mm</c> are required to be strictly positive. An open section satisfies none of
/// that, and relaxing those fields would let a malformed tube payload through as well.</para>
/// </summary>
public sealed record OpenSectionWireDto(
    /// <summary>"CHANNEL" | "ANGLE" | "IBEAM".</summary>
    string Family,
    double HeightMm,
    double WidthMm,
    /// <summary>Web thickness, mm. Absent for an angle, which has no web.</summary>
    double? WebThicknessMm,
    double FlangeThicknessMm,
    double TaperDeg,
    double ClearSpanMm,
    /// <summary>360-ray OUTER support widths, mm. Never accompanied by inner widths — there is no bore.</summary>
    double[] OuterWidths,
    double StationMm,
    /// <summary>
    /// The measured contour outline, FLAT: <c>[x0, y0, x1, y1, …]</c> in the section frame, mm — one
    /// closed ring without a duplicated final point.
    ///
    /// <para><b>Why the raw measured loop and not the 360-outline basis.</b> The 360 resampled outline
    /// is DERIVED, and re-normalising it is not idempotent: measured on the real fixtures, feeding an
    /// identity's own <c>OutlineMm</c> back through
    /// <see cref="Domain.OpenContourIdentity.TryCreate"/> moves points by up to 0.1467 mm (C80x8) and
    /// 0.2091 mm (L110x110x9) — above the 0.1 mm rule — so a parent rebuilding from a 360 basis would
    /// mint an identity that compares <c>Different</c> from the child's own. The RAW loop round-trips
    /// bit-exactly (measured: byte-identical value, <c>Equivalent</c>), so each end derives the same
    /// basis from the same evidence.</para>
    ///
    /// <para><b>Still evidence, never identity.</b> It is coordinates, not a canonical form: the
    /// parent mints the identity through the domain's one authorised factory, exactly as it does for a
    /// closed section's width arrays. <see cref="RecognitionProtocol.CanonicalFormPrefix"/> may not
    /// appear anywhere in it.</para>
    /// </summary>
    double[]? LoopMm = null);

/// <summary>One end of a part, primitive form of <see cref="EndObservation"/>.</summary>
/// <param name="Kind">"SQUARE" | "MITER" | "COMPLEX" | "REVIEW_REQUIRED".</param>
/// <param name="NormalAngleDeg">Normal-vs-axis degrees; set for MITER only.</param>
/// <param name="Regions">Per distinct plane cluster (complex ends).</param>
/// <param name="Note">Review evidence.</param>
/// <param name="PlaneNormalX">Winning cut-plane unit normal (zero when no single plane applies).</param>
/// <param name="PlaneNormalY">See <paramref name="PlaneNormalX"/>.</param>
/// <param name="PlaneNormalZ">See <paramref name="PlaneNormalX"/>.</param>
/// <param name="PlaneOffsetMm">Plane offset <c>d</c> in <c>n·x = d</c>, mm.</param>
/// <param name="ProfileMm">360 axial samples relative to the end's datum, in the section's θ
/// basis; empty unless <paramref name="ProfileKind"/> is "PLANAR".</param>
/// <param name="ProfileKind">"CONSTANT" | "PLANAR" | "UNMEASURED".</param>
/// <remarks>
/// The trailing parameters are OPTIONAL so older payloads (no plane, no profile) keep
/// deserializing: a missing property is not a protocol failure, it is "profile not measured".
/// </remarks>
public sealed record EndWireDto(
    /// <summary>"SQUARE" | "MITER" | "COMPLEX" | "REVIEW_REQUIRED".</summary>
    string Kind,
    /// <summary>Normal-vs-axis degrees; set for MITER only.</summary>
    double? NormalAngleDeg,
    /// <summary>Per distinct plane cluster (complex ends).</summary>
    CutFaceRegionWireDto[] Regions,
    /// <summary>Review evidence.</summary>
    string Note,
    double PlaneNormalX = 0,
    double PlaneNormalY = 0,
    double PlaneNormalZ = 0,
    double PlaneOffsetMm = 0,
    double[]? ProfileMm = null,
    string ProfileKind = "UNMEASURED");

/// <summary>One planar region of a complex end (area in mm², normal-vs-axis angle), primitive form.</summary>
public sealed record CutFaceRegionWireDto(
    /// <summary>Normal-vs-axis angle, degrees, in [0°, 90°).</summary>
    double NormalAngleDeg,
    /// <summary>Summed face area, mm², strictly positive.</summary>
    double AreaMm2);

/// <summary>
/// A single protocol violation found by the validator. Structural only: it says the wire
/// payload is unusable, never that a part's geometry is invalid.
/// </summary>
public sealed record ProtocolViolation(ProtocolViolationCode Code, string Message);

/// <summary>Codes for the structural failure kinds the validator rejects. Each maps to exactly
/// one failure class the parent/worker/test agents must handle.</summary>
public enum ProtocolViolationCode
{
    /// <summary>The response was empty (no bytes at all).</summary>
    EmptyResponse,

    /// <summary>The response exceeded <see cref="RecognitionProtocol.MaxResponseBytes"/>.</summary>
    ResponseOversized,

    /// <summary>The response could not be parsed as JSON at all.</summary>
    UnparseableJson,

    /// <summary>The JSON was truncated mid-document (partial write / killed worker).</summary>
    TruncatedJson,

    /// <summary><see cref="RecognitionResponse.ProtocolVersion"/> did not match the contract version.</summary>
    VersionMismatch,

    /// <summary><see cref="RecognitionResponse.CorrelationId"/> did not match the expected request id.</summary>
    RequestIdMismatch,

    /// <summary>An expected input id produced no result.</summary>
    MissingInputIds,

    /// <summary>A result carried an input id that was not requested.</summary>
    UnexpectedInputIds,

    /// <summary>An input id appeared in more than one result.</summary>
    DuplicateInputIds,

    /// <summary><see cref="PartRecognitionResult.Status"/> was not a parseable <see cref="RecognitionStatus"/>.</summary>
    UnparseableStatus,

    /// <summary>Section payload is structurally invalid (lengths mismatch, non-finite, non-positive widths).</summary>
    InvalidSectionPayload,

    /// <summary>End payload is structurally invalid (a cut-face region has a bad angle or non-positive area).</summary>
    InvalidEndPayload,

    /// <summary>A worker-authored field carried a canonical-form identity string — the wire
    /// transports measured evidence only; identity is minted parent-side.</summary>
    IdentityOnWire,

    /// <summary>The section family is not one of the supported contracts (SQUARE | RECT | ROUND).</summary>
    UnsupportedSectionFamily,

    /// <summary>The end kind is not one of the supported contracts (SQUARE | MITER | COMPLEX | REVIEW_REQUIRED).</summary>
    UnsupportedEndKind,

    /// <summary>The payload contradicts its status (e.g. a non-observed result carrying
    /// section/end measurements, a length, or a valid contour-sample flag).</summary>
    IncoherentStatusPayload,

    /// <summary>The optional measured length is present but not finite and strictly positive.</summary>
    InvalidLengthPayload,
}

/// <summary>
/// The validator's verdict: <see cref="IsSuccess"/> or a non-empty <see cref="Failures"/> list.
/// The failure list is intentionally exhaustive — the parent treats any failure as fail-closed
/// (no domain object is constructed from an unvalidated response).
/// </summary>
public sealed record ProtocolValidationResult(bool IsSuccess, ImmutableArray<ProtocolViolation> Failures)
{
    /// <summary>A clean, structurally-valid response.</summary>
    public static ProtocolValidationResult Success => new(true, ImmutableArray<ProtocolViolation>.Empty);

    /// <summary>Build a single-failure verdict for the given code.</summary>
    public static ProtocolValidationResult Fail(ProtocolViolationCode code) =>
        new(false, ImmutableArray.Create(new ProtocolViolation(code, RecognitionProtocol.MessageFor(code))));
}
