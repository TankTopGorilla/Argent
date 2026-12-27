using System.Collections.Immutable;

namespace Argent.Domain.Toolpath;

/// <summary>Immutable 3D vector/point in millimetres or unit direction.</summary>
public readonly record struct Vec3D(double X, double Y, double Z)
{
    public static Vec3D Zero => new(0, 0, 0);
    public static Vec3D UnitX => new(1, 0, 0);
    public static Vec3D UnitY => new(0, 1, 0);
    public static Vec3D UnitZ => new(0, 0, 1);

    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    public double LengthSquared => (X * X) + (Y * Y) + (Z * Z);

    public double Length => Math.Sqrt(LengthSquared);

    public Vec3D Normalized()
    {
        double len = Length;
        if (!double.IsFinite(len) || len <= 1e-12)
            return Zero;
        return new Vec3D(X / len, Y / len, Z / len);
    }

    public double DistanceTo(Vec3D other) => (this - other).Length;

    public static double Dot(Vec3D a, Vec3D b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    public static Vec3D Cross(Vec3D a, Vec3D b) => new(
        (a.Y * b.Z) - (a.Z * b.Y),
        (a.Z * b.X) - (a.X * b.Z),
        (a.X * b.Y) - (a.Y * b.X));

    public static Vec3D operator +(Vec3D a, Vec3D b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3D operator -(Vec3D a, Vec3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3D operator -(Vec3D a) => new(-a.X, -a.Y, -a.Z);
    public static Vec3D operator *(Vec3D a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vec3D operator *(double s, Vec3D a) => new(a.X * s, a.Y * s, a.Z * s);
}

/// <summary>
/// One ordered sample point along a 3D laser contour extracted from a placed B-Rep solid in
/// canonical stock coordinates (+X along bar, centered Y/Z).
/// </summary>
public sealed record ContourSamplePoint(
    Vec3D PositionMm,
    Vec3D SurfaceNormal,
    Vec3D CutFaceNormal,
    double BevelAngleDeg = 0.0);

/// <summary>
/// One extracted 3D laser contour loop (inner hole/slot/cutout or outer end cut / cutoff)
/// before sequencing, common-cut deduplication, lead-in/out generation, and kinematics solving.
/// </summary>
public sealed record ExtractedContour(
    string ContourId,
    ContourKind Kind,
    bool IsClosed,
    ImmutableArray<ContourSamplePoint> Points,
    double MinXMm,
    double MaxXMm,
    double PerimeterMm,
    bool IsOuterContour);

/// <summary>All 3D contours extracted from one placed part solid on a stock bar.</summary>
public sealed record ExtractedPartContours(
    string InstanceId,
    string SourcePath,
    string ProfileFamily,
    double StartMm,
    double LengthMm,
    double SectionWidthMm,
    double SectionHeightMm,
    double WallThicknessMm,
    bool IsReversed,
    double RollDegrees,
    double AllowedOverlapBeforeMm,
    string? CommonCutPartnerId,
    bool IsTailPiece,
    ImmutableArray<ExtractedContour> Contours,
    ImmutableArray<string> Warnings);

/// <summary>Complete per-stock contour input into the pure-domain laser toolpath pipeline.</summary>
public sealed record StockContourInput(
    int StockIndex,
    string JobId,
    double StockLengthMm,
    double StartGapMm,
    double HeadTrimMm,
    double KerfMm,
    double RightClampDeadzoneMm,
    bool AllowClampTailRecovery,
    string? FrameConvention,
    ImmutableArray<ExtractedPartContours> Parts);

/// <summary>
/// Machine-space and world-space coordinates for one waypoint of a solved laser toolpath.
/// </summary>
public sealed record MachinePoint(
    double XMm,
    double YMm,
    double ZMm,
    double RotaryDeg,
    double BevelDeg,
    double WorldXMm,
    double WorldYMm,
    double WorldZMm,
    double NormalX,
    double NormalY,
    double NormalZ);

/// <summary>One motion segment inside a solved toolpath contour.</summary>
public sealed record ToolpathMove(
    ToolpathMoveKind Kind,
    MachinePoint Target,
    double FeedRateMmPerMin,
    bool LaserOn,
    double SegmentLengthMm);

/// <summary>One fully sequenced, lead-in/out-equipped, kinematics-solved contour pass.</summary>
public sealed record ToolpathContour(
    int SequenceOrder,
    string ContourId,
    string PartInstanceId,
    ContourKind Kind,
    bool IsClosed,
    bool IsSharedCommonCut,
    string? CommonCutPartnerId,
    MachinePoint PiercePoint,
    ImmutableArray<ToolpathMove> Moves,
    double CutLengthMm,
    double MaxBevelAngleDeg,
    int PierceDelayMs);

/// <summary>Solved toolpath contours grouped by placed part instance.</summary>
public sealed record PartToolpath(
    string InstanceId,
    string ProfileFamily,
    double StartMm,
    double LengthMm,
    bool IsReversed,
    double RollDegrees,
    bool IsTailPiece,
    ImmutableArray<ToolpathContour> Contours);

/// <summary>Summary metrics for one stock's solved laser toolpath.</summary>
public sealed record ToolpathStatistics(
    int ContourCount,
    int PierceCount,
    double CutLengthMm,
    double RapidLengthMm,
    double EstimatedTimeSec,
    int CommonCutSavedCount,
    double MaxBevelAngleDeg);

/// <summary>
/// Machine-neutral 3D tube laser toolpath IR (TubesT StepNC-equivalent open representation),
/// serialized to <c>.toolpath.json</c> and consumed by multi-controller G-code post-processors.
/// </summary>
public sealed record StockToolpath(
    string SchemaVersion,
    int StockIndex,
    string JobId,
    double StockLengthMm,
    string ProfileFamily,
    double SectionWidthMm,
    double SectionHeightMm,
    double KerfMm,
    double HeadTrimMm,
    double RightClampDeadzoneMm,
    string FrameConvention,
    LaserExportOptions Options,
    ImmutableArray<PartToolpath> Parts,
    ImmutableArray<ToolpathContour> OrderedContours,
    ToolpathStatistics Statistics,
    ImmutableArray<string> Warnings)
{
    public const string CurrentSchemaVersion = "argent-toolpath-v1";
}

/// <summary>Fail-closed outcome of <c>LaserToolpathPipeline.Generate</c>.</summary>
public sealed record ToolpathGenerationResult(
    StockToolpath? Toolpath,
    ImmutableArray<string> Errors,
    ImmutableArray<string> Warnings)
{
    public bool IsSuccess => Toolpath is not null && Errors.IsEmpty;
}
