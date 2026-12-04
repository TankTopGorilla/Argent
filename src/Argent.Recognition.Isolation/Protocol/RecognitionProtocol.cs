using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Argent.Recognition.Isolation.Protocol;

/// <summary>
/// The shared contract for the process-isolated recognition wire: the version string, the
/// deterministic <c>System.Text.Json</c> options both ends must use, and the documented size
/// limits. Both the worker (child) and the parent serialize/parse with <see cref="SharedOptions"/>,
/// so a message written by one end parses on the other.
/// </summary>
public static class RecognitionProtocol
{
    /// <summary>
    /// Wire contract version. The worker stamps this on its response; the parent rejects any
    /// response whose <see cref="RecognitionResponse.ProtocolVersion"/> differs (a
    /// <see cref="ProtocolViolationCode.VersionMismatch"/>). Bump this whenever the shape or
    /// semantics of the DTOs change.
    ///
    /// <para><b>v2</b> added <see cref="OpenSectionWireDto.LoopMm"/> — the measured open-profile
    /// outline. A v1 worker does not send it, so an open part from a stale worker would arrive with no
    /// identity basis; rejecting the version makes that a loud protocol failure instead of a part that
    /// silently cannot group.</para>
    /// </summary>
    public const string ProtocolVersion = "argent-recognition-v2";

    /// <summary>
    /// Max response size in bytes. Justification: a response carries two 360-double support-width
    /// arrays per part plus evidence strings. Two arrays of 360 doubles serialize to roughly
    /// 7 KB; allowing a few hundred parts (a typical batch) plus generous evidence buffers leaves
    /// ~2 MB of headroom before the limit bites. 2 MB is also small enough to catch a runaway /
    /// stderr-flooding worker quickly rather than waiting for it to exhaust memory.
    /// </summary>
    public const int MaxResponseBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Max request size in bytes. Justification: a request carries only ids, names and paths —
    /// no arrays — so it is tiny. 256 KB tolerates very large batches of parts with room to spare.
    /// </summary>
    public const int MaxRequestBytes = 256 * 1024;

    /// <summary>
    /// Sample-count requirement for the support-width arrays: the current producer's ray
    /// scan emits exactly 360 samples (one per degree), so a response carrying any other
    /// count — including empty arrays — is structurally invalid. This is the wire contract
    /// of the supported producer, not a geometric tolerance.
    /// </summary>
    public const int ContourSampleCount = 360;

    /// <summary>
    /// The one serialization option set both ends use. <b>Shared by the worker and the parent:</b>
    /// the worker serializes with these options and the parent parses with them, so the round-trip
    /// is lossless and deterministic.
    /// <para>
    /// <see cref="JsonSerializerOptions.WriteIndented"/> is <c>false</c>: compact JSON keeps the
    /// response near its size limit and is unambiguous. <see cref="JsonSerializerOptions.Indented"/>
    /// would roughly triple the bytes for no machine benefit.
    /// </para>
    /// <para>
    /// <para><see cref="JsonSerializerOptions.NumberHandling"/> is
    /// <see cref="JsonNumberHandling.AllowNamedFloatingPointLiterals"/>: a misbehaving worker
    /// that emits <c>NaN</c>/<c>Infinity</c> still parses, so the validator's finite-value check
    /// reports it precisely as <see cref="ProtocolViolationCode.InvalidSectionPayload"/> instead
    /// of lumping it into "unparseable JSON". A well-behaved worker never produces these values
    /// (they are always rejected downstream), so they never appear on a healthy wire.</para>
    /// </para>
    /// </summary>
    public static readonly JsonSerializerOptions SharedOptions = new()
    {
        WriteIndented = false,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        // Deterministic ordering: records serialize in declaration order, so both ends see the
        // same key order regardless of runtime.
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The canonical-form prefix — aliased from the Domain type's own constant
    /// (same assembly family, internal visibility) so a wire-rejection rule can never drift
    /// from the format it rejects. The wire must never carry this.</summary>
    public const string CanonicalFormPrefix = Argent.Domain.ContourIdentity.ValuePrefix;

    /// <summary>The default message for each structural violation, so both ends share wording.</summary>
    public static string MessageFor(ProtocolViolationCode code) => code switch
    {
        ProtocolViolationCode.EmptyResponse => "Response was empty (no bytes received from the worker).",
        ProtocolViolationCode.ResponseOversized => $"Response exceeded MaxResponseBytes ({MaxResponseBytes}).",
        ProtocolViolationCode.UnparseableJson => "Response was not valid JSON.",
        ProtocolViolationCode.TruncatedJson => "Response JSON was truncated (partial write or worker killed mid-write).",
        ProtocolViolationCode.VersionMismatch => $"Protocol version mismatch: expected '{ProtocolVersion}'.",
        ProtocolViolationCode.RequestIdMismatch => "Correlation id did not match the expected request id.",
        ProtocolViolationCode.MissingInputIds => "One or more expected input ids produced no result.",
        ProtocolViolationCode.UnexpectedInputIds => "A result carried an input id that was not requested.",
        ProtocolViolationCode.DuplicateInputIds => "An input id appeared in more than one result.",
        ProtocolViolationCode.UnparseableStatus => "The status value was not a recognized RecognitionStatus.",
        ProtocolViolationCode.InvalidSectionPayload => "Section payload is structurally invalid (mismatched lengths, non-finite or non-positive widths).",
        ProtocolViolationCode.InvalidEndPayload => "End payload is structurally invalid (bad cut-face angle or non-positive area).",
        ProtocolViolationCode.IdentityOnWire => "A worker-authored field carried a canonical-form identity string; the wire transports evidence only.",
        ProtocolViolationCode.UnsupportedSectionFamily => "Section family is not one of SQUARE | RECT | ROUND.",
        ProtocolViolationCode.UnsupportedEndKind => "End kind is not one of SQUARE | MITER | COMPLEX | REVIEW_REQUIRED.",
        ProtocolViolationCode.IncoherentStatusPayload => "Payload contradicts its status (measurements on a non-observed result).",
        ProtocolViolationCode.InvalidLengthPayload => "Measured length must be finite and strictly positive when present.",
        _ => "Unknown protocol violation.",
    };
}
