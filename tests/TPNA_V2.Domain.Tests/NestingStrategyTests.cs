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

    private static string Describe(NestOutcome outcome) =>
        string.Join("|", outcome.Result!.Stocks.Select(s =>
            s.Index + ":" + string.Join(",", s.Placements.OrderBy(p => p.StartXMm).Select(p => p.InstanceId.Value))));
}
