using Argent.Domain.Toolpath;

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
    /// <remarks>v2 adds <see cref="ExportRequest.EmitPreviewMesh"/>, frame conventions, and optional laser G-code export.</remarks>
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

    /// <summary>Status of a stock whose requested export file(s) were verified on disk.</summary>
    public const string WrittenStatus = "Written";

    /// <summary>Status of a stock that produced no usable file (fail-closed).</summary>
    public const string FailedStatus = "Failed";

    /// <summary>Default canonical stock frame: axis +X, origin at bar start (x in [0, L]).</summary>
    public const string FramePlusXStart = "plus-x-start";

    /// <summary>Chuck-at-origin stock frame: axis +X, shifted by -stockLengthMm (x in [-L, 0]).</summary>
    public const string FramePlusXEnd = "plus-x-end";

    /// <summary>Vertical/Z-axis CAM frame: rigid +90° rotation around -Y mapping (x, y, z) -> (-z, y, x) so bar runs along +Z from 0 to L.</summary>
    public const string FramePlusZStart = "plus-z-start";

    /// <summary>Export STEP (.step) files only (default).</summary>
    public const string FormatStep = LaserExportOptions.FormatStepKey;

    /// <summary>Export Laser G-Code (.nc) + optional toolpath.json only.</summary>
    public const string FormatGCode = LaserExportOptions.FormatGCodeKey;

    /// <summary>Export both STEP (.step) and Laser G-Code (.nc + optional toolpath.json).</summary>
    public const string FormatBoth = LaserExportOptions.FormatBothKey;

    /// <summary>True when <paramref name="frameConvention"/> is null (default canonical) or one of the known CAM frame constants.</summary>
    public static bool IsKnownFrameConvention(string? frameConvention) =>
        frameConvention is null
        || string.Equals(frameConvention, FramePlusXStart, StringComparison.Ordinal)
        || string.Equals(frameConvention, FramePlusXEnd, StringComparison.Ordinal)
        || string.Equals(frameConvention, FramePlusZStart, StringComparison.Ordinal);

    /// <summary>True when <paramref name="format"/> is null (defaults to STEP) or one of the known export format constants.</summary>
    public static bool IsKnownFormat(string? format) =>
        format is null
        || string.Equals(format, FormatStep, StringComparison.Ordinal)
        || string.Equals(format, FormatGCode, StringComparison.Ordinal)
        || string.Equals(format, FormatBoth, StringComparison.Ordinal);

    /// <summary>True when the requested format writes STEP (.step) files.</summary>
    public static bool IncludesStep(string? format) =>
        format is null
        || string.Equals(format, FormatStep, StringComparison.Ordinal)
        || string.Equals(format, FormatBoth, StringComparison.Ordinal);

    /// <summary>True when the requested format writes Laser G-Code (.nc) files.</summary>
    public static bool IncludesGCode(string? format) =>
        string.Equals(format, FormatGCode, StringComparison.Ordinal)
        || string.Equals(format, FormatBoth, StringComparison.Ordinal);
}

/// <summary>Pure-primitive wire DTO carrying laser toolpath &amp; post-processor configuration.</summary>
public sealed record LaserExportConfigDto(
    string PostProcessor = LaserExportOptions.PostGenericIsoKey,
    string Kinematics = LaserExportOptions.Kinematics4AxisKey,
    string RotaryAxis = LaserExportOptions.RotaryAxisCKey,
    double FeedRateMmPerMin = 3000.0,
    double RapidRateMmPerMin = 15000.0,
    double LeadInLengthMm = 2.0,
    double LeadInAngleDeg = 45.0,
    string LeadInShape = LaserExportOptions.LeadShapeLinearKey,
    double LeadOutLengthMm = 1.0,
    double OvercutLengthMm = 0.0,
    int PierceDelayMs = 200,
    double ZSafeMm = 30.0,
    double CutHeightMm = 1.0,
    double MaxBevelAngleDeg = 45.0,
    double KerfMm = 0.0,
    bool EmitToolpathJson = true,
    bool KerfCompensationEnabled = false)
{
    public static LaserExportConfigDto FromDomain(LaserExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new LaserExportConfigDto(
            LaserExportOptions.ToKey(options.PostProcessor),
            LaserExportOptions.ToKey(options.Kinematics),
            LaserExportOptions.ToKey(options.RotaryAxis),
            options.FeedRateMmPerMin,
            options.RapidRateMmPerMin,
            options.LeadInLengthMm,
            options.LeadInAngleDeg,
            LaserExportOptions.ToKey(options.LeadInShape),
            options.LeadOutLengthMm,
            options.OvercutLengthMm,
            options.PierceDelayMs,
            options.ZSafeMm,
            options.CutHeightMm,
            options.MaxBevelAngleDeg,
            options.KerfMm,
            options.EmitToolpathJson,
            options.KerfCompensationEnabled);
    }

    public bool TryToDomain(out LaserExportOptions options, out string? error)
    {
        options = LaserExportOptions.Default;
        if (!LaserExportOptions.TryParsePostProcessor(PostProcessor, out PostProcessorKind post))
        {
            error = $"unknown post-processor '{PostProcessor}'";
            return false;
        }

        if (!LaserExportOptions.TryParseKinematics(Kinematics, out LaserKinematicsMode kin))
        {
            error = $"unknown kinematics mode '{Kinematics}'";
            return false;
        }

        if (!LaserExportOptions.TryParseRotaryAxis(RotaryAxis, out LaserRotaryAxis axis))
        {
            error = $"unknown rotary axis '{RotaryAxis}'";
            return false;
        }

        if (!LaserExportOptions.TryParseLeadShape(LeadInShape, out LeadShape shape))
        {
            error = $"unknown lead-in shape '{LeadInShape}'";
            return false;
        }

        options = new LaserExportOptions(
            PostProcessor: post,
            Kinematics: kin,
            RotaryAxis: axis,
            FeedRateMmPerMin: FeedRateMmPerMin,
            RapidRateMmPerMin: RapidRateMmPerMin,
            LeadInLengthMm: LeadInLengthMm,
            LeadInAngleDeg: LeadInAngleDeg,
            LeadInShape: shape,
            LeadOutLengthMm: LeadOutLengthMm,
            OvercutLengthMm: OvercutLengthMm,
            PierceDelayMs: PierceDelayMs,
            ZSafeMm: ZSafeMm,
            CutHeightMm: CutHeightMm,
            MaxBevelAngleDeg: MaxBevelAngleDeg,
            KerfMm: KerfMm,
            EmitToolpathJson: EmitToolpathJson,
            KerfCompensationEnabled: KerfCompensationEnabled);

        var validationErrors = options.Validate();
        if (!validationErrors.IsEmpty)
        {
            error = string.Join("; ", validationErrors);
            return false;
        }

        error = null;
        return true;
    }
}

