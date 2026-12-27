using System.Globalization;
using System.Text;

namespace Argent.Domain.Toolpath;

/// <summary>Data-driven CNC controller dialect definition for tube laser G-code emission.</summary>
public sealed record PostProcessorProfile(
    PostProcessorKind Kind,
    string Key,
    string DisplayName,
    string? ProgramStartDelimiter,
    string? ProgramNumberLine,
    string? ProgramEndDelimiter,
    string CommentPrefix,
    string CommentSuffix,
    string SetupCodes,
    string GasOnCode,
    string GasOffCode,
    string LaserOnCode,
    string LaserOffCode,
    bool DwellInSeconds,
    string ProgramEndCode);

/// <summary>
/// Multi-controller tube laser G-code post-processor supporting Generic ISO/FANUC,
/// Bochu/FSCUT/TubePro ISO, and Siemens Sinumerik 840D dialects.
/// Strictly invariant-culture, fail-closed on non-finite data, and guarantees 1:1 pairing
/// of laser-on / laser-off + safe Z retract before every G00 rapid.
/// </summary>
public static class GCodePostProcessor
{
    private static readonly PostProcessorProfile GenericIsoProfile = new(
        Kind: PostProcessorKind.GenericIso,
        Key: LaserExportOptions.PostGenericIsoKey,
        DisplayName: "Generic ISO / FANUC",
        ProgramStartDelimiter: "%",
        ProgramNumberLine: "O0001",
        ProgramEndDelimiter: "%",
        CommentPrefix: "(",
        CommentSuffix: ")",
        SetupCodes: "G90 G21 G17",
        GasOnCode: "M07",
        GasOffCode: "M09",
        LaserOnCode: "M03",
        LaserOffCode: "M05",
        DwellInSeconds: false,
        ProgramEndCode: "M30");

    private static readonly PostProcessorProfile BochuFscutProfile = new(
        Kind: PostProcessorKind.BochuFscut,
        Key: LaserExportOptions.PostBochuFscutKey,
        DisplayName: "Bochu / FSCUT / TubePro ISO",
        ProgramStartDelimiter: null,
        ProgramNumberLine: null,
        ProgramEndDelimiter: null,
        CommentPrefix: "(",
        CommentSuffix: ")",
        SetupCodes: "G90 G21",
        GasOnCode: "M07",
        GasOffCode: "M09",
        LaserOnCode: "M10",
        LaserOffCode: "M11",
        DwellInSeconds: false,
        ProgramEndCode: "M30");

    private static readonly PostProcessorProfile Siemens840DProfile = new(
        Kind: PostProcessorKind.Siemens840D,
        Key: LaserExportOptions.PostSiemens840DKey,
        DisplayName: "Siemens Sinumerik 840D",
        ProgramStartDelimiter: null,
        ProgramNumberLine: null,
        ProgramEndDelimiter: null,
        CommentPrefix: "; ",
        CommentSuffix: string.Empty,
        SetupCodes: "G90 G71 G64",
        GasOnCode: "M07",
        GasOffCode: "M09",
        LaserOnCode: "M03",
        LaserOffCode: "M05",
        DwellInSeconds: true,
        ProgramEndCode: "M30");

    public static PostProcessorProfile GetProfile(PostProcessorKind kind) => kind switch
    {
        PostProcessorKind.GenericIso => GenericIsoProfile,
        PostProcessorKind.BochuFscut => BochuFscutProfile,
        PostProcessorKind.Siemens840D => Siemens840DProfile,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown post-processor kind."),
    };

