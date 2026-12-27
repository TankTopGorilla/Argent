using System.Collections.Immutable;
using System.Globalization;

namespace Argent.Domain.Toolpath;

/// <summary>Requested export artifact format.</summary>
public enum LaserExportFormat
{
    Step = 0,
    GCode = 1,
    Both = 2,
}

/// <summary>Machine kinematics mode for laser tube cutting.</summary>
public enum LaserKinematicsMode
{
    /// <summary>Standard 4-axis rotary tube laser (X axial, Y cross, Z height, C/A rotary).</summary>
    FourAxis = 0,

    /// <summary>5-axis bevel tube laser (X, Y, Z, C/A rotary + B head tilt).</summary>
    FiveAxisBevel = 1,
}

/// <summary>Rotary axis letter emitted in G-code.</summary>
public enum LaserRotaryAxis
{
    C = 0,
    A = 1,
}

/// <summary>Built-in CNC controller post-processor dialect.</summary>
public enum PostProcessorKind
{
    GenericIso = 0,
    BochuFscut = 1,
    Siemens840D = 2,
}

/// <summary>Semantic classification of a 3D laser cutting contour on a tube/profile.</summary>
public enum ContourKind
{
    InnerHole = 0,
    InnerSlot = 1,
    InnerCutout = 2,
    EndCutLeft = 3,
    EndCutRight = 4,
    Cutoff = 5,
}

/// <summary>Classification of one motion segment in a solved toolpath contour.</summary>
public enum ToolpathMoveKind
{
    Rapid = 0,
    LeadIn = 1,
    Cut = 2,
    Overcut = 3,
    LeadOut = 4,
}

/// <summary>Lead-in / lead-out path geometry.</summary>
public enum LeadShape
{
    Linear = 0,
    Arc = 1,
}

