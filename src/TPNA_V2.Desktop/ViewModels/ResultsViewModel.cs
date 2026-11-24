using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Controls;
using TPNA_V2.Desktop.Mvvm;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>One summary tile: a label and its already-formatted value.</summary>
public sealed record SummaryCard(string Label, string Value);

/// <summary>One row of a stock's placements table.</summary>
public sealed record PlacementLine(
    string InstanceId,
    string Length,
    string LeftCut,
    string RightCut,
    string Start,
    string End,
    string SharedCut);

/// <summary>One stock with its bar segments, zone coordinates, remnant note, and ordered placements.</summary>
public sealed class StockResultView : ObservableObject
{
    private readonly Action<string, int>? _inspectStockIn3D;
    private PlacementLine? _selectedPlacement;

    public StockResultView(
        int index,
        string jobId,
        string title,
        string meta,
        string remnantSummary,
        ImmutableArray<StockBarItem> segments,
        ImmutableArray<PlacementLine> placements,
        double startGapWidth = 0,
        double rightClampX = 0,
        double rightClampWidth = 0,
        double remnantX = 0,
        double remnantWidth = 0,
        Action<string, int>? inspectStockIn3D = null)
    {
        Index = index;
        JobId = jobId;
        Title = title;
        Meta = meta;
        RemnantSummary = remnantSummary;
        Segments = segments;
        Placements = placements;
        StartGapWidth = startGapWidth;
        RightClampX = rightClampX;
        RightClampWidth = rightClampWidth;
        RemnantX = remnantX;
        RemnantWidth = remnantWidth;
        _inspectStockIn3D = inspectStockIn3D;

        SelectInstanceCommand = new RelayCommand(SelectInstance);
        InspectStockIn3DCommand = new RelayCommand(
            () => _inspectStockIn3D?.Invoke(JobId, Index),
            () => _inspectStockIn3D is not null);
    }

    public int Index { get; }

    public string JobId { get; }

    public string Title { get; }

    public string Meta { get; }

    public string RemnantSummary { get; }

    public ImmutableArray<StockBarItem> Segments { get; }

    public ImmutableArray<PlacementLine> Placements { get; }

    public double StartGapWidth { get; }

    public double RightClampX { get; }

    public double RightClampWidth { get; }

    public double RemnantX { get; }

    public double RemnantWidth { get; }

    /// <summary>The selected placement row, kept in sync with the 2D <see cref="StockBar"/>.</summary>
    public PlacementLine? SelectedPlacement
    {
        get => _selectedPlacement;
        set
        {
            if (SetProperty(ref _selectedPlacement, value))
            {
                OnPropertyChanged(nameof(SelectedInstanceId));
            }
        }
    }

    /// <summary>Instance id of <see cref="SelectedPlacement"/>, bound to <see cref="StockBar.SelectedInstanceId"/>.</summary>
    public string? SelectedInstanceId => _selectedPlacement?.InstanceId;

    /// <summary>Selects the placement row whose <see cref="PlacementLine.InstanceId"/> matches the parameter.</summary>
    public RelayCommand SelectInstanceCommand { get; }

    /// <summary>Opens this stock in the 3D preview screen.</summary>
    public RelayCommand InspectStockIn3DCommand { get; }

    private void SelectInstance(object? parameter)
    {
        if (parameter is not string instanceId || string.IsNullOrEmpty(instanceId))
        {
            SelectedPlacement = null;
            return;
        }

        SelectedPlacement = Placements.FirstOrDefault(
            p => string.Equals(p.InstanceId, instanceId, StringComparison.Ordinal));
    }
}

/// <summary>One item on the attention list, with the reason it needs attention.</summary>
public sealed record AttentionItem(string Kind, string Title, string Reason);

/// <summary>Side-by-side strategy comparison outcomes for a single job.</summary>
public sealed record StrategyComparisonGroup(
    string JobId,
    string CrossSection,
    ImmutableArray<StrategySummary> Rows);

/// <summary>
/// The results screen: summary counts, one native stock bar per stock with its placements, and
/// everything that did not make it into a stock with the reason. All formatting happens here so
/// the view binds plain strings and stays free of arithmetic.
/// </summary>
public sealed class ResultsViewModel : ObservableObject
{
    /// <summary>The bar's drawing width in device units; <see cref="StockBarGeometry"/> scales to it.</summary>
    public const double BarWidth = 800;