    public static string Emit(StockToolpath toolpath, LaserExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(toolpath);

        LaserExportOptions effectiveOptions = options ?? toolpath.Options;
        ArgumentNullException.ThrowIfNull(effectiveOptions);

        var optErrors = effectiveOptions.Validate();
        if (!optErrors.IsEmpty)
        {
            throw new InvalidOperationException(
                "Invalid laser export options: " + string.Join("; ", optErrors));
        }

        if (toolpath.OrderedContours.IsDefaultOrEmpty)
        {
            throw new InvalidOperationException("Cannot emit G-code for a toolpath with no contours.");
        }

        if (toolpath.Statistics is null)
        {
            throw new InvalidOperationException("Cannot emit G-code for a toolpath with null statistics.");
        }

        PostProcessorProfile profile = GetProfile(effectiveOptions.PostProcessor);
        char rotaryLetter = effectiveOptions.RotaryAxis == LaserRotaryAxis.A ? 'A' : 'C';
        bool emitBevelAxis = effectiveOptions.Kinematics == LaserKinematicsMode.FiveAxisBevel;
        double maxBevelLimit = effectiveOptions.MaxBevelAngleDeg + BeforeExportValidator.BevelToleranceDeg;

        double zSafe = RequireFinite(
            TubeKinematicsSolver.ComputeZSafeMm(toolpath, effectiveOptions),
            nameof(zSafe));

        var sb = new StringBuilder(4096);

        // Optional start delimiter and program number (e.g. % / O0001 for Generic ISO).
        if (!string.IsNullOrEmpty(profile.ProgramStartDelimiter))
            AppendLineLf(sb, profile.ProgramStartDelimiter);
        if (!string.IsNullOrEmpty(profile.ProgramNumberLine))
            AppendLineLf(sb, profile.ProgramNumberLine);

        // Header metadata comments.
        AppendComment(sb, profile, "ARGENT 3D TUBE LASER TOOLPATH");
        AppendComment(sb, profile, FormattableString.Invariant(
            $"JOB: {toolpath.JobId} STOCK: {toolpath.StockIndex} LENGTH: {FormatCoord(toolpath.StockLengthMm)}MM"));
        AppendComment(sb, profile, FormattableString.Invariant(
            $"PROFILE: {toolpath.ProfileFamily} SECTION: {FormatFixed2(toolpath.SectionWidthMm)}x{FormatFixed2(toolpath.SectionHeightMm)}MM"));
        AppendComment(sb, profile, FormattableString.Invariant(
            $"KERF: {FormatCoord(toolpath.KerfMm)}MM HEAD_TRIM: {FormatFixed2(toolpath.HeadTrimMm)}MM FRAME: {toolpath.FrameConvention}"));
        AppendComment(sb, profile, FormattableString.Invariant(
            $"KINEMATICS: {LaserExportOptions.ToKey(effectiveOptions.Kinematics)} ROTARY: {rotaryLetter} POST: {profile.Key}"));
        AppendComment(sb, profile, FormattableString.Invariant(
            $"CONTOURS: {toolpath.Statistics.ContourCount} PIERCES: {toolpath.Statistics.PierceCount} CUT_LEN: {FormatFixed2(toolpath.Statistics.CutLengthMm)}MM EST_TIME: {FormatFixed1(toolpath.Statistics.EstimatedTimeSec)}S"));

        if (effectiveOptions.KerfCompensationEnabled)
        {
            double kerfVal = toolpath.KerfMm > 0.0 ? toolpath.KerfMm : effectiveOptions.KerfMm;
            AppendComment(sb, profile, FormattableString.Invariant(
                $"KERF_COMPENSATION: ENABLED ({FormatCoord(kerfVal)}MM, G41/G40)"));
        }

        // Controller modal setup + initial retract to safe Z before any lateral rapid.
        AppendLineLf(sb, profile.SetupCodes);
        AppendLineLf(sb, FormattableString.Invariant($"G00 Z{FormatCoord(zSafe)}"));

        bool laserActive = false;

        foreach (var contour in toolpath.OrderedContours)
        {
            if (contour.Moves.IsDefaultOrEmpty)
                throw new InvalidOperationException($"Contour '{contour.ContourId}' contains no moves.");

            ToolpathMove firstMove = contour.Moves[0];
            if (firstMove.Kind != ToolpathMoveKind.Rapid || firstMove.LaserOn)
            {
                throw new InvalidOperationException(
                    $"Contour '{contour.ContourId}' must begin with a Rapid move with LaserOn=false.");
            }

            MachinePoint pierce = contour.PiercePoint
                ?? throw new InvalidOperationException($"Contour '{contour.ContourId}' has null PiercePoint.");
            ValidatePointFinite(pierce, contour.ContourId, emitBevelAxis, maxBevelLimit);

            string sharedTag = contour.IsSharedCommonCut
                ? $" SHARED_COMMON_CUT={contour.CommonCutPartnerId ?? "YES"}"
                : string.Empty;
            AppendComment(sb, profile, FormattableString.Invariant(
                $"CONTOUR #{contour.SequenceOrder}: {contour.ContourId} PART={contour.PartInstanceId} KIND={contour.Kind}{sharedTag}"));

            // 1. Rapid positioning at safe Z height (laser strictly OFF).
            if (laserActive)
                throw new InvalidOperationException("Internal post-processor error: rapid attempted while laser active.");

            AppendLineLf(sb, FormatRapidPosition(pierce, rotaryLetter, emitBevelAxis));

            // 2. Plunge to pierce/cut height Z (laser still OFF).
            AppendLineLf(sb, FormattableString.Invariant($"G00 Z{FormatCoord(pierce.ZMm)}"));

            // 3. Assist gas on -> Laser on -> Pierce dwell.
            AppendLineLf(sb, profile.GasOnCode);
            AppendLineLf(sb, profile.LaserOnCode);
            laserActive = true;

            if (contour.PierceDelayMs < 0)
                throw new InvalidOperationException($"Contour '{contour.ContourId}' has negative PierceDelayMs ({contour.PierceDelayMs}).");

            if (contour.PierceDelayMs > 0)
            {
                AppendLineLf(sb, FormatDwell(profile, contour.PierceDelayMs));
            }

            if (effectiveOptions.KerfCompensationEnabled)
            {
                AppendLineLf(sb, "G41");
            }

            // 4. Cutting moves (LeadIn / Cut / Overcut / LeadOut).
            double lastEmittedFeed = double.NaN;
            int cuttingMovesEmitted = 0;

            for (int i = 1; i < contour.Moves.Length; i++)
            {
                ToolpathMove move = contour.Moves[i];
                if (move.Kind == ToolpathMoveKind.Rapid || !move.LaserOn)
                {
                    throw new InvalidOperationException(
                        $"Contour '{contour.ContourId}' move #{i} violates laser-on cutting state (Kind={move.Kind}, LaserOn={move.LaserOn}).");
                }

                MachinePoint target = move.Target
                    ?? throw new InvalidOperationException($"Contour '{contour.ContourId}' move #{i} has null Target.");
                ValidatePointFinite(target, contour.ContourId, emitBevelAxis, maxBevelLimit);

                double feed = RequireFinitePositive(move.FeedRateMmPerMin, $"Contour '{contour.ContourId}' move #{i} feed");
                bool emitFeed = double.IsNaN(lastEmittedFeed) || Math.Abs(feed - lastEmittedFeed) > 1e-3;
                if (emitFeed)
                    lastEmittedFeed = feed;

                AppendLineLf(sb, FormatLinearCut(target, rotaryLetter, emitBevelAxis, emitFeed ? feed : null));
                cuttingMovesEmitted++;
            }

            if (cuttingMovesEmitted == 0)
            {
                throw new InvalidOperationException($"Contour '{contour.ContourId}' has no cutting moves.");
            }

            // 5. Cancel kerf comp (if enabled) -> Laser off -> Gas off -> Retract to safe Z BEFORE next rapid!
            if (effectiveOptions.KerfCompensationEnabled)
            {
                AppendLineLf(sb, "G40");
            }

            AppendLineLf(sb, profile.LaserOffCode);
            laserActive = false;
            AppendLineLf(sb, profile.GasOffCode);
            AppendLineLf(sb, FormattableString.Invariant($"G00 Z{FormatCoord(zSafe)}"));
        }

        // Program footer.
        AppendComment(sb, profile, "END OF PROGRAM");
        AppendLineLf(sb, profile.ProgramEndCode);
        if (!string.IsNullOrEmpty(profile.ProgramEndDelimiter))
            AppendLineLf(sb, profile.ProgramEndDelimiter);

        return sb.ToString();
    }

