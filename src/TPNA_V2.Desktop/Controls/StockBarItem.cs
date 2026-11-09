using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Windows.Media;
using TPNA_V2.Application;

namespace TPNA_V2.Desktop.Controls;

/// <summary>
/// One drawable placement on a stock bar. The numbers come straight from
/// <see cref="StockBarGeometry"/>; this type only adds the WPF brushes and the tooltip label, so
/// the millimetre-to-bar arithmetic stays in one host-free place.
/// </summary>
public sealed record StockBarItem(
    double X,
    double Width,
    string InstanceId,
    double StartMm,
    double LengthMm,
    bool SharedCutBefore,
    Brush Fill,
    Brush? Stroke,
    string Label)
{
    private static readonly Brush[] Palette = CreatePalette();

    private static readonly Brush SharedCutStroke = Freeze(Color.FromRgb(0x92, 0x40, 0x0E));

    public double EndMm => StartMm + LengthMm;

    /// <summary>The left edge of a 2 px shared-cut line, centred on the boundary and never off-bar.</summary>
    public double CutMarkX => Math.Max(0, X - 1);

    /// <summary>Maps geometry segments to drawable items, alternating the fill by position.</summary>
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
                Palette[index % Palette.Length],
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

    private static Brush[] CreatePalette() => new[]
    {
        Freeze(Color.FromRgb(0x25, 0x63, 0xEB)),
        Freeze(Color.FromRgb(0x7C, 0x3A, 0xED)),
    };

    private static Brush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
