using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Windows.Media;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Themes;

namespace TPNA_V2.Desktop.Controls;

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
    bool IsTailPiece = false)
{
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

        var items = ImmutableArray.CreateBuilder<StockBarItem>();
        int index = 0;
        foreach (StockBarSegment segment in segments)
        {
            items.Add(new StockBarItem(
                segment.X,
                segment.Width,
                segment.InstanceId,
                segment.StartMm,
                segment.LengthMm,
                segment.SharedCutBefore,
                ShowLeftSeparator: index > 0,
                segment.IsTailPiece ? TailPartFill : PartFill,
                segment.SharedCutBefore ? SharedCutStroke : null,
                FormatLabel(segment),
                segment.IsTailPiece));
            index++;
        }

        return items.ToImmutable();
    }

    /// <summary>The tooltip: instance id, planned length, and its start–end stations.</summary>
    public static string FormatLabel(StockBarSegment segment)
    {
        string core = FormattableString.Invariant(
            $"{segment.InstanceId} · {segment.LengthMm:0.#} mm · {segment.StartMm:0.#}–{segment.StartMm + segment.LengthMm:0.#} mm");
        return segment.IsTailPiece
            ? core + " · TAIL · KEEP IN CHUCK (raw 90° rear end)"
            : core;
    }
}
