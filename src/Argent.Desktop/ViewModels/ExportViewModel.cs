using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Argent.Application;
using Argent.Desktop.Localization;
using Argent.Desktop.Mvvm;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.ViewModels;

/// <summary>One stock's outcome, ready to render.</summary>
public sealed record ExportStockItem(int Index, string JobId, bool Written, string Status, string Detail)
{
    public string Title => Loc.Current.Language == Loc.Turkish
        ? string.Create(CultureInfo.InvariantCulture, $"Stok {Index} · {JobId}")
        : string.Create(CultureInfo.InvariantCulture, $"Stock {Index} · {JobId}");
}

/// <summary>One CAM coordinate-frame convention offered on the Export screen.</summary>
public sealed record FrameConventionOption(string Key, string DisplayName);

/// <summary>One stock bar from the current plan that can be selected for STEP export.</summary>
public sealed class SelectableStockExportItem : ObservableObject
{
    private string _title;
    private string _meta;
    private bool _isSelected;

    public SelectableStockExportItem(string jobId, int index, string title, string meta, bool isSelected = true)
    {
        JobId = jobId ?? throw new ArgumentNullException(nameof(jobId));
        Index = index;
        _title = title ?? string.Empty;
        _meta = meta ?? string.Empty;
        _isSelected = isSelected;
    }

    public event EventHandler? SelectionChanged;

    public string JobId { get; }

    public int Index { get; }

    public string Title => _title;

    public string Meta => _meta;

    internal void UpdateDisplay(string title, string meta)
    {
        SetProperty(ref _title, title ?? string.Empty, nameof(Title));
        SetProperty(ref _meta, meta ?? string.Empty, nameof(Meta));
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}

/// <summary>
/// The export screen: one folder, one button, and the per-stock outcome. Exporting is a delegate
/// over <see cref="ExportService"/>, and every failure — a failed stock, a thrown exchange, a
/// folder that will not open — becomes a banner instead of an exception.
/// </summary>
public sealed class ExportViewModel : ObservableObject
{
    private static FrameConventionOption[] BuildFrameConventions() => new FrameConventionOption[]
    {
        new(ExportProtocol.FramePlusXStart, Loc.Current["Export.FramePlusXStart"]),
        new(ExportProtocol.FramePlusXEnd, Loc.Current["Export.FramePlusXEnd"]),
        new(ExportProtocol.FramePlusZStart, Loc.Current["Export.FramePlusZStart"]),
    };

    private readonly Func<string, CancellationToken, Task<ExportRunResult>> _exporter;
    private readonly Func<string, string, IReadOnlySet<(string JobId, int StockIndex)>?, CancellationToken, Task<ExportRunResult>>? _configuredExporter;
    private readonly Action<string> _openFolder;
    private readonly Func<string?>? _pickFolder;
    private readonly PrototypeResult? _result;

    private FrameConventionOption[] _frameConventions;
    private ExportResponse? _lastResponse;
    private bool _suppressFrameSelectionReset;
    private string _outputDirectory;
    private string _selectedFrameConvention = ExportProtocol.FramePlusXStart;
    private IReadOnlyList<ExportStockItem> _stocks = Array.Empty<ExportStockItem>();
    private string _banner = string.Empty;
    private bool _isWarning;
    private bool _isExporting;

