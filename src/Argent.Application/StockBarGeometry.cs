using System.Collections.Immutable;

namespace Argent.Application;

/// <summary>
/// One placement's span on a 0..viewWidth stock bar. When the placement's millimetre span starts
/// inside its left neighbour's (a profile interlock: a shared miter/cope advance or a separately
/// cut "tuck"), <see cref="X"/>/<see cref="Width"/> are clamped to start where the neighbour's
/// drawn rect ends, so part rects never paint over each other, and the true overlap region is
/// reported separately in <see cref="OverlapX"/>/<see cref="OverlapWidth"/> (unclamped scale)
/// for a host to draw distinctly.
/// </summary>
public readonly record struct StockBarSegment(
    double X, double Width, string InstanceId, double StartMm, double LengthMm, bool SharedCutBefore,
    bool IsTailPiece = false, double OverlapX = 0, double OverlapWidth = 0)
{
    /// <summary>True when this placement's span physically overlaps its left neighbour's span.</summary>
    public bool HasOverlapBefore => OverlapWidth > 0;
}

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

        return BuildCore(
            placements.Select(p => (p.InstanceId, p.StartMm, p.LengthMm, p.SharedCutBefore, IsTailPiece: false)).ToArray(),
            stockLengthMm,
            viewWidth);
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

        return BuildCore(placements.ToArray(), stockLengthMm, viewWidth);
    }

    /// <summary>Below this many millimetres two spans merely touch; they do not overlap.</summary>
    private const double OverlapEpsilonMm = 1e-6;

    /// <summary>
    /// The shared scaling. Output keeps the input order; neighbours are judged in start order.
    /// A span that does not overlap its left neighbour keeps the historic mapping exactly
    /// (<c>X = start · scale</c>, width floored to 2); an overlapping span is clamped to begin at
    /// the neighbour's drawn end and carries the overlap region for distinct drawing.
    /// </summary>
    private static ImmutableArray<StockBarSegment> BuildCore(
        (string InstanceId, double StartMm, double LengthMm, bool SharedCutBefore, bool IsTailPiece)[] items,
        double stockLengthMm,
        double viewWidth)
    {
        int[] order = Enumerable.Range(0, items.Length)
            .OrderBy(i => items[i].StartMm)
            .ThenBy(i => i)
            .ToArray();

        var segments = new StockBarSegment[items.Length];
        double previousEndMm = double.NegativeInfinity;
        double previousDrawnEnd = double.NegativeInfinity;

        foreach (int index in order)
        {
            var p = items[index];
            // Same arithmetic order as the historic mapping, so non-overlapping bars are unchanged bit for bit.
            double rawX = p.StartMm / stockLengthMm * viewWidth;
            double rawWidth = p.LengthMm / stockLengthMm * viewWidth;
            double x = rawX;
            double width = Math.Max(2, rawWidth);
            double overlapX = 0;
            double overlapWidth = 0;
            double endMm = p.StartMm + p.LengthMm;

            if (double.IsFinite(p.StartMm) && double.IsFinite(p.LengthMm)
                && double.IsFinite(previousEndMm) && p.StartMm < previousEndMm - OverlapEpsilonMm)
            {
                double overlapEndMm = Math.Min(previousEndMm, endMm);
                overlapX = rawX;
                overlapWidth = Math.Max(0, (overlapEndMm - p.StartMm) / stockLengthMm * viewWidth);

                double rawEnd = rawX + rawWidth;
                x = Math.Max(rawX, Math.Min(previousDrawnEnd, rawEnd));
                width = Math.Max(2, rawEnd - x);
            }

            segments[index] = new StockBarSegment(
                x, width, p.InstanceId, p.StartMm, p.LengthMm, p.SharedCutBefore, p.IsTailPiece,
                overlapX, overlapWidth);

            if (double.IsFinite(endMm))
                previousEndMm = Math.Max(previousEndMm, endMm);
            if (double.IsFinite(x + width))
                previousDrawnEnd = Math.Max(previousDrawnEnd, x + width);
        }

        return ImmutableArray.Create(segments);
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
