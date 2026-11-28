using TPNA_V2.Application;

namespace TPNA_V2.Cli.Tests;

public class StockBarGeometryTests
{
    [Fact]
    public void A_five_mm_offcut_on_a_six_metre_bar_stays_visible()
    {
        // 5 / 6000 × 1000 = 0.83 units on the bar: below the floor, so it must become 2.
        var bars = StockBarGeometry.Build(
            new[] { ("A#1", 0.0, 5.0, false) }, stockLengthMm: 6000, viewWidth: 1000);

        Assert.Equal(2.0, bars[0].Width);
    }

    [Fact]
    public void Positions_scale_linearly()
    {
        var bars = StockBarGeometry.Build(
            new[] { ("A#1", 0.0, 300.0, false), ("A#2", 403.0, 497.0, true) },
            stockLengthMm: 1000, viewWidth: 1000);

        Assert.Equal(300, bars[0].Width, 6);
        Assert.Equal(403, bars[1].X, 6);
        Assert.True(bars[1].SharedCutBefore);
    }

    [Fact]
    public void BuildStartZones_ignores_kerf_when_head_trim_is_zero_and_adds_kerf_when_positive()
    {
        StockBarStartZones noTrim = StockBarGeometry.BuildStartZones(
            startGapMm: 100, headTrimMm: 0, kerfMm: 5, stockLengthMm: 1000, viewWidth: 800);
        Assert.Equal(80.0, noTrim.StartGapWidth, 6);
        Assert.Equal(80.0, noTrim.HeadTrimX, 6);
        Assert.Equal(0.0, noTrim.HeadTrimWidth, 6);
        Assert.Equal(80.0, noTrim.EffectiveStartWidth, 6);

        StockBarStartZones withTrim = StockBarGeometry.BuildStartZones(
            startGapMm: 100, headTrimMm: 45, kerfMm: 5, stockLengthMm: 1000, viewWidth: 800);
        Assert.Equal(80.0, withTrim.StartGapWidth, 6);
        Assert.Equal(80.0, withTrim.HeadTrimX, 6);
        Assert.Equal(40.0, withTrim.HeadTrimWidth, 6);
        Assert.Equal(120.0, withTrim.EffectiveStartWidth, 6);
    }
}
