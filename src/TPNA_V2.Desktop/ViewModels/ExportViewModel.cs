using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Mvvm;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>One stock's outcome, ready to render.</summary>
public sealed record ExportStockItem(int Index, string JobId, bool Written, string Status, string Detail)
{
    public string Title => $"Stock {Index} · {JobId}";
}

/// <summary>
/// The export screen: one folder, one button, and the per-stock outcome. Exporting is a delegate
/// over <see cref="ExportService"/>, and every failure — a failed stock, a thrown exchange, a
/// folder that will not open — becomes a banner instead of an exception.
/// </summary>
public sealed class ExportViewModel : ObservableObject
{
    private readonly Func<string, CancellationToken, Task<ExportRunResult>> _exporter;
    private readonly Action<string> _openFolder;
    private readonly Func<string?>? _pickFolder;
    private readonly PrototypeResult? _result;

    private string _outputDirectory;
    private IReadOnlyList<ExportStockItem> _stocks = Array.Empty<ExportStockItem>();
    private string _banner = string.Empty;
    private bool _isWarning;
    private bool _isExporting;

    public ExportViewModel(
        Func<string, CancellationToken, Task<ExportRunResult>> exporter,
        string outputDirectory,
        PrototypeResult? result = null,
        Action<string>? openFolder = null,
        Func<string?>? pickFolder = null)
    {
        _exporter = exporter ?? throw new ArgumentNullException(nameof(exporter));
        _outputDirectory = outputDirectory ?? string.Empty;
        _result = result;
        _openFolder = openFolder ?? OpenWithShell;
        _pickFolder = pickFolder;

        ExportCommand = new AsyncRelayCommand(ExportAsync, () => HasOutputDirectory);
        BrowseOutputCommand = new RelayCommand(BrowseOutput, () => _pickFolder is not null);
        OpenFolderCommand = new RelayCommand(
            () => OpenFolder(),
            () => HasOutputDirectory && Directory.Exists(OutputDirectory));
    }

    public string OutputDirectory
    {
        get => _outputDirectory;
        set
        {
            if (SetProperty(ref _outputDirectory, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasOutputDirectory));
                ExportCommand.RaiseCanExecuteChanged();
                OpenFolderCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasOutputDirectory => !string.IsNullOrWhiteSpace(OutputDirectory);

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
        : "No export yet. Choose the folder that holds the run's plan.json, then export.";

    public AsyncRelayCommand ExportCommand { get; }

    public RelayCommand BrowseOutputCommand { get; }

    public RelayCommand OpenFolderCommand { get; }

    /// <summary>
    /// Raised after an export exchange returned a response (a partial failure still raises it: the
    /// stocks that were written have a mesh). The shell uses it to reload the 3D preview.
    /// </summary>
    public event EventHandler? Exported;

    public async Task ExportAsync()
    {
        if (!HasOutputDirectory)
        {
            return;
        }

        IsExporting = true;
        Banner = string.Empty;
        Stocks = Array.Empty<ExportStockItem>();

        try
        {
            ExportRunResult run = await _exporter(OutputDirectory, CancellationToken.None).ConfigureAwait(true);
            Apply(run.Response);
            Exported?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            IsWarning = true;
            Banner = "Export failed: " + ex.Message;
        }
        finally
        {
            IsExporting = false;
        }
    }

    private void Apply(ExportResponse response)
    {
        ExportStockItem[] items = response.Results
            .Select(r =>
            {
                bool written = string.Equals(r.Status, ExportProtocol.WrittenStatus, StringComparison.Ordinal);
                return new ExportStockItem(
                    r.Index,
                    r.JobId,
                    written,
                    written ? "Written" : "Failed",
                    written
                        ? $"{r.PlacedCount} parts · {r.Path}"
                        : r.FailureReason ?? "export failed without a reason");
            })
            .ToArray();

        Stocks = items;

        int failed = items.Count(i => !i.Written);
        if (failed == 0)
        {
            IsWarning = false;
            Banner = $"All {items.Length} stock bars written.";
            return;
        }

        int partsNotWritten = PartsInFailedStocks(response);
        IsWarning = true;
        Banner = partsNotWritten > 0
            ? $"{partsNotWritten} parts not written"
            : $"{failed} stock bars not written";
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
            Banner = "Could not open the folder: " + ex.Message;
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