    private readonly string _outputDirectory;
    private readonly Action<string> _openFile;
    private readonly string _remnantsPath;
    private string _remnantsSavedMessage = string.Empty;

    public ResultsViewModel(
        PrototypeResult? result,
        string? outputDirectory = null,
        Action<string>? openFile = null,
        string? remnantsStorePath = null)
    {
        _outputDirectory = outputDirectory ?? string.Empty;
        _openFile = openFile ?? OpenWithShell;
        _remnantsPath = string.IsNullOrWhiteSpace(remnantsStorePath)
            ? RemnantInventoryStore.DefaultPath
            : remnantsStorePath;

        Result = result;
        Summary = BuildSummary(result);
        Stocks = BuildStocks(result, RaiseInspectStockIn3D);
        Attention = BuildAttention(result);
        StrategyComparisons = BuildStrategyComparisons(result);
        OpenHtmlReportCommand = new RelayCommand(OpenHtmlReport, CanOpenHtmlReport);
        SaveRemnantsCommand = new RelayCommand(SaveRemnants, CanSaveRemnants);
        InspectStockIn3DCommand = new RelayCommand(InspectStockIn3D);
    }

    /// <summary>Raised when the operator asks to inspect a specific stock in the 3D preview.</summary>
    public event EventHandler<(string JobId, int StockIndex)>? InspectStockIn3DRequested;

    /// <summary>Raised after reusable remnants from this result are saved to the rack inventory.</summary>
    public event EventHandler? RemnantsSaved;

    public PrototypeResult? Result { get; }

    public bool HasResult => Result is not null;

    public bool IsEmpty => Result is null;

    /// <summary>Opens the generated <c>report.html</c> in the default browser when present.</summary>
    public RelayCommand OpenHtmlReportCommand { get; }

    /// <summary>Saves reusable remnants from this run to the persistent rack inventory.</summary>
    public RelayCommand SaveRemnantsCommand { get; }

    /// <summary>Opens the given <see cref="StockResultView"/> (or tuple) in the 3D preview.</summary>
    public RelayCommand InspectStockIn3DCommand { get; }

    /// <summary>Confirmation banner text after saving remnants to the rack inventory.</summary>
    public string RemnantsSavedMessage
    {
        get => _remnantsSavedMessage;
        private set
        {
            if (SetProperty(ref _remnantsSavedMessage, value))
            {
                OnPropertyChanged(nameof(HasRemnantsSavedMessage));
            }
        }
    }

    public bool HasRemnantsSavedMessage => !string.IsNullOrEmpty(_remnantsSavedMessage);

    /// <summary>Summary tiles in reading order; empty before the first completed run.</summary>
    public ImmutableArray<SummaryCard> Summary { get; }

    public ImmutableArray<StockResultView> Stocks { get; }

    public ImmutableArray<AttentionItem> Attention { get; }

    /// <summary>Side-by-side strategy comparisons populated when multi-strategy (auto) nesting ran.</summary>
    public ImmutableArray<StrategyComparisonGroup> StrategyComparisons { get; }

    public bool HasStrategyComparisons => !StrategyComparisons.IsDefaultOrEmpty;

    public string Headline => Result is null
        ? "No completed run yet."
        : $"{Result.TotalPlaced} parts placed on {Result.TotalStocks} stock bars.";

    public string Detail => Result is null
        ? "Run a job from Setup to see its results here."
        : $"{Result.TotalUnplaced} unplaced · {Result.TotalBlocked} blocked · " +
          $"{Result.TotalCommonCuts} {Plural(Result.TotalCommonCuts, "common cut", "common cuts")}";

    /// <summary>Shown inside the attention section only when a result exists and nothing needs attention.</summary>
    public string AttentionSummary => Result is not null && Attention.Length == 0
        ? "No parts need attention."
        : string.Empty;

    private string HtmlReportPath => string.IsNullOrWhiteSpace(_outputDirectory)
        ? string.Empty
        : Path.Combine(_outputDirectory, "report.html");

    private bool CanOpenHtmlReport() =>
        !string.IsNullOrWhiteSpace(HtmlReportPath) && File.Exists(HtmlReportPath);

    private void OpenHtmlReport()
    {
        if (!CanOpenHtmlReport())
        {
            return;
        }

        _openFile(HtmlReportPath);
    }

    private bool CanSaveRemnants() => Result?.TotalRemnants > 0;