    public ExportViewModel(
        Func<string, CancellationToken, Task<ExportRunResult>> exporter,
        string outputDirectory,
        PrototypeResult? result = null,
        Action<string>? openFolder = null,
        Func<string?>? pickFolder = null,
        Func<string, string, IReadOnlySet<(string JobId, int StockIndex)>?, CancellationToken, Task<ExportRunResult>>? configuredExporter = null)
    {
        _exporter = exporter ?? throw new ArgumentNullException(nameof(exporter));
        _configuredExporter = configuredExporter;
        _outputDirectory = outputDirectory ?? string.Empty;
        _result = result;
        _openFolder = openFolder ?? OpenWithShell;
        _pickFolder = pickFolder;

        _frameConventions = BuildFrameConventions();
        SelectableStocks = new ObservableCollection<SelectableStockExportItem>();
        PopulateSelectableStocks(selectedKeys: null);

        ExportCommand = new AsyncRelayCommand(ExportAsync, () => CanExport);
        BrowseOutputCommand = new RelayCommand(BrowseOutput, () => _pickFolder is not null);
        OpenFolderCommand = new RelayCommand(
            () => OpenFolder(),
            () => HasOutputDirectory && Directory.Exists(OutputDirectory));
        SelectAllStocksCommand = new RelayCommand(SelectAllStocks, () => HasSelectableStocks);
        SelectNoStocksCommand = new RelayCommand(SelectNoStocks, () => HasSelectableStocks);

        PropertyChangedEventManager.AddHandler(Loc.Current, OnLanguageChanged, nameof(Loc.Language));
    }

    public IReadOnlyList<FrameConventionOption> FrameConventionOptions => _frameConventions;

