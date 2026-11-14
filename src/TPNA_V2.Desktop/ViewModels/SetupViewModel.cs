using System;
using System.Collections.Generic;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Mvvm;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>
/// Job setup screen. Every numeric field is validated exactly like the job settings contract
/// so the UI cannot submit a configuration the domain would reject. File pickers are delegates, which
/// keeps the view model testable without a WPF dialog.
/// </summary>
public sealed class SetupViewModel : ObservableObject
{
    private static readonly string[] StrategyNames = { "ffd", "best-fit", "random" };

    private readonly Func<string?> _pickFolder;
    private readonly Func<string?> _pickCuttingList;
    private readonly Action<AppSettings>? _persist;

    private string _partsDirectory;
    private string _cuttingListPath;
    private string _outputDirectory;
    private double _stockLengthMm;
    private double _startGapMm;
    private double _interPartGapMm;
    private double _rightClampDeadzoneMm;
    private double _kerfMm;
    private string _strategy;
    private bool _allowCommonCuts;
    private bool _isRunning;
    private RecentJob[] _recentJobs;

    public SetupViewModel(Func<string?> pickFolder, Func<string?> pickCuttingList)
        : this(pickFolder, pickCuttingList, AppSettingsStore.Load(), AppSettingsStore.Save)
    {
    }

    public SetupViewModel(
        Func<string?> pickFolder,
        Func<string?> pickCuttingList,
        AppSettings defaults,
        Action<AppSettings>? persist = null)
    {
        _pickFolder = pickFolder ?? throw new ArgumentNullException(nameof(pickFolder));
        _pickCuttingList = pickCuttingList ?? throw new ArgumentNullException(nameof(pickCuttingList));
        _persist = persist;

        _partsDirectory = defaults.PartsDirectory;
        _cuttingListPath = defaults.CuttingListPath;
        _outputDirectory = defaults.OutputDirectory;
        _stockLengthMm = defaults.StockLengthMm;
        _startGapMm = defaults.StartGapMm;
        _interPartGapMm = defaults.InterPartGapMm;
        _rightClampDeadzoneMm = defaults.RightClampDeadzoneMm;
        _kerfMm = defaults.KerfMm;
        _strategy = defaults.Strategy;
        _allowCommonCuts = defaults.CommonCuts;
        _recentJobs = defaults.RecentJobs;

        BrowsePartsCommand = new RelayCommand(BrowseParts);
        BrowseCuttingListCommand = new RelayCommand(BrowseCuttingList);
        BrowseOutputCommand = new RelayCommand(BrowseOutput);
        RunCommand = new RelayCommand(ExecuteRun, () => CanRun);
    }

    /// <summary>Raised with a fully built <see cref="PrototypeOptions"/> when Run is pressed.</summary>
    public event EventHandler<PrototypeOptions>? RunRequested;

    public string PartsDirectory
    {
        get => _partsDirectory;
        set
        {
            if (SetProperty(ref _partsDirectory, value))
            {
                RaiseRunStateChanged();
            }
        }
    }

    public string CuttingListPath
    {
        get => _cuttingListPath;
        set
        {
            if (SetProperty(ref _cuttingListPath, value))
            {
                RaiseRunStateChanged();
            }
        }
    }

    public string OutputDirectory
    {
        get => _outputDirectory;
        set
        {
            if (SetProperty(ref _outputDirectory, value))
            {
                RaiseRunStateChanged();
            }
        }
    }

    // TODO(gap-3): this screen still edits ONE stock length (an unlimited supply of it). The
    // domain, the nester, the CLI (--stock-batch) and the reports already plan against a real
    // rack with finite counts and reusable remnants; the missing piece is a list of stock rows
    // here, persisted through AppSettings. See .hermes/plans/briefs/gap-3.md.
    public double StockLengthMm
    {
        get => _stockLengthMm;
        set
        {
            if (SetProperty(ref _stockLengthMm, value))
            {
                RaiseRunStateChanged();
            }
        }
    }

    public double StartGapMm
    {
        get => _startGapMm;
        set
        {
            if (SetProperty(ref _startGapMm, value))
            {
                RaiseRunStateChanged();
            }
        }
    }

    public double InterPartGapMm
    {
        get => _interPartGapMm;
        set
        {
            if (SetProperty(ref _interPartGapMm, value))
            {
                RaiseRunStateChanged();
            }
        }
    }

    public double RightClampDeadzoneMm
    {
        get => _rightClampDeadzoneMm;
        set
        {
            if (SetProperty(ref _rightClampDeadzoneMm, value))
            {
                RaiseRunStateChanged();
            }
        }
    }

    public double KerfMm
    {
        get => _kerfMm;
        set
        {
            if (SetProperty(ref _kerfMm, value))
            {
                RaiseRunStateChanged();
            }
        }
    }

    public string Strategy
    {
        get => _strategy;
        set
        {
            if (SetProperty(ref _strategy, value))
            {
                RaiseRunStateChanged();
            }
        }
    }

    public bool AllowCommonCuts
    {
        get => _allowCommonCuts;
        set => SetProperty(ref _allowCommonCuts, value);
    }

