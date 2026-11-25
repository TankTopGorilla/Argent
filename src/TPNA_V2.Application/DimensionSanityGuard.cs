using System.Collections.Immutable;
using System.Globalization;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>
/// Verdict of <see cref="DimensionSanityGuard.Check"/>: catches CAD export unit mismatches
/// (inch/mm 25.4× or metre/mm 1000×) and emits non-blocking warnings for suspicious lengths or
/// cross-sections before a bad unit export silently produces wrong cut lists.
/// </summary>
public sealed record SanityCheckResult(
    bool IsBlockingUnitMismatch,
    ImmutableArray<string> Warnings,
    string? BlockingReason);

/// <summary>
/// Pure-data dimensional sanity checks for recognized CAD parts. Runs in millimetres and never
/// depends on OCCT or WPF.
/// </summary>
public static class DimensionSanityGuard
{
    public const double InchToMmFactor = 25.4;
    public const double MetreToMmFactor = 1000.0;
    public const double UnitRatioRelativeTolerance = 0.005;
    public const double MinExpectedLengthMm = 20.0;
    public const double MaxExpectedLengthMm = 20000.0;
    public const double MinExpectedSectionExtentMm = 5.0;

    /// <summary>
    /// Evaluates measured part dimensions (in mm) against an optional nominal length (in mm) and
    /// workshop plausibility bounds.
    /// </summary>
    public static SanityCheckResult Check(
        double? measuredLengthMm,
        double? minSectionExtentMm,
        double? nominalLengthMm = null)
    {
        bool isBlockingUnitMismatch = false;
        string? blockingReason = null;

        if (measuredLengthMm is { } measured && double.IsFinite(measured) && measured > 0
            && nominalLengthMm is { } nominal && double.IsFinite(nominal) && nominal > 0)
        {
            double ratio = measured / nominal;
            double inverseRatio = nominal / measured;

            if (IsWithinRelativeTolerance(ratio, InchToMmFactor, UnitRatioRelativeTolerance)
                || IsWithinRelativeTolerance(inverseRatio, InchToMmFactor, UnitRatioRelativeTolerance))
            {
                isBlockingUnitMismatch = true;
                blockingReason = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Unit mismatch (25.4× inch/mm factor): measured {measured:0.###} mm vs nominal {nominal:0.###} mm — re-export CAD in millimetres.");
            }
            else if (IsWithinRelativeTolerance(ratio, MetreToMmFactor, UnitRatioRelativeTolerance)
                || IsWithinRelativeTolerance(inverseRatio, MetreToMmFactor, UnitRatioRelativeTolerance))
            {
                isBlockingUnitMismatch = true;
                blockingReason = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Unit mismatch (1000× m/mm factor): measured {measured:0.###} mm vs nominal {nominal:0.###} mm — re-export CAD in millimetres.");
            }
        }

        var warnings = ImmutableArray.CreateBuilder<string>();

        if (measuredLengthMm is { } len && double.IsFinite(len))
        {
            if (len < MinExpectedLengthMm)
            {
                warnings.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Suspiciously short length ({len:0.###} mm) — check if CAD file was exported in inches or metres."));
            }
            else if (len > MaxExpectedLengthMm)
            {
                warnings.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Suspiciously long length ({len:0.###} mm) — check CAD export units."));
            }
        }

        if (minSectionExtentMm is { } section && double.IsFinite(section) && section < MinExpectedSectionExtentMm)
        {
            warnings.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"Suspiciously small cross-section ({section:0.###} mm) — check if CAD file was exported in inches or metres."));
        }

        return new SanityCheckResult(isBlockingUnitMismatch, warnings.ToImmutable(), blockingReason);
    }

    internal static double? MinSectionExtentOf(ProfileDimensions dimensions) => dimensions switch
    {
        TubeProfileDimensions tube => (double)Math.Min(tube.WidthMm, tube.HeightMm),
        PipeProfileDimensions pipe => (double)pipe.OutsideDiameterMm,
        OpenProfileDimensions open => (double)Math.Min(open.HeightMm, open.WidthMm),
        _ => null,
    };

    private static bool IsWithinRelativeTolerance(double value, double target, double relativeTolerance) =>
        Math.Abs(value - target) / target <= relativeTolerance;
}
