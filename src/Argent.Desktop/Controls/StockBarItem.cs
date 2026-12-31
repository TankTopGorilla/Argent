using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Windows.Media;
using Argent.Application;
using Argent.Desktop.Localization;
using Argent.Desktop.Themes;

namespace Argent.Desktop.Controls;

/// <summary>
/// One drawable placement on a stock bar. The numbers come straight from
/// <see cref="StockBarGeometry"/>; this type only adds the WPF brushes and the tooltip label, so
/// the millimetre-to-bar arithmetic stays in one host-free place. Every part shares one fill: an
/// alternating palette reads as a second, unexplained category, and a purple stock with no shared
/// cuts looks like a shared-cut signal. A white hairline marks where parts meet instead.
/// </summary>
public sealed record StockBarItem(
    double X,
    double Width,
    string InstanceId,
    double StartMm,
    double LengthMm,
    bool SharedCutBefore,
    bool ShowLeftSeparator,
    Brush Fill,
    Brush? Stroke,
    string Label,
    bool IsTailPiece = false,
    double OverlapX = 0,
    double OverlapWidth = 0,
    double OverlapMm = 0)
{
    /// <summary>Narrowest drawn overlap band (bar units), so a sub-pixel tuck still reads.</summary>
    private const double MinOverlapDrawWidth = 1.5;

    /// <summary>True when this placement's millimetre span starts inside its left neighbour's.</summary>
    public bool HasOverlapBefore => OverlapWidth > 0;

    /// <summary>
    /// A separately cut profile interlock ("tuck"): the span overlaps the left neighbour but the
    /// boundary is NOT a shared cut, so it gets the interlock band and never the shared-cut mark.
    /// </summary>
    public bool IsInterlock => HasOverlapBefore && !SharedCutBefore;

    /// <summary>The drawn width of the interlock band, floored so a thin tuck stays visible.</summary>
    public double OverlapDrawWidth => Math.Max(MinOverlapDrawWidth, OverlapWidth);

    /// <summary>Where one part ends and the next begins, drawn on the part fill itself.</summary>
    private static readonly Brush SharedCutStroke = Palette.Brush("NestedSeamBrush");

    /// <summary>
    /// The single part fill, shared with the legend's "part" swatch AND with the 3D preview's
    /// materials. It comes from <see cref="Palette"/> — the same file <c>PreviewPalette</c> quotes as
    /// integers — so a part cannot end up one colour in the bar and another in the viewport.
    /// </summary>
    public static Brush PartFill { get; } = Palette.Brush("NestedFillBrush");

    /// <summary>
    /// The clamp-recovered tail piece fill, shared with the legend swatch AND the 3D viewport.
    /// Visually distinguishes the part that stays GOOD in the chuck (rear 90° raw) from standard parts.
    /// </summary>
    public static Brush TailPartFill { get; } = Palette.Brush("TailPieceFillBrush");

    public double EndMm => StartMm + LengthMm;

    /// <summary>The left edge of a 2 px shared-cut line, centred on the boundary and never off-bar.</summary>
    public double CutMarkX => Math.Max(0, X - 1);

    /// <summary>Maps geometry segments to drawable items with one fill and a separator per join.</summary>
    public static ImmutableArray<StockBarItem> FromSegments(IEnumerable<StockBarSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);

        StockBarSegment[] source = segments.ToArray();
        double[] overlapMm = OverlapMillimetres(source);

        var items = ImmutableArray.CreateBuilder<StockBarItem>(source.Length);
        for (int index = 0; index < source.Length; index++)
        {
            StockBarSegment segment = source[index];
            bool hasOverlap = double.IsFinite(segment.OverlapWidth) && segment.OverlapWidth > 0;
            items.Add(new StockBarItem(
                Finite(segment.X, 0),
                Finite(segment.Width, 2),
                segment.InstanceId,
                segment.StartMm,
                segment.LengthMm,
                segment.SharedCutBefore,
                ShowLeftSeparator: index > 0,
                segment.IsTailPiece ? TailPartFill : PartFill,
                segment.SharedCutBefore ? SharedCutStroke : null,
                FormatLabel(segment, overlapMm[index]),
                segment.IsTailPiece,
                OverlapX: hasOverlap ? Finite(segment.OverlapX, 0) : 0,
                OverlapWidth: hasOverlap ? segment.OverlapWidth : 0,
                OverlapMm: hasOverlap ? overlapMm[index] : 0));
        }

        return items.ToImmutable();
    }

    /// <summary>The tooltip: instance id, planned length, and its start–end stations.</summary>
    public static string FormatLabel(StockBarSegment segment) => FormatLabel(segment, overlapMm: 0);

    /// <summary>
    /// The tooltip, plus the interlock note for a separately cut tuck. The stations quoted are the
    /// TRUE millimetre span (never the clamped drawing), so an overlapping part reads honestly.
    /// </summary>
    public static string FormatLabel(StockBarSegment segment, double overlapMm)
    {
        string core = FormattableString.Invariant(
            $"{segment.InstanceId} · {segment.LengthMm:0.#} mm · {segment.StartMm:0.#}–{segment.StartMm + segment.LengthMm:0.#} mm");
        if (segment.HasOverlapBefore && !segment.SharedCutBefore && double.IsFinite(overlapMm) && overlapMm > 0)
        {
            string overlapText = overlapMm.ToString("0.##", CultureInfo.InvariantCulture);
            core += " · " + string.Format(CultureInfo.InvariantCulture, Loc.Current["StockBar.InterlockTooltip"], overlapText);
        }

        return segment.IsTailPiece
            ? core + " · " + Loc.Current["StockBar.TailPieceTooltip"]
            : core;
    }

    /// <summary>How far each span reaches back into the furthest-reaching earlier span (mm, in start order).</summary>
    private static double[] OverlapMillimetres(StockBarSegment[] segments)
    {
        var result = new double[segments.Length];
        int[] order = Enumerable.Range(0, segments.Length)
            .OrderBy(i => segments[i].StartMm)
            .ThenBy(i => i)
            .ToArray();

        double previousEnd = double.NegativeInfinity;
        foreach (int i in order)
        {
            StockBarSegment s = segments[i];
            double end = s.StartMm + s.LengthMm;
            if (double.IsFinite(previousEnd) && double.IsFinite(s.StartMm) && double.IsFinite(end))
                result[i] = Math.Max(0, Math.Min(previousEnd, end) - s.StartMm);
            if (double.IsFinite(end))
                previousEnd = Math.Max(previousEnd, end);
        }

        return result;
    }

    private static double Finite(double value, double fallback) =>
        double.IsFinite(value) ? Math.Max(0, value) : fallback;

}
