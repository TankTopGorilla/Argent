using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class NestingStrategyTests
{
    private static Job RealisticJob()
    {
        // The SQ cutting list lengths, used only as arithmetic — no CAD involved.
        return TestSupport.LengthJob(
            6000,
            interPartGapMm: 3,
            ("P1", 260, 2),
            ("P2", 1840, 2),
            ("P3", 1320, 4),
            ("P4", 1040, 2),
            ("P5", 960, 4),
            ("P6", 1760, 1),
            ("P7", 500, 4));
    }

    [Theory]
    [InlineData(NestStrategy.FirstFitDecreasing)]
    [InlineData(NestStrategy.BestFitDecreasing)]
    [InlineData(NestStrategy.RandomizedBestFit)]
    [InlineData(NestStrategy.AutoBest)]
    public void Every_strategy_produces_a_valid_complete_plan(NestStrategy strategy)
    {
        Job job = RealisticJob();

        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = strategy });

        Assert.True(outcome.IsSuccess);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result!));
        Assert.Empty(outcome.Result!.UnplacedInstanceIds);
        Assert.Equal(19, outcome.Result.Stocks.Sum(s => s.Placements.Length));
    }

    [Fact]
    public void Best_fit_places_the_SQ_cutting_list_on_four_stocks()
    {
        Job job = RealisticJob();

        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.BestFitDecreasing });

        Assert.Equal(4, outcome.Result!.Stocks.Length);
    }

    [Fact]
    public void Randomized_best_fit_is_never_worse_than_best_fit()
    {
        Job job = RealisticJob();

        int bestFitStocks = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.BestFitDecreasing })
            .Result!.Stocks.Length;
        int randomizedStocks = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.RandomizedBestFit })
            .Result!.Stocks.Length;

        Assert.True(randomizedStocks <= bestFitStocks, $"{randomizedStocks} > {bestFitStocks}");
    }

    [Fact]
    public void The_same_seed_reproduces_the_randomized_plan()
    {
        Job job = RealisticJob();
        var options = new NestingOptions { Strategy = NestStrategy.RandomizedBestFit, RandomAttempts = 8, Seed = 7 };

        string first = Describe(Nester.Nest(job, options));
        string second = Describe(Nester.Nest(job, options));

        Assert.Equal(first, second);
    }

    [Fact]
    public void Maximize_longest_remnant_prefers_a_longer_single_offcut_at_equal_stock_count()
    {
        // Total length = 10000 mm across two 6000 mm bars (total leftover always 2000 mm).
        // Descending BFD places (2600 + 2500 = 5100 -> 900 left) and (2400 + 1500 + 1000 = 4900 -> 1100 left).
        // Permuting puts (2600 + 2400 + 1000 = 6000 -> 0 left) and (2500 + 1500 = 4000 -> 2000 left).
        Job job = TestSupport.LengthJob(
            6000,
            interPartGapMm: 0,
            ("P1", 2600, 1),
            ("P2", 2500, 1),
            ("P3", 2400, 1),
            ("P4", 1500, 1),
            ("P5", 1000, 1));

        NestOutcome minStocks = Nester.Nest(job, new NestingOptions
        {
            Strategy = NestStrategy.RandomizedBestFit,
            Objective = NestObjective.MinimizeStocks,
            RandomAttempts = 64,
            Seed = 42,
        });

        NestOutcome maxRemnant = Nester.Nest(job, new NestingOptions
        {
            Strategy = NestStrategy.RandomizedBestFit,
            Objective = NestObjective.MaximizeLongestRemnant,
            RandomAttempts = 64,
            Seed = 42,
        });

        Assert.True(minStocks.IsSuccess);
        Assert.True(maxRemnant.IsSuccess);
        Assert.Equal(2, minStocks.Result!.Stocks.Length);
        Assert.Equal(2, maxRemnant.Result!.Stocks.Length);

        double minStocksLongest = minStocks.Result.Stocks.Max(s => s.LeftoverMm);
        double maxRemnantLongest = maxRemnant.Result.Stocks.Max(s => s.LeftoverMm);

        Assert.Equal(1100, minStocksLongest, 3);
        Assert.True(maxRemnantLongest > minStocksLongest,
            $"Expected MaximizeLongestRemnant ({maxRemnantLongest} mm) > MinimizeStocks ({minStocksLongest} mm)");
        Assert.Equal(2000, maxRemnantLongest, 3);
    }

    [Fact]
    public void AutoBest_picks_strictly_best_plan_across_all_constructive_strategies()
    {
        Job job = TestSupport.LengthJob(
            6000,
            interPartGapMm: 0,
            ("P1", 2600, 1),
            ("P2", 2500, 1),
            ("P3", 2400, 1),
            ("P4", 1500, 1),
            ("P5", 1000, 1));

        var maxRemnantOptions = new NestingOptions
        {
            Strategy = NestStrategy.AutoBest,
            Objective = NestObjective.MaximizeLongestRemnant,
            RandomAttempts = 64,
            Seed = 42,
        };

        NestOutcome autoOutcome = Nester.Nest(job, maxRemnantOptions);
        var benchmarks = Nester.CompareAll(job, maxRemnantOptions);

        Assert.True(autoOutcome.IsSuccess);
        double autoLongest = autoOutcome.Result!.Stocks.Max(s => s.LeftoverMm);
        double bestBenchmarkLongest = benchmarks.Max(b => b.LongestRemnantMm);
        int bestBenchmarkStocks = benchmarks.Min(b => b.Stocks);

        Assert.Equal(bestBenchmarkStocks, autoOutcome.Result.Stocks.Length);
        Assert.Equal(bestBenchmarkLongest, autoLongest, 6);
        Assert.Equal(2000, autoLongest, 3);
    }

    [Fact]
    public void CompareAll_returns_all_three_constructive_strategies_with_consistent_metrics()
    {
        Job job = RealisticJob();

        var benchmarks = Nester.CompareAll(job, new NestingOptions
        {
            Objective = NestObjective.MinimizeStocks,
            RandomAttempts = 16,
            Seed = 99,
        });

        Assert.Equal(3, benchmarks.Length);
        Assert.Equal(
            new[]
            {
                NestStrategy.FirstFitDecreasing,
                NestStrategy.BestFitDecreasing,
                NestStrategy.RandomizedBestFit,
            },
            benchmarks.Select(b => b.Strategy).ToArray());

        foreach (StrategyBenchmark benchmark in benchmarks)
        {
            Assert.True(benchmark.Stocks > 0);
            Assert.Equal(0, benchmark.Unplaced);
            Assert.InRange(benchmark.Utilization, 0.01, 1.0);
            Assert.True(benchmark.LongestRemnantMm >= 0);
            Assert.True(benchmark.TotalWasteMm >= benchmark.LongestRemnantMm - 1e-6);
        }
    }

    private static string Describe(NestOutcome outcome) =>
        string.Join("|", outcome.Result!.Stocks.Select(s =>
            s.Index + ":" + string.Join(",", s.Placements.OrderBy(p => p.StartXMm).Select(p => p.InstanceId.Value))));
}
