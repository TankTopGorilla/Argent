using System.Collections.Immutable;
using TPNA_V2.Application;
using TPNA_V2.Domain;

namespace TPNA_V2.Desktop.Tests;

/// <summary>
/// A deterministic result with the numbers the UI must render: 4 stocks, 19 placements and one
/// shared cut. The same shape the offscreen self-test draws.
/// </summary>
internal static class ResultsFixture
{
    public const int StockCount = 4;
    public const int PlacementCount = 19;
    public const double StockLengthMm = 6000;

    public static PrototypeResult Create()
    {
        var stocks = ImmutableArray.Create(
            Stock(1, 5, sharedCut: true),
            Stock(2, 5, sharedCut: false),
            Stock(3, 5, sharedCut: false),
            Stock(4, 4, sharedCut: false));

        var job = new JobReport(
            "job-1",
            "40x40x4",
            stocks,
            ImmutableArray<UnplacedPart>.Empty,
            19000.0 / 24000.0);

        return new PrototypeResult(
            new PrototypeRunSettings("ffd", StockLengthMm, 12, 4, 25, "STEP", 2),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);
    }

    private static StockRow Stock(int index, int count, bool sharedCut)
    {
        var rows = ImmutableArray.CreateBuilder<PlacedRow>(count);
        for (int i = 0; i < count; i++)
        {
            string id = $"s{index}p{i + 1}";
            rows.Add(new PlacedRow(
                id,
                $"def-{index}",
                1000,
                i * 1000,
                sharedCut && i == 1 ? $"s{index}p1" : null));
        }

        return new StockRow(index, rows.ToImmutable(), StockLengthMm - count * 1000, sharedCut ? 1 : 0);
    }
}