/// <summary>
/// Immutable configuration for 3D laser toolpath generation and CNC G-code post-processing.
/// Pure domain record with invariant-culture parsing/formatting and fail-closed validation.
/// </summary>
public sealed record LaserExportOptions(
    PostProcessorKind PostProcessor = PostProcessorKind.GenericIso,
    LaserKinematicsMode Kinematics = LaserKinematicsMode.FourAxis,
    LaserRotaryAxis RotaryAxis = LaserRotaryAxis.C,
    double FeedRateMmPerMin = 3000.0,
    double RapidRateMmPerMin = 15000.0,
    double LeadInLengthMm = 2.0,
    double LeadInAngleDeg = 45.0,
    LeadShape LeadInShape = LeadShape.Linear,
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
    public const string FormatStepKey = "step";
    public const string FormatGCodeKey = "gcode";
    public const string FormatBothKey = "both";

    public const string PostGenericIsoKey = "generic-iso";
    public const string PostBochuFscutKey = "bochu-fscut";
    public const string PostSiemens840DKey = "siemens-840d";

    public const string Kinematics4AxisKey = "4axis";
    public const string Kinematics5AxisKey = "5axis";

    public const string RotaryAxisCKey = "C";
    public const string RotaryAxisAKey = "A";

    public const string LeadShapeLinearKey = "linear";
    public const string LeadShapeArcKey = "arc";

    public static LaserExportOptions Default { get; } = new();

    /// <summary>Validates all numeric and enum parameters fail-closed.</summary>
    public ImmutableArray<string> Validate()
    {
        var errors = ImmutableArray.CreateBuilder<string>();

        if (!Enum.IsDefined(PostProcessor))
            errors.Add($"unknown post-processor '{PostProcessor}'");
        if (!Enum.IsDefined(Kinematics))
            errors.Add($"unknown kinematics mode '{Kinematics}'");
        if (!Enum.IsDefined(RotaryAxis))
            errors.Add($"unknown rotary axis '{RotaryAxis}'");
        if (!Enum.IsDefined(LeadInShape))
            errors.Add($"unknown lead-in shape '{LeadInShape}'");

        if (!double.IsFinite(FeedRateMmPerMin) || FeedRateMmPerMin <= 0)
            errors.Add(FormattableString.Invariant($"feed rate must be finite and positive (got {FeedRateMmPerMin})"));
        if (!double.IsFinite(RapidRateMmPerMin) || RapidRateMmPerMin <= 0)
            errors.Add(FormattableString.Invariant($"rapid rate must be finite and positive (got {RapidRateMmPerMin})"));
        if (!double.IsFinite(LeadInLengthMm) || LeadInLengthMm < 0)
            errors.Add(FormattableString.Invariant($"lead-in length must be finite and non-negative (got {LeadInLengthMm})"));
        if (!double.IsFinite(LeadInAngleDeg) || LeadInAngleDeg <= 0 || LeadInAngleDeg >= 180)
            errors.Add(FormattableString.Invariant($"lead-in angle must be in (0, 180) degrees (got {LeadInAngleDeg})"));
        if (!double.IsFinite(LeadOutLengthMm) || LeadOutLengthMm < 0)
            errors.Add(FormattableString.Invariant($"lead-out length must be finite and non-negative (got {LeadOutLengthMm})"));
        if (!double.IsFinite(OvercutLengthMm) || OvercutLengthMm < 0)
            errors.Add(FormattableString.Invariant($"overcut length must be finite and non-negative (got {OvercutLengthMm})"));
        if (PierceDelayMs < 0)
            errors.Add(FormattableString.Invariant($"pierce delay must be non-negative (got {PierceDelayMs})"));
        if (!double.IsFinite(ZSafeMm) || ZSafeMm <= 0)
            errors.Add(FormattableString.Invariant($"safe Z retract must be finite and positive (got {ZSafeMm})"));
        if (!double.IsFinite(CutHeightMm) || CutHeightMm < 0)
            errors.Add(FormattableString.Invariant($"cut height must be finite and non-negative (got {CutHeightMm})"));
        if (!double.IsFinite(MaxBevelAngleDeg) || MaxBevelAngleDeg < 0 || MaxBevelAngleDeg > 89.0)
            errors.Add(FormattableString.Invariant($"max bevel angle must be in [0, 89] degrees (got {MaxBevelAngleDeg})"));
        if (!double.IsFinite(KerfMm) || KerfMm < 0)
            errors.Add(FormattableString.Invariant($"kerf must be finite and non-negative (got {KerfMm})"));

        return errors.ToImmutable();
    }

    public static bool TryParseFormat(string? raw, out LaserExportFormat format)
    {
        switch (raw?.Trim().ToLowerInvariant())
        {
            case FormatStepKey:
                format = LaserExportFormat.Step;
                return true;
            case FormatGCodeKey:
                format = LaserExportFormat.GCode;
                return true;
            case FormatBothKey:
                format = LaserExportFormat.Both;
                return true;
            default:
                format = LaserExportFormat.Step;
                return false;
        }
    }

    public static string ToKey(LaserExportFormat format) => format switch
    {
        LaserExportFormat.Step => FormatStepKey,
        LaserExportFormat.GCode => FormatGCodeKey,
        LaserExportFormat.Both => FormatBothKey,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "unknown export format"),
    };

    public static bool TryParsePostProcessor(string? raw, out PostProcessorKind post)
    {
        switch (raw?.Trim().ToLowerInvariant())
        {
            case PostGenericIsoKey:
            case "generic":
            case "iso":
            case "fanuc":
                post = PostProcessorKind.GenericIso;
                return true;
            case PostBochuFscutKey:
            case "bochu":
            case "fscut":
            case "tubepro":
                post = PostProcessorKind.BochuFscut;
                return true;
            case PostSiemens840DKey:
            case "siemens":
            case "840d":
            case "sinumerik":
                post = PostProcessorKind.Siemens840D;
                return true;
            default:
                post = PostProcessorKind.GenericIso;
                return false;
        }
    }

    public static string ToKey(PostProcessorKind post) => post switch
    {
        PostProcessorKind.GenericIso => PostGenericIsoKey,
        PostProcessorKind.BochuFscut => PostBochuFscutKey,
        PostProcessorKind.Siemens840D => PostSiemens840DKey,
        _ => throw new ArgumentOutOfRangeException(nameof(post), post, "unknown post processor"),
    };

    public static bool TryParseKinematics(string? raw, out LaserKinematicsMode mode)
    {
        switch (raw?.Trim().ToLowerInvariant())
        {
            case Kinematics4AxisKey:
            case "4-axis":
            case "fouraxis":
                mode = LaserKinematicsMode.FourAxis;
                return true;
            case Kinematics5AxisKey:
            case "5-axis":
            case "fiveaxis":
            case "fiveaxisbevel":
                mode = LaserKinematicsMode.FiveAxisBevel;
                return true;
            default:
                mode = LaserKinematicsMode.FourAxis;
                return false;
        }
    }

    public static string ToKey(LaserKinematicsMode mode) => mode switch
    {
        LaserKinematicsMode.FourAxis => Kinematics4AxisKey,
        LaserKinematicsMode.FiveAxisBevel => Kinematics5AxisKey,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "unknown kinematics mode"),
    };

    public static bool TryParseRotaryAxis(string? raw, out LaserRotaryAxis axis)
    {
        switch (raw?.Trim().ToUpperInvariant())
        {
            case RotaryAxisCKey:
                axis = LaserRotaryAxis.C;
                return true;
            case RotaryAxisAKey:
                axis = LaserRotaryAxis.A;
                return true;
            default:
                axis = LaserRotaryAxis.C;
                return false;
        }
    }

    public static string ToKey(LaserRotaryAxis axis) => axis switch
    {
        LaserRotaryAxis.C => RotaryAxisCKey,
        LaserRotaryAxis.A => RotaryAxisAKey,
        _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, "unknown rotary axis"),
    };

    public static bool TryParseLeadShape(string? raw, out LeadShape shape)
    {
        switch (raw?.Trim().ToLowerInvariant())
        {
            case LeadShapeLinearKey:
                shape = LeadShape.Linear;
                return true;
            case LeadShapeArcKey:
                shape = LeadShape.Arc;
                return true;
            default:
                shape = LeadShape.Linear;
                return false;
        }
    }

    public static string ToKey(LeadShape shape) => shape switch
    {
        LeadShape.Linear => LeadShapeLinearKey,
        LeadShape.Arc => LeadShapeArcKey,
        _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "unknown lead shape"),
    };
}