    private static string FormatRapidPosition(MachinePoint pt, char rotaryLetter, bool emitBevelAxis)
    {
        if (emitBevelAxis)
        {
            return FormattableString.Invariant(
                $"G00 X{FormatCoord(pt.XMm)} Y{FormatCoord(pt.YMm)} {rotaryLetter}{FormatCoord(pt.RotaryDeg)} B{FormatCoord(pt.BevelDeg)}");
        }

        return FormattableString.Invariant(
            $"G00 X{FormatCoord(pt.XMm)} Y{FormatCoord(pt.YMm)} {rotaryLetter}{FormatCoord(pt.RotaryDeg)}");
    }

    private static string FormatLinearCut(MachinePoint pt, char rotaryLetter, bool emitBevelAxis, double? feedMmPerMin)
    {
        string feedPart = feedMmPerMin.HasValue
            ? FormattableString.Invariant($" F{FormatFixed1(feedMmPerMin.Value)}")
            : string.Empty;

        if (emitBevelAxis)
        {
            return FormattableString.Invariant(
                $"G01 X{FormatCoord(pt.XMm)} Y{FormatCoord(pt.YMm)} Z{FormatCoord(pt.ZMm)} {rotaryLetter}{FormatCoord(pt.RotaryDeg)} B{FormatCoord(pt.BevelDeg)}{feedPart}");
        }

        return FormattableString.Invariant(
            $"G01 X{FormatCoord(pt.XMm)} Y{FormatCoord(pt.YMm)} Z{FormatCoord(pt.ZMm)} {rotaryLetter}{FormatCoord(pt.RotaryDeg)}{feedPart}");
    }

