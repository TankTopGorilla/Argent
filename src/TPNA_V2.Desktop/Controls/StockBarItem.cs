using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Windows.Media;
using TPNA_V2.Application;
using TPNA_V2.Recognition.Isolation.Export;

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
    string Label)
{
    private static readonly Brush SharedCutStroke = Freeze(Color.FromRgb(0x92, 0x40, 0x0E));

    /// <summary>
    /// The single part fill, shared with the legend's "part" swatch AND with the 3D preview's
    /// materials: it is read from <see cref="PreviewPalette"/>, the one table both screens use, so a
    /// part cannot end up one colour in the bar and another in the viewport.
    /// </summary>
    public static Brush PartFill { get; } = Freeze(FromArgb(PreviewPalette.PartArgb));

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
                PartFill,
                segment.SharedCutBefore ? SharedCutStroke : null,
                FormatLabel(segment)));
            index++;
        }

        return items.ToImmutable();
    }

    /// <summary>The tooltip: instance id, planned length, and its start–end stations.</summary>
    public static string FormatLabel(StockBarSegment segment) =>
        FormattableString.Invariant(
            $"{segment.InstanceId} · {segment.LengthMm:0.#} mm · {segment.StartMm:0.#}–{segment.StartMm + segment.LengthMm:0.#} mm");

    private static Brush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>0xAARRGGBB (the palette's unit) to a WPF colour.</summary>
    private static Color FromArgb(int argb) =>
        Color.FromArgb(
            (byte)((argb >> 24) & 0xFF),
            (byte)((argb >> 16) & 0xFF),
            (byte)((argb >> 8) & 0xFF),
            (byte)(argb & 0xFF));
}