    private void SaveRemnants()
    {
        if (Result is null || Result.TotalRemnants <= 0)
        {
            return;
        }

        ImmutableArray<RemnantStockItem> added = RemnantInventoryStore.AddFromResult(_remnantsPath, Result);
        if (added.IsDefaultOrEmpty)
        {
            return;
        }

        string ids = added.Length <= 3
            ? string.Join(", ", added.Select(item => item.Id))
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{string.Join(", ", added.Take(3).Select(item => item.Id))} +{added.Length - 3} more");

        RemnantsSavedMessage = string.Create(
            CultureInfo.InvariantCulture,
            $"Saved {added.Length} reusable {Plural(added.Length, "remnant", "remnants")} to rack inventory ({ids})");

        RemnantsSaved?.Invoke(this, EventArgs.Empty);
    }

    private static ImmutableArray<StrategyComparisonGroup> BuildStrategyComparisons(PrototypeResult? result)
    {
        if (result is null)
        {
            return ImmutableArray<StrategyComparisonGroup>.Empty;
        }

        var groups = ImmutableArray.CreateBuilder<StrategyComparisonGroup>();
        foreach (JobReport job in result.Jobs)
        {
            if (!job.StrategyComparisons.IsDefaultOrEmpty)
            {
                groups.Add(new StrategyComparisonGroup(job.JobId, job.CrossSection, job.StrategyComparisons));
            }
        }

        return groups.ToImmutable();
    }

