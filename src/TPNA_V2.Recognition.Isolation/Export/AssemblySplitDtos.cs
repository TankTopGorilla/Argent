namespace TPNA_V2.Recognition.Isolation.Export;

/// <summary>
/// Shared wire contract for the process-isolated multi-body / weldment assembly splitter.
/// Primitives only — no CAD/OCCT types cross the parent-worker boundary.
/// </summary>
public static class AssemblySplitProtocol
{
    /// <summary>Wire contract version for <c>--split-assembly</c>.</summary>
    public const int ProtocolVersion = 1;

    /// <summary>Maximum request payload size in bytes.</summary>
    public const int MaxRequestBytes = 1 * 1024 * 1024;

    /// <summary>Maximum response payload size in bytes.</summary>
    public const int MaxResponseBytes = 2 * 1024 * 1024;
}

/// <summary>One unique solid group written out as a single-solid STEP file.</summary>
public sealed record SplitPartDto(
    string Name,
    string OutputPath,
    int Quantity,
    double VolumeMm3,
    double SurfaceAreaMm2,
    double LengthApproxMm);

/// <summary>Request to split a multi-body STEP/IGES assembly into deduplicated single-solid STEP files.</summary>
public sealed record AssemblySplitRequest(
    int ProtocolVersion,
    string CorrelationId,
    string SourcePath,
    string OutputDirectory);

/// <summary>Worker answer for one assembly split exchange.</summary>
public sealed record AssemblySplitResponse(
    int ProtocolVersion,
    string CorrelationId,
    bool Succeeded,
    int TotalSolids,
    SplitPartDto[] Parts,
    string? FailureReason);