    private static string FormatDwell(PostProcessorProfile profile, int pierceDelayMs)
    {
        if (profile.DwellInSeconds)
        {
            double seconds = pierceDelayMs / 1000.0;
            return FormattableString.Invariant($"G04 F{seconds.ToString("0.000", CultureInfo.InvariantCulture)}");
        }

        return FormattableString.Invariant($"G04 P{pierceDelayMs}");
    }

    private static void AppendComment(StringBuilder sb, PostProcessorProfile profile, string text)
    {
        string sanitized = SanitizeCommentText(text, usesParentheses: profile.CommentPrefix == "(");
        sb.Append(profile.CommentPrefix);
        sb.Append(sanitized);
        sb.Append(profile.CommentSuffix);
        sb.Append('\n');
    }

    private static string SanitizeCommentText(string text, bool usesParentheses)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var sb = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            if (ch == '\r' || ch == '\n')
            {
                sb.Append(' ');
            }
            else if (ch < 0x20 || ch == 0x7F)
            {
                continue;
            }
            else if (ch == '%')
            {
                // Avoid literal '%' inside CNC comments (FANUC/ISO end-of-tape delimiter).
                sb.Append("PCT");
            }
            else if (usesParentheses && ch == '(')
            {
                sb.Append('[');
            }
            else if (usesParentheses && ch == ')')
            {
                sb.Append(']');
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static void AppendLineLf(StringBuilder sb, string line)
    {
        sb.Append(line);
        sb.Append('\n');
    }

    private static void ValidatePointFinite(
        MachinePoint pt,
        string contourId,
        bool emitBevelAxis,
        double maxBevelLimit)
    {
        if (!BeforeExportValidator.IsAllFinite(pt))
        {
            throw new InvalidOperationException(
                $"Contour '{contourId}' contains non-finite (NaN/Infinity) machine coordinates.");
        }

        if (emitBevelAxis && Math.Abs(pt.BevelDeg) > maxBevelLimit)
        {
            throw new InvalidOperationException(FormattableString.Invariant(
                $"Contour '{contourId}' bevel angle {pt.BevelDeg:F2} deg exceeds MaxBevelAngleDeg."));
        }
    }

    private static double RequireFinite(double value, string label)
    {
        if (!double.IsFinite(value))
            throw new InvalidOperationException($"Non-finite numeric value for {label}: {value}.");
        return value;
    }

    private static double RequireFinitePositive(double value, string label)
    {
        if (!double.IsFinite(value) || value <= 0.0)
            throw new InvalidOperationException($"Value for {label} must be finite and positive: {value}.");
        return value;
    }

    private static string FormatCoord(double value)
    {
        RequireFinite(value, "coordinate");
        double normalized = Math.Abs(value) < 0.0005 ? 0.0 : value;
        return normalized.ToString("0.000", CultureInfo.InvariantCulture);
    }

    private static string FormatFixed2(double value)
    {
        RequireFinite(value, "metric");
        double normalized = Math.Abs(value) < 0.005 ? 0.0 : value;
        return normalized.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private static string FormatFixed1(double value)
    {
        RequireFinite(value, "metric");
        double normalized = Math.Abs(value) < 0.05 ? 0.0 : value;
        return normalized.ToString("0.0", CultureInfo.InvariantCulture);
    }
}
