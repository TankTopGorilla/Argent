using System.Collections.Immutable;

namespace TPNA_V2.Application;

/// <summary>One placement's span on a 0..viewWidth stock bar.</summary>
public readonly record struct StockBarSegment(
    double X, double Width, string InstanceId, double StartMm, double LengthMm, bool SharedCutBefore);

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
}
