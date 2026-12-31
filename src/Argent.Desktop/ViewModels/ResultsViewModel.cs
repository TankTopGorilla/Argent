using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Argent.Application;
using Argent.Desktop.Controls;
using Argent.Desktop.Localization;
using Argent.Desktop.Mvvm;

namespace Argent.Desktop.ViewModels;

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
    string SharedCut,
    bool IsReversed = false,
    string Orientation = "",
    double RollDegrees = 0,
    bool IsTailPiece = false,
    string TailBadge = "",
    bool IsInterlocked = false,
    double InterlockRecoveredMm = 0)
{
    /// <summary>True whenever the part is flipped, rolled, or both.</summary>
    public bool HasOrientation => !string.IsNullOrEmpty(Orientation);
}

/// <summary>One cut-angle display choice shown on the results screen.</summary>
public sealed record AngleDisplayOption(CutAngleDisplayMode Value, string DisplayName);

/// <summary>One material pricing basis choice shown in the material estimator.</summary>
public sealed record PricingModeOption(MaterialPricingMode Value, string DisplayName);

/// <summary>One formatted purchasing row for the Material &amp; Purchasing Summary table.</summary>
public sealed record PurchasingLineView(
    string CrossSection,
    string BarLength,
    string Bars,
    string TotalLengthM,
    string SingleBarWeightKg,
    string TotalWeightKg,
    string EstimatedCost,
    string Material = "");