    /// <summary>True while the shell is running a job; Run must stay disabled until it ends.</summary>
    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (SetProperty(ref _isRunning, value))
            {
                RaiseRunStateChanged();
            }
        }
    }

    public IReadOnlyList<string> Strategies => StrategyNames;

    /// <summary>Null when every numeric/strategy field satisfies the job settings contract.</summary>
    public string? ValidationError => Validate();

    /// <summary>
    /// Why Run is disabled, in the order the user can fix it: missing paths first, then the first
    /// invalid field. Empty only when nothing blocks a run.
    /// </summary>
    public string ValidationMessage => !HasPaths()
        ? "Select the parts folder, cutting list and output folder."
        : ValidationError ?? string.Empty;

    public bool IsValid => ValidationError is null;

    public bool CanRun => !IsRunning && IsValid && HasPaths();

    public RelayCommand BrowsePartsCommand { get; }

    public RelayCommand BrowseCuttingListCommand { get; }

    public RelayCommand BrowseOutputCommand { get; }

    public RelayCommand RunCommand { get; }

    private void BrowseParts()
    {
        string? picked = _pickFolder();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            PartsDirectory = picked;
        }
    }

    private void BrowseCuttingList()
    {
        string? picked = _pickCuttingList();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            CuttingListPath = picked;
        }
    }

    private void BrowseOutput()
    {
        string? picked = _pickFolder();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            OutputDirectory = picked;
        }
    }

    private void ExecuteRun()
    {
        if (!CanRun)
        {
            return;
        }

        // The run has been accepted: remember the fields that produced it before the worker
        // starts, so a crash or a cancel still leaves the setup the user typed.
        _persist?.Invoke(Snapshot());
        RunRequested?.Invoke(this, BuildOptions());
    }

    /// <summary>
    /// Remembers a completed run. The stock count is only known after nesting, so it is the
    /// shell that calls this once a run has returned a result.
    /// </summary>
    public void RecordCompletedRun(int stockCount)
    {
        if (_persist is null)
        {
            return;
        }

        AppSettings next = Snapshot().WithRecentJob(
            new RecentJob(DateTimeOffset.Now, PartsDirectory, CuttingListPath, stockCount));

        _recentJobs = next.RecentJobs;
        _persist(next);
    }

    /// <summary>The settings file view of the fields, carrying the history the session loaded.</summary>
    private AppSettings Snapshot() => new(
        PartsDirectory: PartsDirectory,
        CuttingListPath: CuttingListPath,
        OutputDirectory: OutputDirectory,
        StockLengthMm: StockLengthMm,
        StartGapMm: StartGapMm,
        InterPartGapMm: InterPartGapMm,
        RightClampDeadzoneMm: RightClampDeadzoneMm,
        KerfMm: KerfMm,
        Strategy: Strategy,
        CommonCuts: AllowCommonCuts)
    {
        RecentJobs = _recentJobs,
    };

    /// <summary>The exact run configuration the fields describe.</summary>
    public PrototypeOptions BuildOptions() => new(
        PartsDirectory: PartsDirectory,
        CuttingListPath: CuttingListPath,
        StockLengthMm: StockLengthMm,
        StartGapMm: StartGapMm,
        InterPartGapMm: InterPartGapMm,
        RightClampDeadzoneMm: RightClampDeadzoneMm,
        Strategy: Strategy,
        Format: "STEP",
        WorkerPath: string.Empty,
        Timeout: TimeSpan.FromMinutes(15),
        OutputDirectory: OutputDirectory,
        AllowCommonCuts: AllowCommonCuts,
        KerfMm: KerfMm);

    private string? Validate()
    {
        if (!double.IsFinite(StockLengthMm) || StockLengthMm <= 0)
        {
            return "Stock length must be a finite number greater than 0.";
        }

        if (!double.IsFinite(StartGapMm) || StartGapMm < 0)
        {
            return "Start gap must be a finite number of at least 0 mm.";
        }

        if (!double.IsFinite(InterPartGapMm) || InterPartGapMm < 0)
        {
            return "Inter-part gap must be a finite number of at least 0 mm.";
        }

        if (!double.IsFinite(RightClampDeadzoneMm) || RightClampDeadzoneMm < 0)
        {
            return "Right clamp deadzone must be a finite number of at least 0 mm.";
        }

        if (!double.IsFinite(KerfMm) || KerfMm < 0)
        {
            return "Kerf must be a finite number of at least 0 mm.";
        }

        if (StartGapMm + RightClampDeadzoneMm >= StockLengthMm)
        {
            return "Start gap + right clamp must leave a positive usable span.";
        }

        if (Array.IndexOf(StrategyNames, Strategy) < 0)
        {
            return "Strategy must be ffd, best-fit or random.";
        }

        return null;
    }

    private bool HasPaths() =>
        !string.IsNullOrWhiteSpace(PartsDirectory)
        && !string.IsNullOrWhiteSpace(CuttingListPath)
        && !string.IsNullOrWhiteSpace(OutputDirectory);

    private void RaiseRunStateChanged()
    {
        OnPropertyChanged(nameof(IsValid));
        OnPropertyChanged(nameof(ValidationError));
        OnPropertyChanged(nameof(ValidationMessage));
        OnPropertyChanged(nameof(CanRun));
        RunCommand.RaiseCanExecuteChanged();
    }
}
