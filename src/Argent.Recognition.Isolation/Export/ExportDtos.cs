namespace Argent.Recognition.Isolation.Export;

/// <summary>
/// The shared contract for the process-isolated EXPORT wire: version string, size limits and
/// the two stock statuses. Serialization reuses
/// <see cref="Protocol.RecognitionProtocol.SharedOptions"/>, so a message written by one end
/// parses on the other.
///
/// <para><b>Primitives only.</b> No geometry type, no path object and no domain identity ever
/// crosses this boundary — the parent can validate and route an export response without
/// loading the CAD runtime, and the worker's file paths are only names the parent checks for
/// containment against the requested output directory.</para>
/// </summary>
public static class ExportProtocol
{
    /// <summary>Wire contract version. Bump whenever the DTO shape or its semantics change.</summary>
    /// <remarks>v2 adds <see cref="ExportRequest.EmitPreviewMesh"/> and the preview mesh file.</remarks>
    public const string ProtocolVersion = "argent-export-v2";

    /// <summary>
    /// Max request size: a request carries one entry per placement (id, source path, two
    /// decimals). 2 MB tolerates a very large multi-stock job while still failing a runaway
    /// or corrupt request quickly.
    /// </summary>
    public const int MaxRequestBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Max response size: one small result record per stock (status, path, counts, bbox,
    /// warnings) — a few hundred bytes per stock. 1 MB leaves room for thousands of stocks
    /// plus generous warning lists.
    /// </summary>
    public const int MaxResponseBytes = 1 * 1024 * 1024;

    /// <summary>Status of a stock whose STEP file was verified to contain every placement.</summary>
    public const string WrittenStatus = "Written";

    /// <summary>Status of a stock that produced no usable file (fail-closed).</summary>
    public const string FailedStatus = "Failed";

    /// <summary>Default canonical stock frame: axis +X, origin at bar start (x in [0, L]).</summary>
    public const string FramePlusXStart = "plus-x-start";

    /// <summary>Chuck-at-origin stock frame: axis +X, shifted by -stockLengthMm (x in [-L, 0]).</summary>
    public const string FramePlusXEnd = "plus-x-end";

    /// <summary>Vertical/Z-axis CAM frame: rigid +90° rotation around -Y mapping (x, y, z) -> (-z, y, x) so bar runs along +Z from 0 to L.</summary>
    public const string FramePlusZStart = "plus-z-start";

    /// <summary>True when <paramref name="frameConvention"/> is null (default canonical) or one of the known CAM frame constants.</summary>
    public static bool IsKnownFrameConvention(string? frameConvention) =>
        frameConvention is null
        || string.Equals(frameConvention, FramePlusXStart, StringComparison.Ordinal)
        || string.Equals(frameConvention, FramePlusXEnd, StringComparison.Ordinal)
        || string.Equals(frameConvention, FramePlusZStart, StringComparison.Ordinal);
}

/// <summary>
/// One export exchange: the requested stocks and the directory their STEP files must land in.
/// <para><see cref="EmitPreviewMesh"/> asks the worker to also write <c>preview.json</c> beside the
/// stock files (see <see cref="PreviewMeshFormat"/>). It is last and defaulted so a request written
/// before the preview existed still parses — and still means "no mesh", which is what a bench run
/// wants.</para>
/// <para><see cref="FrameConvention"/> selects the exported STEP coordinate convention (null or
/// <see cref="ExportProtocol.FramePlusXStart"/> for the canonical bar frame).</para>
/// </summary>
public sealed record ExportRequest(
    string ProtocolVersion,
    string CorrelationId,
    string OutputDirectory,
    ExportStockDto[] Stocks,
    bool EmitPreviewMesh = false,
    string? FrameConvention = null);

/// <summary>One stock to write: its stable index/job id, the stock length the plan assumed, and its placements.</summary>
public sealed record ExportStockDto(int Index, string JobId, double StockLengthMm, ExportItemDto[] Items);

/// <summary>
/// One placement: the part instance, its source CAD file, its absolute stock station, the
/// planned length (the cutting-list expectation the measured solid must agree with), whether the
/// part is flipped 180° about stock +Z, any verified miter common-cut overlap allowed on the
/// boundary before this placement, and any axial roll angle (degrees) applied about stock +X.
/// </summary>
public sealed record ExportItemDto(
    string InstanceId,
    string SourcePath,
    double StartMm,
    double ExpectedLengthMm,
    bool IsReversed = false,
    double AllowedOverlapBeforeMm = 0,
    double RollDegrees = 0);

/// <summary>The worker's answer: exactly one result per requested stock, plus the echoed correlation id.</summary>
public sealed record ExportResponse(string ProtocolVersion, string CorrelationId, ExportStockResultDto[] Results);

/// <summary>
/// One stock outcome. <see cref="Status"/> is <see cref="ExportProtocol.WrittenStatus"/> or
/// <see cref="ExportProtocol.FailedStatus"/>; <see cref="Path"/> and the bbox are only
/// meaningful for a written stock, and a failed stock always carries a reason.
/// </summary>
public sealed record ExportStockResultDto(
    int Index,
    string JobId,
    string Status,
    string? FailureReason,
    string? Path,
    int PlacedCount,
    int SolidCount,
    double BBoxXMin, double BBoxXMax,
    double BBoxYMin, double BBoxYMax,
    double BBoxZMin, double BBoxZMax,
    string[] Warnings);

/// <summary>
/// The export exchange produced no trustworthy result set: the worker crashed, timed out or
/// wrote a response that violates the wire contract. Callers must treat this as a FAILED
/// batch (never as partial success) and must not consume any stock file from the attempt.
/// </summary>
public sealed class ExportProtocolException : Exception
{
    public ExportProtocolException(string message, IReadOnlyList<string> violations)
        : base(violations.Count == 0
            ? message
            : message + " — " + string.Join("; ", violations))
    {
        Violations = violations;
    }

    /// <summary>Every structural violation found, in discovery order (empty when the failure was process-level).</summary>
    public IReadOnlyList<string> Violations { get; }
}
