using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>
/// One nesting strategy with its CLI/settings key, operator-facing display name, and explanation.
/// </summary>
public sealed record StrategyOption(
    NestStrategy Strategy,
    string Key,
    string DisplayName,
    string Description);

/// <summary>
/// Single source of truth for strategy descriptions shown in Setup. Copy is derived directly from
/// <see cref="NestStrategy"/>'s domain doc comments; a unit test pins that every enum member is
/// present so a future strategy cannot ship undocumented.
/// </summary>
public static class StrategyCatalog
{
    public static ImmutableArray<StrategyOption> All { get; } = ImmutableArray.Create(
        new StrategyOption(
            NestStrategy.FirstFitDecreasing,
            "ffd",
            "First fit decreasing",
            "Longest parts first; each goes into the first bar with room. Fastest, most offcut."),
        new StrategyOption(
            NestStrategy.BestFitDecreasing,
            "best-fit",
            "Best fit decreasing",
            "Longest parts first; each goes into the bar where it wastes least. Usually fewer bars."),
        new StrategyOption(
            NestStrategy.RandomizedBestFit,
            "random",
            "Randomised best fit",
            "Many seeded part orderings, best plan kept. Slowest, best yield; the same seed reproduces the plan."),
        new StrategyOption(
            NestStrategy.AutoBest,
            "auto",
            "Auto (best yield)",
            "Runs FFD, Best Fit, and Randomised Best Fit and keeps the best plan for your objective."));

    public static StrategyOption For(NestStrategy strategy) =>
        All.Single(option => option.Strategy == strategy);

    public static string DescriptionForKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return string.Empty;
        }

        foreach (StrategyOption option in All)
        {
            if (string.Equals(option.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return option.Description;
            }
        }

        return string.Empty;
    }
}
