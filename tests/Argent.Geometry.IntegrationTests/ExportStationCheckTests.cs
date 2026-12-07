using Argent.Geometry.Export;

namespace Argent.Geometry.IntegrationTests;

/// <summary>
/// Pure absolute-station checks for one stock: every placement must lie inside the stock
/// and no two placements may overlap. Unit-level (no CAD runtime, no files) so the 1e-6
/// plan epsilon is exercised exactly.
/// </summary>
public class ExportStationCheckTests
{
    private const double StockMm = 6000;

    [Fact]
    public void An_exact_fit_against_the_last_station_passes()
    {
        var items = new[]
        {
            ("A#1", 0.0, 260.0),
            ("A#2", 5740.0, 260.0),
        };

        string[] errors = ExportStationCheck.Validate(items, StockMm);

        Assert.Empty(errors);
    }

    [Fact]
    public void Six_tenths_of_growth_that_reaches_into_the_next_part_fails()
    {
        // Planned: A#1 0..260, A#2 260..520 with no gap. The measured span grew 0.6 mm,
        // which the 1 mm length gate tolerates — the station check must still catch it.
        var items = new[]
        {
            ("A#1", 0.0, 260.6),
            ("A#2", 260.0, 260.0),
        };

        string[] errors = ExportStationCheck.Validate(items, StockMm);

        string error = Assert.Single(errors);
        Assert.Contains("A#2 overlaps A#1", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_part_ending_half_a_millimetre_past_the_stock_fails()
    {
        var items = new[]
        {
            ("A#1", 5740.0, 260.5),
        };

        string[] errors = ExportStationCheck.Validate(items, StockMm);

        string error = Assert.Single(errors);
        Assert.Contains("beyond the 6000.000 mm stock", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_parts_touching_within_the_plan_epsilon_pass()
    {
        var items = new[]
        {
            ("A#1", 0.0, 260.0),
            ("A#2", 260.0 - 5e-7, 260.0),
        };

        Assert.Empty(ExportStationCheck.Validate(items, StockMm));
    }

    [Fact]
    public void A_tail_piece_within_five_micron_quantization_epsilon_passes_and_above_fails()
    {
        var withinDrift = new[]
        {
            ("A#1", 5740.0, 260.0 + 3e-6),
        };
        Assert.Empty(ExportStationCheck.Validate(withinDrift, StockMm));

        var realViolation = new[]
        {
            ("A#1", 5740.0, 260.0 + 1e-3),
        };
        Assert.Single(ExportStationCheck.Validate(realViolation, StockMm));
    }
}
