using TPNA_V2.Application;
using TPNA_V2.Desktop.Mvvm;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>Placeholder results screen. The real bars and summary arrive in a later phase.</summary>
public sealed class ResultsViewModel : ObservableObject
{
    public ResultsViewModel(PrototypeResult? result) => Result = result;

    public PrototypeResult? Result { get; }

    public string Headline => Result is null
        ? "No completed run yet."
        : $"{Result.TotalPlaced} parts placed on {Result.TotalStocks} stock bars.";

    public string Detail => Result is null
        ? "Run a job from Setup to see its results here."
        : $"{Result.TotalUnplaced} unplaced · {Result.TotalBlocked} blocked · " +
          $"{Result.TotalCommonCuts} common cuts";
}
