using System.Collections.Immutable;

namespace TPNA_V2.Application;

/// <summary>One placement's span on a 0..viewWidth stock bar.</summary>
public readonly record struct StockBarSegment(
    double X, double Width, string InstanceId, double StartMm, double LengthMm, bool SharedCutBefore,
    bool IsTailPiece = false);

/// <summary>
/// Scaled left-end unusable zones on a 0..viewWidth stock bar: start gap in
/// <c>[0, StartGapWidth]</c> and optional head trim (+ kerf) in
/// <c>[HeadTrimX, HeadTrimX + HeadTrimWidth]</c>.
/// </summary>
public readonly record struct StockBarStartZones(
    double StartGapWidth,
    double HeadTrimX,
    double HeadTrimWidth)
{
    public double EffectiveStartWidth => StartGapWidth + HeadTrimWidth;
}

/// <summary>
/// The single millimetres-to-bar mapping. The HTML report and the desktop UI both draw one bar
/// per stock, so both must scale and floor identically; a second copy of this arithmetic would
/// drift the moment either host is tuned. Pure geometry only: no brushes, no labels, no WPF.
/// </summary>
public static class StockBarGeometry
{
    /// <summary>Maps placements to a 0..viewWidth bar. Widths below 2 units are floored to 2.</summary>
    public static ImmutableArray<StockBarSegment> Build(
        IEnumerable<(string InstanceId, double StartMm, double LengthMm, bool SharedCutBefore)> placements,
        double stockLengthMm,
        double viewWidth)
    {
        ArgumentNullException.ThrowIfNull(placements);

        if (!double.IsFinite(stockLengthMm) || stockLengthMm <= 0)
            throw new ArgumentException("Stock length must be finite and positive.", nameof(stockLengthMm));
        if (!double.IsFinite(viewWidth) || viewWidth <= 0)
            throw new ArgumentException("View width must be finite and positive.", nameof(viewWidth));

        return placements
            .Select(p => new StockBarSegment(
                X: p.StartMm / stockLengthMm * viewWidth,
                Width: Math.Max(2, p.LengthMm / stockLengthMm * viewWidth),
                p.InstanceId, p.StartMm, p.LengthMm, p.SharedCutBefore))
            .ToImmutableArray();
    }

    /// <summary>Maps placements (including optional clamp-tail flag) to a 0..viewWidth bar. Widths below 2 units are floored to 2.</summary>
    public static ImmutableArray<StockBarSegment> Build(
        IEnumerable<(string InstanceId, double StartMm, double LengthMm, bool SharedCutBefore, bool IsTailPiece)> placements,
        double stockLengthMm,
        double viewWidth)
    {
        ArgumentNullException.ThrowIfNull(placements);

        if (!double.IsFinite(stockLengthMm) || stockLengthMm <= 0)
            throw new ArgumentException("Stock length must be finite and positive.", nameof(stockLengthMm));
        if (!double.IsFinite(viewWidth) || viewWidth <= 0)
            throw new ArgumentException("View width must be finite and positive.", nameof(viewWidth));

        return placements
            .Select(p => new StockBarSegment(
                X: p.StartMm / stockLengthMm * viewWidth,
                Width: Math.Max(2, p.LengthMm / stockLengthMm * viewWidth),
                p.InstanceId, p.StartMm, p.LengthMm, p.SharedCutBefore, p.IsTailPiece))
            .ToImmutableArray();
    }

    /// <summary>
    /// Maps the left-end start gap and optional head trim (+ kerf when head trim &gt; 0) onto a
    /// 0..viewWidth stock bar.
    /// </summary>
    public static StockBarStartZones BuildStartZones(
        double startGapMm,
        double headTrimMm,
        double kerfMm,
        double stockLengthMm,
        double viewWidth)
    {
        if (!double.IsFinite(stockLengthMm) || stockLengthMm <= 0)
            throw new ArgumentException("Stock length must be finite and positive.", nameof(stockLengthMm));
        if (!double.IsFinite(viewWidth) || viewWidth <= 0)
            throw new ArgumentException("View width must be finite and positive.", nameof(viewWidth));

        double clampedStartGap = double.IsFinite(startGapMm) && startGapMm > 0 ? startGapMm : 0;
        double clampedHeadTrim = double.IsFinite(headTrimMm) && headTrimMm > 0 ? headTrimMm : 0;
        double clampedKerf = double.IsFinite(kerfMm) && kerfMm > 0 ? kerfMm : 0;
        double headTrimConsumedMm = clampedHeadTrim > 0 ? clampedHeadTrim + clampedKerf : 0;

        double startGapWidth = clampedStartGap > 0
            ? Math.Min(viewWidth, clampedStartGap / stockLengthMm * viewWidth)
            : 0;
        double headTrimX = startGapWidth;
        double headTrimWidth = headTrimConsumedMm > 0
            ? Math.Min(Math.Max(0, viewWidth - headTrimX), headTrimConsumedMm / stockLengthMm * viewWidth)
            : 0;

        return new StockBarStartZones(startGapWidth, headTrimX, headTrimWidth);
    }
}