/// <summary>Compact per-stock toolpath metrics returned across the export IPC boundary.</summary>
public sealed record ExportToolpathSummaryDto(
    int ContourCount,
    int PierceCount,
    double CutLengthMm,
    double RapidLengthMm,
    double EstimatedTimeSec,
    int CommonCutSavedCount,
    double MaxBevelAngleDeg,
    string PostProcessor,
    string Kinematics,
    string RotaryAxis);

/// <summary>
/// One export exchange: the requested stocks and the directory their output files must land in.
/// <para><see cref="EmitPreviewMesh"/> asks the worker to also write <c>preview.json</c> beside the
/// stock files (see <see cref="PreviewMeshFormat"/>). It is defaulted so older requests still parse.</para>
/// <para><see cref="FrameConvention"/> selects the exported coordinate convention (null or
/// <see cref="ExportProtocol.FramePlusXStart"/> for the canonical bar frame).</para>
/// <para><see cref="Format"/> selects <c>step</c> (default/null), <c>gcode</c>, or <c>both</c>.</para>
/// </summary>
public sealed record ExportRequest(
    string ProtocolVersion,
    string CorrelationId,
    string OutputDirectory,
    ExportStockDto[] Stocks,
    bool EmitPreviewMesh = false,
    string? FrameConvention = null,
    string? Format = null,
    LaserExportConfigDto? Laser = null);

/// <summary>One stock to write: its stable index/job id, the stock length the plan assumed, its placements, and optional bar cutting context.</summary>
public sealed record ExportStockDto(
    int Index,
    string JobId,
    double StockLengthMm,
    ExportItemDto[] Items,
    double StartGapMm = 0,
    double HeadTrimMm = 0,
    double KerfMm = 0,
    double RightClampDeadzoneMm = 0,
    bool AllowClampTailRecovery = false);

/// <summary>
/// One placement: the part instance, its source CAD file, its absolute stock station, the
/// planned length (the cutting-list expectation the measured solid must agree with), whether the
/// part is flipped 180° about stock +Z, any verified miter common-cut overlap allowed on the
/// boundary before this placement, any axial roll angle (degrees) applied about stock +X,
/// optional common-cut left partner instance id, and optional clamp tail-piece flag.
/// </summary>
public sealed record ExportItemDto(
    string InstanceId,
    string SourcePath,
    double StartMm,
    double ExpectedLengthMm,
    bool IsReversed = false,
    double AllowedOverlapBeforeMm = 0,
    double RollDegrees = 0,
    string? CommonCutPartnerId = null,
    bool IsTailPiece = false);

/// <summary>The worker's answer: exactly one result per requested stock, plus the echoed correlation id.</summary>
public sealed record ExportResponse(string ProtocolVersion, string CorrelationId, ExportStockResultDto[] Results);

/// <summary>
/// One stock outcome. <see cref="Status"/> is <see cref="ExportProtocol.WrittenStatus"/> or
/// <see cref="ExportProtocol.FailedStatus"/>; <see cref="Path"/> carries the STEP path when STEP
/// was requested, <see cref="GCodePath"/> and <see cref="ToolpathJsonPath"/> carry the laser
/// G-code deliverables when G-code was requested, and a failed stock always carries a reason.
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
    string[] Warnings,
    string? GCodePath = null,
    string? ToolpathJsonPath = null,
    ExportToolpathSummaryDto? ToolpathSummary = null);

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
