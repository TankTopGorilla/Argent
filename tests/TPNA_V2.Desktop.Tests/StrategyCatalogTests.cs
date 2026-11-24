using System;
using System.Linq;
using TPNA_V2.Application;
using TPNA_V2.Desktop.ViewModels;
using TPNA_V2.Domain;

namespace TPNA_V2.Desktop.Tests;

/// <summary>
/// Pins completeness of strategy explanations: a future <see cref="NestStrategy"/> enum member
/// cannot ship without a display name, CLI key, and operator-facing description.
/// </summary>
public sealed class StrategyCatalogTests
{
    [Fact]
    public void Every_nest_strategy_member_has_a_non_empty_display_name_key_and_explanation()
    {
        NestStrategy[] members = Enum.GetValues<NestStrategy>();
        Assert.Equal(members.Length, StrategyCatalog.All.Length);

        foreach (NestStrategy strategy in members)
        {
            StrategyOption option = StrategyCatalog.For(strategy);
            Assert.Equal(strategy, option.Strategy);
            Assert.False(string.IsNullOrWhiteSpace(option.Key), $"{strategy} has empty CLI key");
            Assert.False(string.IsNullOrWhiteSpace(option.DisplayName), $"{strategy} has empty display name");
            Assert.False(string.IsNullOrWhiteSpace(option.Description), $"{strategy} has empty explanation");
        }
    }

    [Fact]
    public void Setup_strategy_description_follows_the_selected_strategy()
    {
        var vm = new SetupViewModel(() => null, new AppSettings(Strategy: "best-fit"));

        string bestFit = vm.StrategyDescription;
        Assert.False(string.IsNullOrWhiteSpace(bestFit));

        vm.Strategy = "ffd";
        string ffd = vm.StrategyDescription;
        Assert.False(string.IsNullOrWhiteSpace(ffd));
        Assert.NotEqual(bestFit, ffd);

        vm.Strategy = "random";
        string random = vm.StrategyDescription;
        Assert.False(string.IsNullOrWhiteSpace(random));
        Assert.NotEqual(bestFit, random);
        Assert.NotEqual(ffd, random);
    }
}