    private static void OpenWithShell(string path)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
        });
    }

    private static string Plural(int count, string singular, string plural) =>
        count == 1 ? singular : plural;

    private static ImmutableArray<SummaryCard> BuildSummary(PrototypeResult? result)
    {
        if (result is null)
        {
            return ImmutableArray<SummaryCard>.Empty;
        }

        return ImmutableArray.Create(
            new SummaryCard("Stocks", Int(result.TotalStocks)),
            new SummaryCard("Placed", Int(result.TotalPlaced)),
            new SummaryCard("Unplaced", Int(result.TotalUnplaced)),
            new SummaryCard("Blocked", Int(result.TotalBlocked)),
            new SummaryCard("Review", Int(result.TotalReviewQuantity)),
            new SummaryCard("Utilization", Pct(OverallUtilization(result))),
            new SummaryCard("Shared cuts", Int(result.TotalCommonCuts)));
    }

    private void RaiseInspectStockIn3D(string jobId, int stockIndex) =>
        InspectStockIn3DRequested?.Invoke(this, (jobId, stockIndex));

    private void InspectStockIn3D(object? parameter)
    {
        switch (parameter)
        {
            case StockResultView stock:
                RaiseInspectStockIn3D(stock.JobId, stock.Index);
                break;
            case ValueTuple<string, int> target:
                RaiseInspectStockIn3D(target.Item1, target.Item2);
                break;
        }
    }

    private static ImmutableArray<StockResultView> BuildStocks(
        PrototypeResult? result,
        Action<string, int> inspectStockIn3D)
    {
        if (result is null)
        {
            return ImmutableArray<StockResultView>.Empty;
        }

        var stocks = ImmutableArray.CreateBuilder<StockResultView>();
        double startGapMm = Math.Max(0, result.Settings.StartGapMm);
        double rightClampMm = Math.Max(0, result.Settings.RightClampDeadzoneMm);

        foreach (JobReport job in result.Jobs)
        {
            foreach (StockRow stock in job.Stocks)
            {
                double stockLengthMm = stock.StockLengthMm > 0
                    ? stock.StockLengthMm
                    : result.Settings.StockLengthMm;

                PlacedRow[] rows = stock.Placements.OrderBy(p => p.StartMm).ToArray();

                var segments = StockBarGeometry.Build(
                    rows.Select(p => (
                        p.InstanceId,
                        p.StartMm,
                        p.LengthMm,
                        SharedCutBefore: p.CommonCutPartnerId is not null)),
                    stockLengthMm,
                    BarWidth);

                var placements = ImmutableArray.CreateBuilder<PlacementLine>(rows.Length);
                foreach (PlacedRow row in rows)
                {
                    placements.Add(new PlacementLine(
                        row.InstanceId,
                        Mm(row.LengthMm),
                        FormatCut(row.LeftEnd),
                        FormatCut(row.RightEnd),
                        Mm(row.StartMm),
                        Mm(row.StartMm + row.LengthMm),
                        row.CommonCutPartnerId is null ? string.Empty : "shared"));
                }

                double used = rows.Sum(p => p.LengthMm);
                string meta = string.Create(CultureInfo.InvariantCulture,
                    $"{used:0.#} / {stockLengthMm:0.#} mm used · {stock.CommonCutCount} {Plural(stock.CommonCutCount, "shared cut", "shared cuts")}");

                double startGapWidth = startGapMm > 0 && stockLengthMm > 0
                    ? Math.Min(BarWidth, startGapMm / stockLengthMm * BarWidth)
                    : 0;
                double rightClampWidth = rightClampMm > 0 && stockLengthMm > 0
                    ? Math.Min(BarWidth, rightClampMm / stockLengthMm * BarWidth)
                    : 0;
                double rightClampX = rightClampWidth > 0
                    ? Math.Max(0, BarWidth - rightClampWidth)
                    : 0;

                double remnantMm = stock.RemnantMm is double rem && rem > 0 ? rem : 0;
                double rightEdgeX = BarWidth - rightClampWidth;
                double remnantWidth = remnantMm > 0 && stockLengthMm > 0
                    ? Math.Min(rightEdgeX, remnantMm / stockLengthMm * BarWidth)
                    : 0;
                double remnantX = remnantWidth > 0
                    ? Math.Max(0, rightEdgeX - remnantWidth)
                    : 0;

                stocks.Add(new StockResultView(
                    stock.Index,
                    job.JobId,
                    $"Stock {stock.Index} · {job.JobId}",
                    meta,
                    FormatRemnantSummary(stock, result.Settings),
                    StockBarItem.FromSegments(segments),
                    placements.ToImmutable(),
                    startGapWidth,
                    rightClampX,
                    rightClampWidth,
                    remnantX,
                    remnantWidth,
                    inspectStockIn3D));
            }
        }

        return stocks.ToImmutable();
    }

    private static string FormatCut(EndCutDto? end) =>
        end is null ? "—" : end.Describe();

    private static string FormatRemnantSummary(StockRow stock, PrototypeRunSettings settings)
    {
        if (stock.RemnantMm is double rem && rem > 0)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"Reusable remnant: {Mm(rem)} mm (back on rack)");
        }

        if (stock.RemnantMm is not null)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"Scrap waste: {Mm(stock.WasteMm)} mm (below {Mm(settings.RemnantThresholdMm)} mm min)");
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"Leftover: {Mm(stock.WasteMm)} mm");
    }

    private static ImmutableArray<AttentionItem> BuildAttention(PrototypeResult? result)
    {
        if (result is null)
        {
            return ImmutableArray<AttentionItem>.Empty;
        }

        var items = ImmutableArray.CreateBuilder<AttentionItem>();

        foreach (JobReport job in result.Jobs)
        {
            foreach (var part in job.Unplaced)
            {
                items.Add(new AttentionItem(
                    "Unplaced",
                    $"{part.InstanceId} · {Mm(part.LengthMm)} mm",
                    part.Reason));
            }
        }

        foreach (DefinitionReport definition in result.Definitions.Where(d => !d.PlacementReady))
        {
            string reason = definition.Failures.Length > 0
                ? string.Join("; ", definition.Failures)
                : definition.Warnings.Length > 0
                    ? string.Join("; ", definition.Warnings)
                    : "not placement-ready";

            items.Add(new AttentionItem(
                "Review",
                $"{definition.Name} ({definition.DefinitionId}) · qty {definition.Quantity}",
                reason));
        }

        foreach (BlockedDefinition blocked in result.Blocked)
        {
            items.Add(new AttentionItem(
                "Blocked",
                $"{blocked.Name} ({blocked.DefinitionId}) · qty {blocked.Quantity}",
                blocked.Reason));
        }

        foreach (string warning in result.Warnings)
        {
            items.Add(new AttentionItem("Warning", warning, string.Empty));
        }

        return items.ToImmutable();
    }

    /// <summary>Placed length over actual per-stock bar capacity across all jobs.</summary>
    private static double OverallUtilization(PrototypeResult result)
    {
        double capacity = result.Jobs.Sum(j => j.Stocks.Sum(
            s => s.StockLengthMm > 0 ? s.StockLengthMm : result.Settings.StockLengthMm));
        if (capacity <= 0)
        {
            return 0;
        }

        double used = result.Jobs.Sum(j => j.Stocks.Sum(s => s.Placements.Sum(p => p.LengthMm)));
        return used / capacity;
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Pct(double value) => value.ToString("0.0%", CultureInfo.InvariantCulture);
}