    public string SelectedFrameConvention
    {
        get => _selectedFrameConvention;
        set
        {
            if (_suppressFrameSelectionReset && string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            string normalized = string.IsNullOrWhiteSpace(value)
                ? ExportProtocol.FramePlusXStart
                : value;
            SetProperty(ref _selectedFrameConvention, normalized);
        }
    }

    public ObservableCollection<SelectableStockExportItem> SelectableStocks { get; }

    public bool HasSelectableStocks => SelectableStocks.Count > 0;

    public string OutputDirectory
    {
        get => _outputDirectory;
        set
        {
            if (SetProperty(ref _outputDirectory, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasOutputDirectory));
                OnPropertyChanged(nameof(CanExport));
                ExportCommand.RaiseCanExecuteChanged();
                OpenFolderCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasOutputDirectory => !string.IsNullOrWhiteSpace(OutputDirectory);

    public bool CanExport =>
        HasOutputDirectory && (!HasSelectableStocks || SelectableStocks.Any(s => s.IsSelected));

    /// <summary>Per-stock outcomes of the last export; empty before the first attempt.</summary>
    public IReadOnlyList<ExportStockItem> Stocks
    {
        get => _stocks;
        private set
        {
            if (SetProperty(ref _stocks, value))
            {
                OnPropertyChanged(nameof(HasStocks));
                OnPropertyChanged(nameof(IdleText));
            }
        }
    }

    public bool HasStocks => Stocks.Count > 0;

    public string Banner
    {
        get => _banner;
        private set
        {
            if (SetProperty(ref _banner, value))
            {
                OnPropertyChanged(nameof(HasBanner));
            }
        }
    }

    public bool HasBanner => !string.IsNullOrEmpty(Banner);

    /// <summary>True when the banner reports failed stocks or a failed exchange.</summary>
    public bool IsWarning
    {
        get => _isWarning;
        private set => SetProperty(ref _isWarning, value);
    }

    public bool IsExporting
    {
        get => _isExporting;
        private set => SetProperty(ref _isExporting, value);
    }

    public string IdleText => HasStocks
        ? string.Empty
        : (Loc.Current.Language == Loc.Turkish
            ? "Henüz dışa aktarım yapılmadı. İşin plan.json dosyasını içeren klasörü seçip dışa aktarın."
            : "No export yet. Choose the folder that holds the run's plan.json, then export.");

    private void PopulateSelectableStocks(HashSet<(string JobId, int Index)>? selectedKeys)
    {
        foreach (SelectableStockExportItem old in SelectableStocks)
        {
            old.SelectionChanged -= OnStockSelectionChanged;
        }

        SelectableStocks.Clear();
        if (_result is null)
        {
            return;
        }

        bool tr = Loc.Current.Language == Loc.Turkish;
        string stockWord = tr ? "Stok" : "Stock";
        foreach (JobReport job in _result.Jobs)
        {
            foreach (StockRow stock in job.Stocks)
            {
                double barLength = stock.StockLengthMm > 0 ? stock.StockLengthMm : _result.Settings.StockLengthMm;
                int partCount = stock.Placements.Length;
                string partWord = tr ? "parça" : (partCount == 1 ? "part" : "parts");
                string title = string.Create(CultureInfo.InvariantCulture, $"{stockWord} {stock.Index} · {job.JobId}");
                string meta = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{job.CrossSection} · {barLength:0.#} mm · {partCount} {partWord}");
                bool isSelected = selectedKeys is null || selectedKeys.Contains((job.JobId, stock.Index));
                var item = new SelectableStockExportItem(job.JobId, stock.Index, title, meta, isSelected);
                item.SelectionChanged += OnStockSelectionChanged;
                SelectableStocks.Add(item);
            }
        }
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        string savedFrame = _selectedFrameConvention;
        _suppressFrameSelectionReset = true;
        try
        {
            _frameConventions = BuildFrameConventions();
            OnPropertyChanged(nameof(FrameConventionOptions));
        }
        finally
        {
            _suppressFrameSelectionReset = false;
        }

        _selectedFrameConvention = savedFrame;
        OnPropertyChanged(nameof(SelectedFrameConvention));

        if (_result is not null)
        {
            RefreshSelectableStockDisplays();
        }

        if (_lastResponse is not null)
        {
            Apply(_lastResponse);
        }

        OnPropertyChanged(nameof(IdleText));
    }

    private void RefreshSelectableStockDisplays()
    {
        if (_result is null || SelectableStocks.Count == 0)
        {
            return;
        }

        bool tr = Loc.Current.Language == Loc.Turkish;
        string stockWord = tr ? "Stok" : "Stock";
        int itemIndex = 0;
        foreach (JobReport job in _result.Jobs)
        {
            foreach (StockRow stock in job.Stocks)
            {
                if (itemIndex >= SelectableStocks.Count)
                {
                    return;
                }

                double barLength = stock.StockLengthMm > 0 ? stock.StockLengthMm : _result.Settings.StockLengthMm;
                int partCount = stock.Placements.Length;
                string partWord = tr ? "parça" : (partCount == 1 ? "part" : "parts");
                string title = string.Create(CultureInfo.InvariantCulture, $"{stockWord} {stock.Index} · {job.JobId}");
                string meta = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{job.CrossSection} · {barLength:0.#} mm · {partCount} {partWord}");
                SelectableStocks[itemIndex].UpdateDisplay(title, meta);
                itemIndex++;
            }
        }
    }

    public AsyncRelayCommand ExportCommand { get; }

    public RelayCommand BrowseOutputCommand { get; }

    public RelayCommand OpenFolderCommand { get; }

    public RelayCommand SelectAllStocksCommand { get; }

    public RelayCommand SelectNoStocksCommand { get; }

    /// <summary>
    /// Raised after an export exchange returned a response (a partial failure still raises it: the
    /// stocks that were written have a mesh). The shell uses it to reload the 3D preview.
    /// </summary>
    public event EventHandler? Exported;

    public async Task ExportAsync()
    {
        if (!CanExport)
        {
            return;
        }

        IsExporting = true;
        _lastResponse = null;
        Banner = string.Empty;
        Stocks = Array.Empty<ExportStockItem>();

        try
        {
            IReadOnlySet<(string JobId, int StockIndex)>? selectedStocks = BuildSelectedStocksFilter();
            ExportRunResult run = _configuredExporter is not null
                ? await _configuredExporter(OutputDirectory, SelectedFrameConvention, selectedStocks, CancellationToken.None).ConfigureAwait(true)
                : await _exporter(OutputDirectory, CancellationToken.None).ConfigureAwait(true);
            _lastResponse = run.Response;
            Apply(run.Response);
            Exported?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            IsWarning = true;
            Banner = Loc.Current.Language == Loc.Turkish
                ? "Dışa aktarım başarısız: " + ex.Message
                : "Export failed: " + ex.Message;
        }
        finally
        {
            IsExporting = false;
            OpenFolderCommand.RaiseCanExecuteChanged();
        }
    }

    private IReadOnlySet<(string JobId, int StockIndex)>? BuildSelectedStocksFilter()
    {
        if (SelectableStocks.Count == 0 || SelectableStocks.All(s => s.IsSelected))
        {
            return null;
        }

        var selected = new HashSet<(string JobId, int StockIndex)>();
        foreach (SelectableStockExportItem item in SelectableStocks)
        {
            if (item.IsSelected)
            {
                selected.Add((item.JobId, item.Index));
            }
        }

        return selected;
    }

    private void SelectAllStocks()
    {
        foreach (SelectableStockExportItem item in SelectableStocks)
        {
            item.IsSelected = true;
        }
    }

    private void SelectNoStocks()
    {
        foreach (SelectableStockExportItem item in SelectableStocks)
        {
            item.IsSelected = false;
        }
    }

    private void OnStockSelectionChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CanExport));
        ExportCommand.RaiseCanExecuteChanged();
    }

    private void Apply(ExportResponse response)
    {
        bool tr = Loc.Current.Language == Loc.Turkish;
        ExportStockItem[] items = response.Results
            .Select(r =>
            {
                bool written = string.Equals(r.Status, ExportProtocol.WrittenStatus, StringComparison.Ordinal);
                return new ExportStockItem(
                    r.Index,
                    r.JobId,
                    written,
                    written ? (tr ? "Yazıldı" : "Written") : (tr ? "Başarısız" : "Failed"),
                    written
                        ? (tr ? $"{r.PlacedCount} parça · {r.Path}" : $"{r.PlacedCount} parts · {r.Path}")
                        : r.FailureReason ?? (tr ? "dışa aktarım neden belirtmeden başarısız oldu" : "export failed without a reason"));
            })
            .ToArray();

        Stocks = items;

        int failed = items.Count(i => !i.Written);
        if (failed == 0)
        {
            IsWarning = false;
            Banner = tr
                ? $"{items.Length} stok boyunun tamamı yazıldı."
                : $"All {items.Length} stock bars written.";
            return;
        }

        int partsNotWritten = PartsInFailedStocks(response);
        IsWarning = true;
        Banner = partsNotWritten > 0
            ? (tr ? $"{partsNotWritten} parça yazılamadı" : $"{partsNotWritten} parts not written")
            : (tr ? $"{failed} stok boyu yazılamadı" : $"{failed} stock bars not written");
    }

    /// <summary>
    /// A failed stock reports zero placed parts on the wire, so the count comes from the run the
    /// plan was built from. Without it the banner falls back to the stock count.
    /// </summary>
    private int PartsInFailedStocks(ExportResponse response)
    {
        if (_result is null)
        {
            return 0;
        }

        int parts = 0;
        foreach (ExportStockResultDto result in response.Results)
        {
            if (string.Equals(result.Status, ExportProtocol.WrittenStatus, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (JobReport job in _result.Jobs)
            {
                if (!string.Equals(job.JobId, result.JobId, StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (StockRow stock in job.Stocks)
                {
                    if (stock.Index == result.Index)
                    {
                        parts += stock.Placements.Length;
                    }
                }
            }
        }

        return parts;
    }

    private void BrowseOutput()
    {
        string? picked = _pickFolder?.Invoke();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            OutputDirectory = picked;
        }
    }

    private void OpenFolder()
    {
        try
        {
            _openFolder(OutputDirectory);
        }
        catch (Exception ex)
        {
            IsWarning = true;
            Banner = Loc.Current.Language == Loc.Turkish
                ? "Klasör açılamadı: " + ex.Message
                : "Could not open the folder: " + ex.Message;
        }
    }

    private static void OpenWithShell(string path)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
        });
    }
}