/// <summary>One stock with its bar segments, zone coordinates, remnant note, and ordered placements.</summary>
public sealed class StockResultView : ObservableObject
{
    private readonly Action<string, int>? _inspectStockIn3D;
    private ImmutableArray<PlacementLine> _placements;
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
        Action<string, int>? inspectStockIn3D = null,
        double headTrimX = 0,
        double headTrimWidth = 0,
        double intermediateScrapX = 0,
        double intermediateScrapWidth = 0,
        string intermediateGapTooltip = "",
        string remnantTooltip = "Reusable remnant",
        bool hasTailPiece = false,
        string tailOperatorNotice = "")
    {
        Index = index;
        JobId = jobId;
        Title = title;
        Meta = meta;
        RemnantSummary = remnantSummary;
        Segments = segments;
        _placements = placements;
        StartGapWidth = startGapWidth;
        HeadTrimX = headTrimX;
        HeadTrimWidth = headTrimWidth;
        RightClampX = rightClampX;
        RightClampWidth = rightClampWidth;
        RemnantX = remnantX;
        RemnantWidth = remnantWidth;
        IntermediateScrapX = intermediateScrapX;
        IntermediateScrapWidth = intermediateScrapWidth;
        IntermediateGapTooltip = intermediateGapTooltip;
        RemnantTooltip = remnantTooltip;
        HasTailPiece = hasTailPiece;
        TailOperatorNotice = tailOperatorNotice;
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

    public ImmutableArray<PlacementLine> Placements => _placements;

    internal void SetPlacements(ImmutableArray<PlacementLine> placements)
    {
        string? selectedId = _selectedPlacement?.InstanceId;
        _placements = placements;
        OnPropertyChanged(nameof(Placements));
        if (selectedId is not null)
        {
            SelectedPlacement = _placements.FirstOrDefault(
                p => string.Equals(p.InstanceId, selectedId, StringComparison.Ordinal));
        }
    }

    public double StartGapWidth { get; }

    public double HeadTrimX { get; }

    public double HeadTrimWidth { get; }

    public double RightClampX { get; }

    public double RightClampWidth { get; }

    public double RemnantX { get; }

    public double RemnantWidth { get; }

    public double IntermediateScrapX { get; }

    public double IntermediateScrapWidth { get; }

    public string IntermediateGapTooltip { get; }

    public string RemnantTooltip { get; }

    public bool HasTailPiece { get; }

    public string TailOperatorNotice { get; }

    public bool HasTailOperatorNotice => !string.IsNullOrEmpty(TailOperatorNotice);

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

    private static ImmutableArray<AngleDisplayOption> BuildAngleDisplayOptions() => ImmutableArray.Create(
        new AngleDisplayOption(CutAngleDisplayMode.NormalVsAxis, Loc.Current["Results.AngleNormal"]),
        new AngleDisplayOption(CutAngleDisplayMode.SawSetting, Loc.Current["Results.AngleSaw"]),
        new AngleDisplayOption(CutAngleDisplayMode.Both, Loc.Current["Results.AngleBoth"]));

    private static ImmutableArray<PricingModeOption> BuildPricingModeOptions() => ImmutableArray.Create(
        new PricingModeOption(MaterialPricingMode.PerKg, Loc.Current["Results.PricingPerKg"]),
        new PricingModeOption(MaterialPricingMode.PerMeter, Loc.Current["Results.PricingPerMeter"]));

    private readonly string _outputDirectory;
    private readonly Action<string> _openFile;
    private readonly string _remnantsPath;
    private readonly Action<CutAngleDisplayMode, MaterialSpec>? _onPreferencesChanged;
    private ImmutableArray<SummaryCard> _summary;
    private ImmutableArray<StockResultView> _stocks;
    private ImmutableArray<AttentionItem> _attention;
    private ImmutableArray<AngleDisplayOption> _angleDisplayOptions;
    private ImmutableArray<PricingModeOption> _pricingModeOptions;
    private string _remnantsSavedMessage = string.Empty;
    private string _shopOutputBanner = string.Empty;
    private bool _isShopOutputError;
    private CutAngleDisplayMode _angleDisplayMode;
    private string _selectedMaterialKey;
    private double _densityKgPerM3;
    private MaterialPricingMode _pricingMode;
    private double _unitPrice;
    private string _currencySymbol;
    private MaterialEstimate? _estimate;
    private ImmutableArray<PurchasingLineView> _purchasingLines = ImmutableArray<PurchasingLineView>.Empty;

    public ResultsViewModel(
        PrototypeResult? result,
        string? outputDirectory = null,
        Action<string>? openFile = null,
        string? remnantsStorePath = null,
        CutAngleDisplayMode initialAngleDisplayMode = CutAngleDisplayMode.NormalVsAxis,
        MaterialSpec? initialMaterialSpec = null,
        Action<CutAngleDisplayMode, MaterialSpec>? onPreferencesChanged = null)
    {
        _outputDirectory = outputDirectory ?? string.Empty;
        _openFile = openFile ?? OpenWithShell;
        _remnantsPath = string.IsNullOrWhiteSpace(remnantsStorePath)
            ? RemnantInventoryStore.DefaultPath
            : remnantsStorePath;
        _onPreferencesChanged = onPreferencesChanged;

        _angleDisplayMode = Enum.IsDefined(initialAngleDisplayMode)
            ? initialAngleDisplayMode
            : CutAngleDisplayMode.NormalVsAxis;

        if (initialMaterialSpec is not null)
        {
            MaterialPreset preset = MaterialEstimator.FindPreset(initialMaterialSpec.MaterialKey);
            _selectedMaterialKey = preset.Key;
            _densityKgPerM3 = double.IsFinite(initialMaterialSpec.DensityKgPerM3) && initialMaterialSpec.DensityKgPerM3 >= 0
                ? initialMaterialSpec.DensityKgPerM3
                : preset.DensityKgPerM3;
            _pricingMode = initialMaterialSpec.PricingMode is MaterialPricingMode.PerKg or MaterialPricingMode.PerMeter
                ? initialMaterialSpec.PricingMode
                : MaterialPricingMode.PerKg;
            _unitPrice = double.IsFinite(initialMaterialSpec.UnitPrice) && initialMaterialSpec.UnitPrice >= 0
                ? initialMaterialSpec.UnitPrice
                : 0;
            _currencySymbol = string.IsNullOrEmpty(initialMaterialSpec.CurrencySymbol)
                ? "$"
                : initialMaterialSpec.CurrencySymbol;
        }
        else
        {
            _selectedMaterialKey = MaterialEstimator.DefaultMaterialKey;
            _densityKgPerM3 = MaterialEstimator.DefaultDensityKgPerM3;
            _pricingMode = MaterialPricingMode.PerKg;
            _unitPrice = 0;
            _currencySymbol = "$";
        }

        Result = result;
        _angleDisplayOptions = BuildAngleDisplayOptions();
        _pricingModeOptions = BuildPricingModeOptions();
        _summary = BuildSummary(result);
        _stocks = BuildStocks(result, _angleDisplayMode, RaiseInspectStockIn3D);
        _attention = BuildAttention(result);
        StrategyComparisons = BuildStrategyComparisons(result);
        OpenHtmlReportCommand = new RelayCommand(OpenHtmlReport, CanOpenHtmlReport);
        OpenLabelsCommand = new RelayCommand(OpenLabels, CanWriteShopOutputs);
        ExportCsvCommand = new RelayCommand(ExportCsv, CanWriteShopOutputs);
        SaveRemnantsCommand = new RelayCommand(SaveRemnants, CanSaveRemnants);
        InspectStockIn3DCommand = new RelayCommand(InspectStockIn3D);

        RecalculateEstimate(notify: false);
        PropertyChangedEventManager.AddHandler(Loc.Current, OnLanguageChanged, nameof(Loc.Language));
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

    /// <summary>Generates and opens the print-ready <c>labels.html</c> sticker sheet.</summary>
    public RelayCommand OpenLabelsCommand { get; }

    /// <summary>Exports <c>cutlist.csv</c> and <c>purchasing.csv</c> to the output folder.</summary>
    public RelayCommand ExportCsvCommand { get; }

    /// <summary>Saves reusable remnants from this run to the persistent rack inventory.</summary>
    public RelayCommand SaveRemnantsCommand { get; }

    /// <summary>Opens the given <see cref="StockResultView"/> (or tuple) in the 3D preview.</summary>
    public RelayCommand InspectStockIn3DCommand { get; }

    /// <summary>Selectable cut-angle conventions for the live cut-schedule toggle.</summary>
    public IReadOnlyList<AngleDisplayOption> AngleDisplayOptions => _angleDisplayOptions;

    /// <summary>Active cut-angle display convention; changing it updates all placement rows live.</summary>
    public CutAngleDisplayMode AngleDisplayMode
    {
        get => _angleDisplayMode;
        set
        {
            if (!Enum.IsDefined(value) || !SetProperty(ref _angleDisplayMode, value))
            {
                return;
            }

            OnPropertyChanged(nameof(AngleConventionNote));
            RefreshPlacementAngles();
            NotifyPreferencesChanged();
        }
    }

    /// <summary>Operator explanation of the active cut-angle convention.</summary>
    public string AngleConventionNote => Loc.Current.Language == Loc.Turkish
        ? _angleDisplayMode switch
        {
            CutAngleDisplayMode.NormalVsAxis =>
                "Kesim açıları kesim düzlemi normali ile profil ekseni arasındadır (0° = düz, testere = 90° - normal).",
            CutAngleDisplayMode.SawSetting =>
                "Kesim açıları testere açısı olarak gösterilir (90° = düz, testere = 90° - normal).",
            CutAngleDisplayMode.Both =>
                "Kesim açıları hem eksen normalini (0° = düz) hem testere ayarını (90° = düz) gösterir.",
            _ => "Kesim açıları kesim düzlemi normali ile profil ekseni arasındadır (0° = düz, testere = 90° - normal).",
        }
        : _angleDisplayMode switch
        {
            CutAngleDisplayMode.NormalVsAxis =>
                "Cut angles are cut-plane normal vs. tube axis (0° = square, saw = 90° - normal).",
            CutAngleDisplayMode.SawSetting =>
                "Cut angles are shown as saw-setting degrees (90° = square, saw = 90° - normal).",
            CutAngleDisplayMode.Both =>
                "Cut angles show both normal-vs-axis (0° = square) and saw setting (90° = square).",
            _ => "Cut angles are cut-plane normal vs. tube axis (0° = square, saw = 90° - normal).",
        };

    /// <summary>Built-in material density presets.</summary>
    public ImmutableArray<MaterialPreset> MaterialPresets => MaterialEstimator.Presets;

    /// <summary>Selected material preset key (<c>"s235"</c>, <c>"ss304"</c>, <c>"al6061"</c>, or <c>"custom"</c>).</summary>
    public string SelectedMaterialKey
    {
        get => _selectedMaterialKey;
        set
        {
            MaterialPreset preset = MaterialEstimator.FindPreset(value);
            if (!SetProperty(ref _selectedMaterialKey, preset.Key))
            {
                return;
            }

            if (!string.Equals(preset.Key, "custom", StringComparison.OrdinalIgnoreCase))
            {
                SetProperty(ref _densityKgPerM3, preset.DensityKgPerM3, nameof(DensityKgPerM3));
            }

            RecalculateEstimate();
            NotifyPreferencesChanged();
        }
    }

    /// <summary>Material density in kg/m³ used for live weight estimation.</summary>
    public double DensityKgPerM3
    {
        get => _densityKgPerM3;
        set
        {
            if (!SetProperty(ref _densityKgPerM3, value))
            {
                return;
            }

            if (!string.Equals(_selectedMaterialKey, "custom", StringComparison.OrdinalIgnoreCase))
            {
                MaterialPreset currentPreset = MaterialEstimator.FindPreset(_selectedMaterialKey);
                if (!currentPreset.DensityKgPerM3.Equals(value))
                {
                    SetProperty(ref _selectedMaterialKey, "custom", nameof(SelectedMaterialKey));
                }
            }

            RecalculateEstimate();
            NotifyPreferencesChanged();
        }
    }

    /// <summary>Selectable supplier pricing bases.</summary>
    public IReadOnlyList<PricingModeOption> PricingModeOptions => _pricingModeOptions;

    /// <summary>Whether raw bar cost is calculated per kilogram or per meter.</summary>
    public MaterialPricingMode PricingMode
    {
        get => _pricingMode;
        set
        {
            if (value is not (MaterialPricingMode.PerKg or MaterialPricingMode.PerMeter)
                || !SetProperty(ref _pricingMode, value))
            {
                return;
            }

            RecalculateEstimate();
            NotifyPreferencesChanged();
        }
    }

    /// <summary>Supplier unit price (per kg or per meter according to <see cref="PricingMode"/>).</summary>
    public double UnitPrice
    {
        get => _unitPrice;
        set
        {
            if (!SetProperty(ref _unitPrice, value))
            {
                return;
            }

            RecalculateEstimate();
            NotifyPreferencesChanged();
        }
    }

    /// <summary>Currency prefix rendered in cost KPIs, purchasing rows, and HTML report.</summary>
    public string CurrencySymbol
    {
        get => _currencySymbol;
        set
        {
            string normalized = value ?? string.Empty;
            if (!SetProperty(ref _currencySymbol, normalized))
            {
                return;
            }

            RecalculateEstimate();
            NotifyPreferencesChanged();
        }
    }

    /// <summary>Current deterministic material weight and purchasing estimate, or null when no result is loaded.</summary>
    public MaterialEstimate? Estimate => _estimate;

    public string PurchasedWeightText => _estimate is null ? "—" : FormatKg(_estimate.TotalPurchasedWeightKg);

    public string NetWeightText => _estimate is null ? "—" : FormatKg(_estimate.NetPartWeightKg);

    public string RemnantWeightText => _estimate is null ? "—" : FormatKg(_estimate.RemnantWeightKg);

    public string ScrapWeightText => _estimate is null ? "—" : FormatKg(_estimate.ScrapWeightKg);

    public string TotalCostText => _estimate is null ? "—" : FormatCurrency(_estimate.TotalCost);

    public string ScrapCostText => _estimate is null ? "—" : FormatCurrency(_estimate.ScrapCost);

    /// <summary>Formatted purchasing rows grouped by (cross-section, bar length).</summary>
    public ImmutableArray<PurchasingLineView> PurchasingLines => _purchasingLines;

    public bool HasPurchasingLines => !_purchasingLines.IsDefaultOrEmpty;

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

    /// <summary>Confirmation or error banner text after shop-floor output actions.</summary>
    public string ShopOutputBanner
    {
        get => _shopOutputBanner;
        private set
        {
            if (SetProperty(ref _shopOutputBanner, value))
            {
                OnPropertyChanged(nameof(HasShopOutputBanner));
            }
        }
    }

    public bool HasShopOutputBanner => !string.IsNullOrEmpty(_shopOutputBanner);

    /// <summary>True when <see cref="ShopOutputBanner"/> reports a file-I/O or shell-launch error.</summary>
    public bool IsShopOutputError
    {
        get => _isShopOutputError;
        private set => SetProperty(ref _isShopOutputError, value);
    }

    /// <summary>Summary tiles in reading order; empty before the first completed run.</summary>
    public ImmutableArray<SummaryCard> Summary => _summary;

    public ImmutableArray<StockResultView> Stocks => _stocks;

    public ImmutableArray<AttentionItem> Attention => _attention;

    /// <summary>Side-by-side strategy comparisons populated when multi-strategy (auto) nesting ran.</summary>
    public ImmutableArray<StrategyComparisonGroup> StrategyComparisons { get; }

    public bool HasStrategyComparisons => !StrategyComparisons.IsDefaultOrEmpty;

    public bool HasHeadTrim => Result is { Settings.HeadTrimMm: > 0 };

    public bool HasTailRecovery => Result is { TotalTailPieces: > 0 };

    public bool HasInterlocks => !_stocks.IsDefaultOrEmpty && _stocks.Any(s => s.Placements.Any(p => p.IsInterlocked));

    public string Headline => Loc.Current.Language == Loc.Turkish
        ? (Result is null
            ? "Henüz tamamlanan bir iş yok."
            : $"{Result.TotalPlaced} parça, {Result.TotalStocks} stok boyuna yerleştirildi.")
        : (Result is null
            ? "No completed run yet."
            : $"{Result.TotalPlaced} parts placed on {Result.TotalStocks} stock bars.");

    public string Detail => Loc.Current.Language == Loc.Turkish
        ? (Result is null
            ? "Sonuçları burada görmek için Kurulum ekranından bir iş çalıştırın."
            : $"{Result.TotalUnplaced} yerleşmeyen · {Result.TotalBlocked} engellenen · " +
              $"{Result.TotalCommonCuts} ortak kesim" +
              (Result.Settings.HeadTrimMm > 0
                  ? $" · baş kesim {Mm(Result.Settings.HeadTrimMm)} mm (kerfle {Mm(Result.Settings.HeadTrimConsumedMm)} mm)"
                  : string.Empty) +
              (Result.TotalTailPieces > 0
                  ? $" · {Result.TotalTailPieces} klemp kuyruk parçası (+{Mm(Result.TotalRecoveredClampMm)} mm geri kazanıldı)"
                  : string.Empty))
        : (Result is null
            ? "Run a job from Setup to see its results here."
            : $"{Result.TotalUnplaced} unplaced · {Result.TotalBlocked} blocked · " +
              $"{Result.TotalCommonCuts} {Plural(Result.TotalCommonCuts, "common cut", "common cuts")}" +
              (Result.Settings.HeadTrimMm > 0
                  ? $" · head trim {Mm(Result.Settings.HeadTrimMm)} mm ({Mm(Result.Settings.HeadTrimConsumedMm)} mm with kerf)"
                  : string.Empty) +
              (Result.TotalTailPieces > 0
                  ? $" · {Result.TotalTailPieces} clamp tail {Plural(Result.TotalTailPieces, "piece", "pieces")} (+{Mm(Result.TotalRecoveredClampMm)} mm reclaimed)"
                  : string.Empty));

    /// <summary>Shown inside the attention section only when a result exists and nothing needs attention.</summary>
    public string AttentionSummary => Result is not null && Attention.Length == 0
        ? (Loc.Current.Language == Loc.Turkish ? "Dikkat gerektiren parça yok." : "No parts need attention.")
        : string.Empty;

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        Dictionary<(string JobId, int Index), string?> selectedByStock = new();
        foreach (StockResultView stock in _stocks)
        {
            if (stock.SelectedInstanceId is not null)
            {
                selectedByStock[(stock.JobId, stock.Index)] = stock.SelectedInstanceId;
            }
        }

        _angleDisplayOptions = BuildAngleDisplayOptions();
        _pricingModeOptions = BuildPricingModeOptions();
        _summary = BuildSummary(Result);
        _stocks = BuildStocks(Result, _angleDisplayMode, RaiseInspectStockIn3D);
        foreach (StockResultView stock in _stocks)
        {
            if (selectedByStock.TryGetValue((stock.JobId, stock.Index), out string? selectedId) && selectedId is not null)
            {
                stock.SelectInstanceCommand.Execute(selectedId);
            }
        }

        _attention = BuildAttention(Result);

        OnPropertyChanged(nameof(AngleDisplayOptions));
        OnPropertyChanged(nameof(AngleDisplayMode));
        OnPropertyChanged(nameof(AngleConventionNote));
        OnPropertyChanged(nameof(PricingModeOptions));
        OnPropertyChanged(nameof(PricingMode));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Stocks));
        OnPropertyChanged(nameof(Attention));
        OnPropertyChanged(nameof(Headline));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(AttentionSummary));
    }

    private string HtmlReportPath => string.IsNullOrWhiteSpace(_outputDirectory)
        ? string.Empty
        : Path.Combine(_outputDirectory, "report.html");

    private string EffectiveCurrency =>
        string.IsNullOrWhiteSpace(_currencySymbol) ? "$" : _currencySymbol.Trim();

    private MaterialSpec CurrentMaterialSpec() => new(
        MaterialKey: _selectedMaterialKey,
        DensityKgPerM3: double.IsFinite(_densityKgPerM3) && _densityKgPerM3 >= 0 ? _densityKgPerM3 : 0,
        PricingMode: _pricingMode,
        UnitPrice: double.IsFinite(_unitPrice) && _unitPrice >= 0 ? _unitPrice : 0,
        CurrencySymbol: EffectiveCurrency);

    private void RecalculateEstimate(bool notify = true)
    {
        if (Result is null)
        {
            _estimate = null;
            _purchasingLines = ImmutableArray<PurchasingLineView>.Empty;
        }
        else
        {
            MaterialSpec spec = CurrentMaterialSpec();
            MaterialEstimate estimate = MaterialEstimator.Estimate(Result, spec);
            _estimate = estimate;

            var lines = ImmutableArray.CreateBuilder<PurchasingLineView>(estimate.PurchasingLines.Length);
            foreach (PurchasingLine line in estimate.PurchasingLines)
            {
                lines.Add(new PurchasingLineView(
                    CrossSection: line.CrossSection,
                    BarLength: string.Create(CultureInfo.InvariantCulture, $"{Mm(line.StockLengthMm)} mm"),
                    Bars: Int(line.BarCount),
                    TotalLengthM: line.TotalLengthM.ToString("F2", CultureInfo.InvariantCulture),
                    SingleBarWeightKg: line.SingleBarWeightKg.ToString("F2", CultureInfo.InvariantCulture),
                    TotalWeightKg: line.TotalWeightKg.ToString("F2", CultureInfo.InvariantCulture),
                    EstimatedCost: FormatCurrency(line.EstimatedCost),
                    Material: line.MaterialDisplayName ?? string.Empty));
            }

            _purchasingLines = lines.ToImmutable();
        }

        if (notify)
        {
            OnPropertyChanged(nameof(Estimate));
            OnPropertyChanged(nameof(PurchasedWeightText));
            OnPropertyChanged(nameof(NetWeightText));
            OnPropertyChanged(nameof(RemnantWeightText));
            OnPropertyChanged(nameof(ScrapWeightText));
            OnPropertyChanged(nameof(TotalCostText));
            OnPropertyChanged(nameof(ScrapCostText));
            OnPropertyChanged(nameof(PurchasingLines));
            OnPropertyChanged(nameof(HasPurchasingLines));
        }
    }

    private void NotifyPreferencesChanged() =>
        _onPreferencesChanged?.Invoke(_angleDisplayMode, CurrentMaterialSpec());

    private void RefreshPlacementAngles()
    {
        if (Result is null || Stocks.IsDefaultOrEmpty)
        {
            return;
        }

        int stockIndex = 0;
        foreach (JobReport job in Result.Jobs)
        {
            foreach (StockRow stock in job.Stocks)
            {
                if (stockIndex >= Stocks.Length)
                {
                    return;
                }

                PlacedRow[] rows = stock.Placements.OrderBy(p => p.StartMm).ToArray();
                Stocks[stockIndex].SetPlacements(BuildPlacements(rows, _angleDisplayMode));
                stockIndex++;
            }
        }
    }

    private bool CanOpenHtmlReport() =>
        CanWriteShopOutputs() || (!string.IsNullOrWhiteSpace(HtmlReportPath) && File.Exists(HtmlReportPath));

    private void OpenHtmlReport()
    {
        if (!CanOpenHtmlReport())
        {
            return;
        }

        try
        {
            if (Result is not null && !string.IsNullOrWhiteSpace(_outputDirectory))
            {
                HtmlReportWriter.Write(Result, _outputDirectory, AngleDisplayMode, Estimate);
            }

            _openFile(HtmlReportPath);
            if (IsShopOutputError)
            {
                IsShopOutputError = false;
                ShopOutputBanner = string.Empty;
            }
        }
        catch (Exception ex)
        {
            IsShopOutputError = true;
            ShopOutputBanner = Loc.Current.Language == Loc.Turkish
                ? $"HTML raporu açılamadı: {ex.Message}"
                : $"Could not open HTML report: {ex.Message}";
        }
    }

    private bool CanWriteShopOutputs() =>
        HasResult && !string.IsNullOrWhiteSpace(_outputDirectory);

    private void OpenLabels()
    {
        if (!CanWriteShopOutputs())
        {
            return;
        }

        try
        {
            string labelsPath = LabelsReportWriter.Write(Result!, _outputDirectory, AngleDisplayMode);
            _openFile(labelsPath);
            if (IsShopOutputError)
            {
                IsShopOutputError = false;
                ShopOutputBanner = string.Empty;
            }
        }
        catch (Exception ex)
        {
            IsShopOutputError = true;
            ShopOutputBanner = Loc.Current.Language == Loc.Turkish
                ? $"Yazdırılabilir etiketler açılamadı: {ex.Message}"
                : $"Could not open printable labels: {ex.Message}";
        }
    }

    private void ExportCsv()
    {
        if (!CanWriteShopOutputs())
        {
            return;
        }

        try
        {
            (_, string? purchasingPath) = CsvReportWriter.WriteAll(
                Result!, _outputDirectory, AngleDisplayMode, Estimate);

            IsShopOutputError = false;
            ShopOutputBanner = Loc.Current.Language == Loc.Turkish
                ? (purchasingPath is not null
                    ? $"cutlist.csv ve purchasing.csv şu klasöre aktarıldı: {_outputDirectory}"
                    : $"cutlist.csv şu klasöre aktarıldı: {_outputDirectory}")
                : (purchasingPath is not null
                    ? $"Exported cutlist.csv and purchasing.csv to {_outputDirectory}"
                    : $"Exported cutlist.csv to {_outputDirectory}");
        }
        catch (Exception ex)
        {
            IsShopOutputError = true;
            ShopOutputBanner = Loc.Current.Language == Loc.Turkish
                ? $"CSV dosyaları dışa aktarılamadı: {ex.Message}"
                : $"Could not export CSV files: {ex.Message}";
        }
    }

    private bool CanSaveRemnants() => Result?.TotalRemnants > 0;

    private void SaveRemnants()
    {
        if (Result is null || Result.TotalRemnants <= 0)
        {
            return;
        }

        try
        {
            ImmutableArray<RemnantStockItem> added = RemnantInventoryStore.AddFromResult(_remnantsPath, Result);
            if (added.IsDefaultOrEmpty)
            {
                return;
            }

            bool tr = Loc.Current.Language == Loc.Turkish;
            string ids = added.Length <= 3
                ? string.Join(", ", added.Select(item => item.Id))
                : tr
                    ? string.Create(CultureInfo.InvariantCulture, $"{string.Join(", ", added.Take(3).Select(item => item.Id))} +{added.Length - 3} daha")
                    : string.Create(CultureInfo.InvariantCulture, $"{string.Join(", ", added.Take(3).Select(item => item.Id))} +{added.Length - 3} more");

            RemnantsSavedMessage = tr
                ? string.Create(CultureInfo.InvariantCulture, $"{added.Length} kullanılabilir artık stok rafına kaydedildi ({ids})")
                : string.Create(CultureInfo.InvariantCulture, $"Saved {added.Length} reusable {Plural(added.Length, "remnant", "remnants")} to rack inventory ({ids})");

            RemnantsSaved?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            IsShopOutputError = true;
            ShopOutputBanner = Loc.Current.Language == Loc.Turkish
                ? $"Artıklar kaydedilemedi: {ex.Message}"
                : $"Could not save remnants: {ex.Message}";
        }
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

        bool tr = Loc.Current.Language == Loc.Turkish;
        return ImmutableArray.Create(
            new SummaryCard(tr ? "Stoklar" : "Stocks", Int(result.TotalStocks)),
            new SummaryCard(tr ? "Yerleştirilen" : "Placed", Int(result.TotalPlaced)),
            new SummaryCard(tr ? "Yerleşmeyen" : "Unplaced", Int(result.TotalUnplaced)),
            new SummaryCard(tr ? "Engellenen" : "Blocked", Int(result.TotalBlocked)),
            new SummaryCard(tr ? "İnceleme" : "Review", Int(result.TotalReviewQuantity)),
            new SummaryCard(tr ? "Verimlilik" : "Utilization", Pct(OverallUtilization(result))),
            new SummaryCard(tr ? "Ortak kesim" : "Shared cuts", Int(result.TotalCommonCuts)));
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
        CutAngleDisplayMode angleDisplayMode,
        Action<string, int> inspectStockIn3D)
    {
        if (result is null)
        {
            return ImmutableArray<StockResultView>.Empty;
        }

        var stocks = ImmutableArray.CreateBuilder<StockResultView>();
        double startGapMm = Math.Max(0, result.Settings.StartGapMm);
        double headTrimMm = Math.Max(0, result.Settings.HeadTrimMm);
        double kerfMm = Math.Max(0, result.Settings.KerfMm);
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
                        SharedCutBefore: p.CommonCutPartnerId is not null,
                        IsTailPiece: p.IsTailPiece)),
                    stockLengthMm,
                    BarWidth);

                ImmutableArray<PlacementLine> placements = BuildPlacements(rows, angleDisplayMode);

                bool tr = Loc.Current.Language == Loc.Turkish;
                double used = Math.Max(0.0, rows.Sum(p => p.LengthMm + (p.ProfileAdvanceMm < 0 ? p.ProfileAdvanceMm : 0.0)));
                int tuckCount = 0;
                double tuckRecoveredMm = 0;
                for (int i = 1; i < rows.Length; i++)
                {
                    if (IsInterlockedTuck(rows[i], i))
                    {
                        tuckCount++;
                        tuckRecoveredMm += -rows[i].ProfileAdvanceMm;
                    }
                }

                string tuckMeta = tuckCount > 0
                    ? (tr
                        ? string.Create(CultureInfo.InvariantCulture, $" · {tuckCount} geçme (−{tuckRecoveredMm:0.#} mm)")
                        : string.Create(CultureInfo.InvariantCulture, $" · {tuckCount} {Plural(tuckCount, "interlock", "interlocks")} (−{tuckRecoveredMm:0.#} mm)"))
                    : string.Empty;

                string meta = tr
                    ? string.Create(CultureInfo.InvariantCulture,
                        $"{used:0.#} / {stockLengthMm:0.#} mm kullanıldı · {stock.CommonCutCount} ortak kesim") +
                      tuckMeta +
                      (stock.HasTailPiece
                          ? string.Create(CultureInfo.InvariantCulture, $" · +{Mm(stock.RecoveredClampMm)} mm klemp kazanımı")
                          : string.Empty)
                    : string.Create(CultureInfo.InvariantCulture,
                        $"{used:0.#} / {stockLengthMm:0.#} mm used · {stock.CommonCutCount} {Plural(stock.CommonCutCount, "shared cut", "shared cuts")}") +
                      tuckMeta +
                      (stock.HasTailPiece
                          ? string.Create(CultureInfo.InvariantCulture, $" · +{Mm(stock.RecoveredClampMm)} mm clamp reclaimed")
                          : string.Empty);

                StockBarStartZones startZones = stockLengthMm > 0
                    ? StockBarGeometry.BuildStartZones(startGapMm, headTrimMm, kerfMm, stockLengthMm, BarWidth)
                    : default;
                double startGapWidth = startZones.StartGapWidth;
                double rightClampWidth = rightClampMm > 0 && stockLengthMm > 0
                    ? Math.Min(BarWidth, rightClampMm / stockLengthMm * BarWidth)
                    : 0;
                double rightClampX = rightClampWidth > 0
                    ? Math.Max(0, BarWidth - rightClampWidth)
                    : 0;

                double remnantMm = stock.RemnantMm is double rem && rem > 0 ? rem : 0;
                double remnantX = 0;
                double remnantWidth = 0;
                double intermediateScrapX = 0;
                double intermediateScrapWidth = 0;
                string remnantTooltip = tr ? "Kullanılabilir artık" : "Reusable remnant";
                string intermediateGapTooltip = string.Empty;

                if (stock.HasTailPiece)
                {
                    if (stock.IntermediateGapMm > 0 && stockLengthMm > 0)
                    {
                        double gapX = Math.Clamp(stock.IntermediateGapStartMm / stockLengthMm * BarWidth, 0, BarWidth);
                        double gapW = Math.Min(BarWidth - gapX, stock.IntermediateGapMm / stockLengthMm * BarWidth);
                        double gapEndMm = stock.IntermediateGapStartMm + stock.IntermediateGapMm;

                        if (remnantMm > 0)
                        {
                            remnantX = gapX;
                            remnantWidth = gapW;
                            remnantTooltip = tr
                                ? string.Create(CultureInfo.InvariantCulture, $"İzole ara artık (ayna önünde düşer, tekrar kullanılabilir): {Mm(remnantMm)} mm ({Mm(stock.IntermediateGapStartMm)}–{Mm(gapEndMm)} mm)")
                                : string.Create(CultureInfo.InvariantCulture, $"Isolated intermediate remnant (drops ahead of chuck, reusable): {Mm(remnantMm)} mm ({Mm(stock.IntermediateGapStartMm)}–{Mm(gapEndMm)} mm)");
                        }
                        else
                        {
                            intermediateScrapX = gapX;
                            intermediateScrapWidth = gapW;
                            intermediateGapTooltip = tr
                                ? string.Create(CultureInfo.InvariantCulture, $"İzole ara fire (ayna önünde HURDA olarak düşer): {Mm(stock.IntermediateGapMm)} mm ({Mm(stock.IntermediateGapStartMm)}–{Mm(gapEndMm)} mm)")
                                : string.Create(CultureInfo.InvariantCulture, $"Isolated intermediate scrap (drops ahead of chuck as SCRAP): {Mm(stock.IntermediateGapMm)} mm ({Mm(stock.IntermediateGapStartMm)}–{Mm(gapEndMm)} mm)");
                        }
                    }
                }
                else
                {
                    double rightEdgeX = BarWidth - rightClampWidth;
                    remnantWidth = remnantMm > 0 && stockLengthMm > 0
                        ? Math.Min(rightEdgeX, remnantMm / stockLengthMm * BarWidth)
                        : 0;
                    remnantX = remnantWidth > 0
                        ? Math.Max(0, rightEdgeX - remnantWidth)
                        : 0;
                }

                string? materialName = ResolveJobMaterialName(job.MaterialKey);
                string stockWord = tr ? "Stok" : "Stock";
                string stockTitle = materialName is null
                    ? $"{stockWord} {stock.Index} · {job.JobId}"
                    : $"{stockWord} {stock.Index} · {job.JobId} · {materialName}";

                stocks.Add(new StockResultView(
                    stock.Index,
                    job.JobId,
                    stockTitle,
                    meta,
                    FormatRemnantSummary(stock, result.Settings),
                    StockBarItem.FromSegments(segments),
                    placements,
                    startGapWidth,
                    rightClampX,
                    rightClampWidth,
                    remnantX,
                    remnantWidth,
                    inspectStockIn3D,
                    startZones.HeadTrimX,
                    startZones.HeadTrimWidth,
                    intermediateScrapX,
                    intermediateScrapWidth,
                    intermediateGapTooltip,
                    remnantTooltip,
                    stock.HasTailPiece,
                    FormatTailOperatorNotice(stock)));
            }
        }

        return stocks.ToImmutable();
    }

    private static string? ResolveJobMaterialName(string? materialKey)
    {
        if (string.IsNullOrWhiteSpace(materialKey))
        {
            return null;
        }

        string trimmed = materialKey.Trim();
        MaterialPreset preset = MaterialEstimator.FindPreset(trimmed);
        return string.Equals(preset.Key, "custom", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(trimmed, "custom", StringComparison.OrdinalIgnoreCase)
                ? trimmed
                : preset.DisplayName;
    }

    private static ImmutableArray<PlacementLine> BuildPlacements(
        PlacedRow[] rows,
        CutAngleDisplayMode angleDisplayMode)
    {
        bool tr = Loc.Current.Language == Loc.Turkish;
        var placements = ImmutableArray.CreateBuilder<PlacementLine>(rows.Length);
        for (int i = 0; i < rows.Length; i++)
        {
            PlacedRow row = rows[i];
            bool isTuck = IsInterlockedTuck(row, i);
            double recoveredMm = isTuck ? -row.ProfileAdvanceMm : 0;
            string leftCut = FormatCut(row.LeftEnd, angleDisplayMode);
            if (isTuck)
            {
                string tuckNote = tr
                    ? string.Create(CultureInfo.InvariantCulture, $"geçme (−{recoveredMm:0.#} mm)")
                    : string.Create(CultureInfo.InvariantCulture, $"interlock (−{recoveredMm:0.#} mm)");
                leftCut = row.LeftEnd is null ? tuckNote : $"{leftCut} · {tuckNote}";
            }

            placements.Add(new PlacementLine(
                row.InstanceId,
                Mm(row.LengthMm),
                leftCut,
                row.IsTailPiece
                    ? (tr ? "Ham 90° (kesim yok — aynada)" : "Raw 90° (no cut — in chuck)")
                    : FormatCut(row.RightEnd, angleDisplayMode),
                Mm(row.StartMm),
                Mm(row.StartMm + row.LengthMm),
                row.CommonCutPartnerId is null ? string.Empty : (tr ? "ortak" : "shared"),
                IsReversed: row.IsReversed,
                Orientation: FormatOrientation(row.IsReversed, row.RollDegrees),
                RollDegrees: row.RollDegrees,
                IsTailPiece: row.IsTailPiece,
                TailBadge: row.IsTailPiece
                    ? (tr ? "AYNADA SAĞLAM" : "KEEP IN CHUCK")
                    : string.Empty,
                IsInterlocked: isTuck,
                InterlockRecoveredMm: recoveredMm));
        }

        return placements.ToImmutable();
    }

    /// <summary>
    /// Separately cut profile interlock ("tuck"): a placement after the first whose left end nests
    /// into its left neighbour's right end (<c>ProfileAdvanceMm &lt; 0</c>) without sharing a cut.
    /// </summary>
    private static bool IsInterlockedTuck(PlacedRow row, int orderedIndex) =>
        orderedIndex > 0
        && row.CommonCutPartnerId is null
        && double.IsFinite(row.ProfileAdvanceMm)
        && row.ProfileAdvanceMm < -1e-6;

    private static string FormatOrientation(bool isReversed, double rollDegrees)
    {
        bool tr = Loc.Current.Language == Loc.Turkish;
        string flipped = tr ? "↻ Ters" : "↻ Flipped";
        bool hasRoll = Math.Abs(rollDegrees) > 1e-6;
        if (isReversed && hasRoll)
            return string.Create(CultureInfo.InvariantCulture, $"{flipped} · ⟲ {rollDegrees:0.#}°");
        if (isReversed)
            return flipped;
        if (hasRoll)
            return string.Create(CultureInfo.InvariantCulture, $"⟲ {rollDegrees:0.#}°");
        return string.Empty;
    }

    private static string FormatCut(EndCutDto? end, CutAngleDisplayMode mode) =>
        end is null ? "—" : end.Describe(mode);

    private string FormatCurrency(double value) =>
        string.Create(CultureInfo.InvariantCulture, $"{EffectiveCurrency}{value:F2}");

    private static string FormatKg(double value) =>
        string.Create(CultureInfo.InvariantCulture, $"{value:F2} kg");

    private static string FormatRemnantSummary(StockRow stock, PrototypeRunSettings settings)
    {
        bool tr = Loc.Current.Language == Loc.Turkish;
        if (stock.HasTailPiece)
        {
            if (stock.IntermediateGapMm <= 0)
            {
                return tr
                    ? string.Create(CultureInfo.InvariantCulture, $"Kuyruk geri kazanımı: sıfır ara boşluk · +{Mm(stock.RecoveredClampMm)} mm klemp kazanıldı")
                    : string.Create(CultureInfo.InvariantCulture, $"Tail recovery: zero intermediate gap · +{Mm(stock.RecoveredClampMm)} mm clamp reclaimed");
            }

            double gapEndMm = stock.IntermediateGapStartMm + stock.IntermediateGapMm;
            if (stock.RemnantMm is double gapRem && gapRem > 0)
            {
                return tr
                    ? string.Create(CultureInfo.InvariantCulture, $"İzole ara artık: {Mm(gapRem)} mm ({Mm(stock.IntermediateGapStartMm)}–{Mm(gapEndMm)} mm, ayna önünde düşer — tekrar kullanılabilir)")
                    : string.Create(CultureInfo.InvariantCulture, $"Isolated intermediate remnant: {Mm(gapRem)} mm ({Mm(stock.IntermediateGapStartMm)}–{Mm(gapEndMm)} mm, drops ahead of chuck — reusable)");
            }

            return tr
                ? string.Create(CultureInfo.InvariantCulture, $"İzole ara fire: {Mm(stock.IntermediateGapMm)} mm ({Mm(stock.IntermediateGapStartMm)}–{Mm(gapEndMm)} mm, ayna önünde HURDA düşer — min. {Mm(settings.RemnantThresholdMm)} mm altı)")
                : string.Create(CultureInfo.InvariantCulture, $"Isolated intermediate scrap: {Mm(stock.IntermediateGapMm)} mm ({Mm(stock.IntermediateGapStartMm)}–{Mm(gapEndMm)} mm, drops ahead of chuck as SCRAP — below {Mm(settings.RemnantThresholdMm)} mm min)");
        }

        if (stock.RemnantMm is double rem && rem > 0)
        {
            return tr
                ? string.Create(CultureInfo.InvariantCulture, $"Kullanılabilir artık: {Mm(rem)} mm (rafa geri)")
                : string.Create(CultureInfo.InvariantCulture, $"Reusable remnant: {Mm(rem)} mm (back on rack)");
        }

        if (stock.RemnantMm is not null)
        {
            return tr
                ? string.Create(CultureInfo.InvariantCulture, $"Hurda fire: {Mm(stock.WasteMm)} mm (min. {Mm(settings.RemnantThresholdMm)} mm altı)")
                : string.Create(CultureInfo.InvariantCulture, $"Scrap waste: {Mm(stock.WasteMm)} mm (below {Mm(settings.RemnantThresholdMm)} mm min)");
        }

        return tr
            ? string.Create(CultureInfo.InvariantCulture, $"Kalan: {Mm(stock.WasteMm)} mm")
            : string.Create(CultureInfo.InvariantCulture, $"Leftover: {Mm(stock.WasteMm)} mm");
    }

    internal static string FormatTailOperatorNotice(StockRow stock)
    {
        PlacedRow? tail = stock.TailPlacement;
        if (tail is null)
        {
            return string.Empty;
        }

        bool tr = Loc.Current.Language == Loc.Turkish;
        double gapEndMm = stock.IntermediateGapStartMm + stock.IntermediateGapMm;
        if (tr)
        {
            string gapText = stock.IntermediateGapMm <= 0
                ? "Kuyruk parçası önünde ara fire oluşmaz."
                : stock.RemnantMm is double rem && rem > 0
                    ? string.Create(CultureInfo.InvariantCulture,
                        $"Önünde düşen {Mm(rem)} mm ({Mm(stock.IntermediateGapStartMm)}–{Mm(gapEndMm)} mm) parça İZOLE ARA ARTIKTIR (tekrar kullanılabilir).")
                    : string.Create(CultureInfo.InvariantCulture,
                        $"Önünde düşen {Mm(stock.IntermediateGapMm)} mm ({Mm(stock.IntermediateGapStartMm)}–{Mm(gapEndMm)} mm) parça İZOLE ARA FİREDİR (hurda).");

            return string.Create(CultureInfo.InvariantCulture,
                $"AYNADA SAĞLAM ÜRÜN (+{Mm(stock.RecoveredClampMm)} mm klemp geri kazanıldı): {tail.InstanceId} optimizasyonla profil sonuna çekildi. Aynada kalan bu parça hurda değil SAĞLAM ÜRÜNDÜR (arka 90° uç ham bırakılır, arka kesim yapılmaz). {gapText}");
        }

        string enGapText = stock.IntermediateGapMm <= 0
            ? "No intermediate gap drops ahead of the tail piece."
            : stock.RemnantMm is double enRem && enRem > 0
                ? string.Create(CultureInfo.InvariantCulture,
                    $"The {Mm(enRem)} mm drop ahead of the chuck ({Mm(stock.IntermediateGapStartMm)}–{Mm(gapEndMm)} mm) is an ISOLATED INTERMEDIATE REMNANT (reusable).")
                : string.Create(CultureInfo.InvariantCulture,
                    $"The {Mm(stock.IntermediateGapMm)} mm drop ahead of the chuck ({Mm(stock.IntermediateGapStartMm)}–{Mm(gapEndMm)} mm) is ISOLATED INTERMEDIATE SCRAP.");

        return string.Create(CultureInfo.InvariantCulture,
            $"KEEP IN CHUCK (+{Mm(stock.RecoveredClampMm)} mm clamp reclaimed): {tail.InstanceId} was pulled to the stock end by optimization and stays GOOD in the chuck (rear 90° end left raw, no rear cut). {enGapText}");
    }

    private static ImmutableArray<AttentionItem> BuildAttention(PrototypeResult? result)
    {
        if (result is null)
        {
            return ImmutableArray<AttentionItem>.Empty;
        }

        bool tr = Loc.Current.Language == Loc.Turkish;
        var items = ImmutableArray.CreateBuilder<AttentionItem>();

        foreach (JobReport job in result.Jobs)
        {
            foreach (var part in job.Unplaced)
            {
                items.Add(new AttentionItem(
                    tr ? "Yerleşmeyen" : "Unplaced",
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
                    : (tr ? "yerleşime hazır değil" : "not placement-ready");

            items.Add(new AttentionItem(
                tr ? "İnceleme" : "Review",
                tr
                    ? $"{definition.Name} ({definition.DefinitionId}) · adet {definition.Quantity}"
                    : $"{definition.Name} ({definition.DefinitionId}) · qty {definition.Quantity}",
                reason));
        }

        foreach (BlockedDefinition blocked in result.Blocked)
        {
            items.Add(new AttentionItem(
                tr ? "Engellenen" : "Blocked",
                tr
                    ? $"{blocked.Name} ({blocked.DefinitionId}) · adet {blocked.Quantity}"
                    : $"{blocked.Name} ({blocked.DefinitionId}) · qty {blocked.Quantity}",
                blocked.Reason));
        }

        foreach (string warning in result.Warnings)
        {
            items.Add(new AttentionItem(tr ? "Uyarı" : "Warning", warning, string.Empty));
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

        double used = result.Jobs.Sum(j => j.Stocks.Sum(s =>
            Math.Max(0.0, s.Placements.Sum(p => p.LengthMm + (p.ProfileAdvanceMm < 0 ? p.ProfileAdvanceMm : 0.0)))));
        return Math.Min(1.0, used / capacity);
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Pct(double value) => value.ToString("0.0%", CultureInfo.InvariantCulture);
}
