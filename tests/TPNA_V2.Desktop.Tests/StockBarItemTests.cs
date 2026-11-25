using System;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Controls;

namespace TPNA_V2.Desktop.Tests;

[Collection("WpfSta")]
public sealed class StockBarItemTests
{
    [Fact]
    public void Segments_share_one_fill_and_a_stroke_only_on_a_shared_cut()
    {
        var segments = StockBarGeometry.Build(
            new[]
            {
                ("A", 0.0, 1000.0, false),
                ("B", 1000.0, 500.0, true),
            },
            stockLengthMm: 6000,
            viewWidth: 800);

        var items = StockBarItem.FromSegments(segments);

        Assert.Equal(2, items.Length);
        Assert.Same(items[0].Fill, items[1].Fill);
        Assert.Equal(Color.FromRgb(0x4B, 0x8D, 0xF8), Assert.IsType<SolidColorBrush>(items[0].Fill).Color);
        Assert.False(items[0].ShowLeftSeparator);
        Assert.True(items[1].ShowLeftSeparator);
        Assert.Null(items[0].Stroke);
        Assert.NotNull(items[1].Stroke);
        Assert.Equal(Color.FromRgb(0x07, 0x12, 0x26), Assert.IsType<SolidColorBrush>(items[1].Stroke).Color);
        Assert.Equal("A · 1000 mm · 0–1000 mm", items[0].Label);
        Assert.Equal("B · 500 mm · 1000–1500 mm", items[1].Label);
    }

    [Fact]
    public void A_sub_two_unit_part_keeps_the_geometry_floor()
    {
        var segments = StockBarGeometry.Build(
            new[] { ("tiny", 0.0, 0.1, false) },
            stockLengthMm: 10000,
            viewWidth: 800);

        StockBarItem item = Assert.Single(StockBarItem.FromSegments(segments));

        Assert.Equal(2, item.Width);
    }

    [Fact]
    public void Label_uses_invariant_decimal_separators()
    {
        var segment = new StockBarSegment(0, 10, "P1", 12.5, 999.25, false);

        Assert.Equal("P1 · 999.3 mm · 12.5–1011.8 mm", StockBarItem.FormatLabel(segment));
    }

    [Fact]
    public void Shared_cut_mark_is_centred_on_the_boundary_and_never_off_the_bar()
    {
        var segments = StockBarGeometry.Build(
            new[]
            {
                ("A", 0.0, 1000.0, true),
                ("B", 1000.0, 500.0, true),
            },
            stockLengthMm: 6000,
            viewWidth: 800);

        var items = StockBarItem.FromSegments(segments);

        Assert.Equal(0, items[0].CutMarkX);
        Assert.Equal(items[1].X - 1, items[1].CutMarkX);
    }

    [Fact]
    public void StockBar_tracks_selected_segment_when_SelectedInstanceId_changes()
    {
        int initialCount = -1;
        string? selectedId = null;
        int clearedCount = -1;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var segments = StockBarGeometry.Build(
                    new[] { ("A", 0.0, 1000.0, false), ("B", 1000.0, 500.0, false) },
                    stockLengthMm: 6000,
                    viewWidth: 800);
                var bar = new StockBar { Segments = StockBarItem.FromSegments(segments) };

                initialCount = bar.SelectedSegments.Count();

                bar.SelectedInstanceId = "B";
                selectedId = bar.SelectedSegments.Single().InstanceId;

                bar.SelectedInstanceId = null;
                clearedCount = bar.SelectedSegments.Count();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Equal(0, initialCount);
        Assert.Equal("B", selectedId);
        Assert.Equal(0, clearedCount);
    }
}
