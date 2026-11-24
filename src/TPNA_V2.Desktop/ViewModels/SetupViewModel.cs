using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Models;
using TPNA_V2.Desktop.Mvvm;
using TPNA_V2.Domain;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>
/// Job setup screen. Every numeric field is validated exactly like the job settings contract
/// so the UI cannot submit a configuration the domain would reject. File pickers are delegates, which
/// keeps the view model testable without a WPF dialog.
///
/// <para><b>Two paths, not three.</b> The screen asks for a parts folder and an output folder. The
/// parts folder is the part list — there is no part-table file to choose any more — so the third
/// picker and its field are gone rather than left disabled.</para>
/// </summary>
public sealed class SetupViewModel : ObservableObject
{
    private static readonly string[] StrategyNames = { "ffd", "best-fit", "random" };

    private readonly Func<string?> _pickFolder;
    private readonly Action<AppSettings>? _persist;
    private readonly Func<IReadOnlyList<PartImportRowSnapshot>, ImportPartsResult?>? _importParts;
    private readonly Action? _saveJob;
    private readonly Action? _openJob;

    private string _partsDirectory;
    private ImportPartsResult? _importedParts;
    private string _outputDirectory;
    private double _startGapMm;
    private double _interPartGapMm;
    private double _rightClampDeadzoneMm;
    private double _kerfMm;
    private double _remnantThresholdMm;
    private string _strategy;
    private bool _allowCommonCuts;
    private bool _previewMesh;
    private bool _isRunning;
    private RecentJob[] _recentJobs;
    private RecentJob[] _recentJobItems;
    private readonly ObservableCollection<StockRowViewModel> _stockRows;
    private readonly HashSet<StockRowViewModel> _subscribedRows = new(ReferenceEqualityComparer.Instance);

    public SetupViewModel(Func<string?> pickFolder)
        : this(pickFolder, AppSettingsStore.Load(), AppSettingsStore.Save, importParts: null)
    {
    }

    public SetupViewModel(
        Func<string?> pickFolder,
        AppSettings defaults,
        Action<AppSettings>? persist = null,
        Func<IReadOnlyList<PartImportRowSnapshot>, ImportPartsResult?>? importParts = null,
        Action? saveJob = null,
        Action? openJob = null)
    {
        _pickFolder = pickFolder ?? throw new ArgumentNullException(nameof(pickFolder));
        _persist = persist;
        _importParts = importParts;
        _saveJob = saveJob;
        _openJob = openJob;

        _partsDirectory = defaults.PartsDirectory;
        _outputDirectory = defaults.OutputDirectory;
        _startGapMm = defaults.StartGapMm;
        _interPartGapMm = defaults.InterPartGapMm;
        _rightClampDeadzoneMm = defaults.RightClampDeadzoneMm;
        _kerfMm = defaults.KerfMm;
        _remnantThresholdMm = defaults.RemnantThresholdMm;
        _strategy = defaults.Strategy;
        _allowCommonCuts = defaults.CommonCuts;
        _previewMesh = defaults.PreviewMesh;
        _recentJobs = defaults.RecentJobs ?? Array.Empty<RecentJob>();
        _recentJobItems = _recentJobs.Length == 0 ? Array.Empty<RecentJob>() : _recentJobs.Reverse().ToArray();
        _stockRows = new ObservableCollection<StockRowViewModel>(RowsFrom(defaults));
        _importedParts = RestoreImportedParts(defaults.SavedParts, defaults.AssemblyMultiplier);

        // Every row, however it arrives (a settings file, the Add button, a caller editing the
        // collection directly), is watched for field changes and re-validated when the set changes.
        _stockRows.CollectionChanged += OnStockRowsCollectionChanged;
        foreach (StockRowViewModel row in _stockRows)
        {
            if (_subscribedRows.Add(row))
            {
                row.Changed += OnStockRowChanged;
            }
        }

        ImportPartsCommand = new RelayCommand(ImportParts);
        BrowsePartsCommand = new RelayCommand(BrowseParts);
        BrowseOutputCommand = new RelayCommand(BrowseOutput);
        AddStockRowCommand = new RelayCommand(AddStockRow);
        RemoveStockRowCommand = new RelayCommand(RemoveStockRow, parameter => parameter is StockRowViewModel);
        LoadRecentJobCommand = new RelayCommand(LoadRecentJob, parameter => parameter is RecentJob);
        SaveJobCommand = new RelayCommand(ExecuteSaveJob, () => !IsRunning && (_saveJob is not null || SaveJobRequested is not null));
        OpenJobCommand = new RelayCommand(ExecuteOpenJob, () => !IsRunning && (_openJob is not null || OpenJobRequested is not null));
        RunCommand = new RelayCommand(ExecuteRun, () => CanRun);
    }

    /// <summary>Raised with a fully built <see cref="PrototypeOptions"/> when Run is pressed.</summary>
    public event EventHandler<PrototypeOptions>? RunRequested;

    /// <summary>Raised when the operator clicks "Save job…".</summary>
    public event EventHandler? SaveJobRequested;

    /// <summary>Raised when the operator clicks "Open job…".</summary>
    public event EventHandler? OpenJobRequested;

    public string PartsDirectory
    {
        get => _partsDirectory;
        set
        {
            if (SetProperty(ref _partsDirectory, value))
            {
                OnPropertyChanged(nameof(PartsSummary));
                RaiseRunStateChanged();
            }
        }
    }

    /// <summary>True once the operator has confirmed a part selection through the Import dialog.</summary>
    public bool HasImportedParts => _importedParts is { SelectedParts.Count: > 0 };

    /// <summary>Read-only summary displayed beside the Import button on Setup.</summary>
    public string PartsSummary
    {
        get
        {
            if (_importedParts is { SelectedParts.Count: > 0 } imported)
            {
                int active = imported.SelectedParts.Count;
                int pieces = imported.TotalPieces;
                int skipped = imported.Rows.Count(r => r.Status == PartRowStatus.Ready && r.Quantity == 0);
                string text = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{active} {(active == 1 ? "part" : "parts")} · {pieces} {(pieces == 1 ? "piece" : "pieces")}");
                if (imported.AssemblyMultiplier > 1)
                {
                    text = string.Create(CultureInfo.InvariantCulture, $"{text} (×{imported.AssemblyMultiplier})");
                }

                return skipped > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{text} ({skipped} skipped)")
                    : text;
            }

            if (!string.IsNullOrWhiteSpace(PartsDirectory))
            {
                return $"Folder: {PartsDirectory}";
            }

            return "No parts imported yet — click Import parts… to choose CAD files.";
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

    /// <summary>
    /// The single-length shorthand, kept because the rest of the run still speaks of one reference
    /// length. It is a view of <see cref="StockRows"/>, never a second copy of the rack:
    ///
    /// <para>One unlimited row is not a rack — it is exactly the setting this screen had before the
    /// rack existed, so <see cref="StockLengthMm"/> is that row's length and
    /// <see cref="BuildOptions"/> emits no rack at all. Any other shape is a real rack, and the
    /// reference length becomes the longest bar, which is the same rule the CLI applies to
    /// <c>--stock-batch</c> (see <c>TPNA_V2.Cli/Program.cs</c>).</para>
    ///
    /// <para>Assigning only means anything while there is a single unlimited row (nothing on the
    /// screen binds this property any more); on a real rack it is a no-op.</para>
    /// </summary>
    public double StockLengthMm
    {
        get => IsLegacySingleLength ? _stockRows[0].LengthMm : LongestLengthMm;
        set
        {
            if (!IsLegacySingleLength)
            {
                return;
            }

            _stockRows[0].LengthMm = value;
            OnPropertyChanged();
        }
    }

    /// <summary>The rack as editable rows. The screen's editor; the run reads it through <see cref="BuildOptions"/>.</summary>
    public ObservableCollection<StockRowViewModel> StockRows => _stockRows;

    /// <summary>
    /// Leftover at a bar's end at or above which it goes back on the rack instead of the scrap bin.
    /// Passed straight through to the nester's job settings.
    /// </summary>
    public double RemnantThresholdMm
    {
        get => _remnantThresholdMm;
        set
        {
            if (SetProperty(ref _remnantThresholdMm, value))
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
                OnPropertyChanged(nameof(StrategyDescription));
                RaiseRunStateChanged();
            }
        }
    }

    public bool AllowCommonCuts
    {
        get => _allowCommonCuts;
        set => SetProperty(ref _allowCommonCuts, value);
    }

    /// <summary>
    /// Persisted switch for the desktop's 3D preview: the export worker also writes the display mesh.
    /// Off by default, because a run that never opens the preview must not pay for the tessellation
    /// or the payload. Lives here (not on the Export screen) so the choice survives a restart with
    /// every other job setting.
    /// </summary>
    public bool PreviewMesh
    {
        get => _previewMesh;
        set => SetProperty(ref _previewMesh, value);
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

    public IReadOnlyList<StrategyOption> StrategyOptions => StrategyCatalog.All;

    public string StrategyDescription => StrategyCatalog.DescriptionForKey(Strategy);

    /// <summary>Null when every numeric/strategy field satisfies the job settings contract.</summary>
    public string? ValidationError => Validate();

    /// <summary>
    /// Why Run is disabled, in the order the user can fix it: missing paths first, then the first
    /// invalid field. Empty only when nothing blocks a run.
    /// </summary>
    public string ValidationMessage => !HasPaths()
        ? (!HasParts()
            ? "Import parts and select an output folder."
            : "Select an output folder.")
        : ValidationError ?? string.Empty;

    public bool IsValid => ValidationError is null;

    public bool CanRun => !IsRunning && IsValid && HasPaths();

    /// <summary>Remembered runs, newest first, for the Recent jobs card.</summary>
    public IReadOnlyList<RecentJob> RecentJobItems => _recentJobItems;

    public bool HasRecentJobs => _recentJobItems.Length > 0;

    public RelayCommand ImportPartsCommand { get; }

    public RelayCommand BrowsePartsCommand { get; }

    public RelayCommand BrowseOutputCommand { get; }

    public RelayCommand AddStockRowCommand { get; }

    /// <summary>Removes the row passed as the command parameter; disabled for a non-row argument.</summary>
    public RelayCommand RemoveStockRowCommand { get; }

    /// <summary>Loads a recent job's parts folder and clears any prior per-file import selection.</summary>
    public RelayCommand LoadRecentJobCommand { get; }

    public RelayCommand SaveJobCommand { get; }

    public RelayCommand OpenJobCommand { get; }

    public RelayCommand RunCommand { get; }

    private void ImportParts()
    {
        if (_importParts is null)
        {
            return;
        }

        IReadOnlyList<PartImportRowSnapshot> existing = _importedParts?.Rows.IsDefaultOrEmpty == false
            ? _importedParts.Rows
            : Array.Empty<PartImportRowSnapshot>();

        ImportPartsResult? accepted = _importParts(existing);
        if (accepted is null)
        {
            return;
        }

        _importedParts = accepted;
        string? commonDir = CommonDirectoryOrFirst(accepted.PartFiles);
        if (!string.IsNullOrWhiteSpace(commonDir))
        {
            _partsDirectory = commonDir;
            OnPropertyChanged(nameof(PartsDirectory));
        }

        OnPropertyChanged(nameof(HasImportedParts));
        OnPropertyChanged(nameof(PartsSummary));
        RaiseRunStateChanged();
    }

    private static string? CommonDirectoryOrFirst(ImmutableArray<string> files)
    {
        if (files.IsDefaultOrEmpty)
        {
            return null;
        }

        string? firstDir = Path.GetDirectoryName(files[0]);
        return firstDir;
    }

    private void BrowseParts()
    {
        string? picked = _pickFolder();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            PartsDirectory = picked;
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

    /// <summary>
    /// The rows a settings file describes. An empty rack is not "no stock": it is the pre-rack
    /// single length with an unlimited supply, so the screen opens looking exactly as it always has.
    /// </summary>
    private static IEnumerable<StockRowViewModel> RowsFrom(AppSettings settings)
    {
        if (settings.StockBatches.IsDefaultOrEmpty)
        {
            return new[] { new StockRowViewModel(settings.StockLengthMm, int.MaxValue) };
        }

        return settings.StockBatches.Select(batch => new StockRowViewModel(batch.LengthMm, batch.Count));
    }

    /// <summary>True while the rows say nothing the rack can add to: one length, unlimited.</summary>
    private bool IsLegacySingleLength =>
        _stockRows.Count == 1 && _stockRows[0].IsUnlimited;

    /// <summary>The longest bar on the rack, 0 when there is none — the CLI's rule for --stock-batch.</summary>
    private double LongestLengthMm => _stockRows.Count == 0 ? 0 : _stockRows.Max(row => row.LengthMm);

    /// <summary>
    /// Adds a row at the longest length, so the new row is a second count of a length already on the
    /// rack rather than a duplicate the validation would immediately reject.
    /// </summary>
    private void AddStockRow()
    {
        double length = LongestLengthMm > 0 ? LongestLengthMm : 6000;
        var row = new StockRowViewModel(length, 1);
        Attach(row);
        OnStockRowsChanged();
    }

    private void RemoveStockRow(object? parameter)
    {
        if (parameter is not StockRowViewModel row || !_stockRows.Contains(row))
        {
            return;
        }

        // The screen always shows at least one row: an empty rack has no meaning to an operator,
        // and "no stock lengths" is not a job the run button should be able to submit.
        if (_stockRows.Count == 1)
        {
            return;
        }

        _stockRows.Remove(row);
    }

    private void Attach(StockRowViewModel row)
    {
        _stockRows.Add(row);
    }

    /// <summary>
    /// Keeps exactly one change subscription per row currently in the list. Tracking the subscribed
    /// set matters: <see cref="StockRows"/> is a public collection, so a caller can replace every row
    /// with <c>Clear()</c> + adds, and the discarded rows must not keep notifying this view model.
    /// </summary>
    private void OnStockRowsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _subscribedRows.RemoveWhere(row => !_stockRows.Contains(row));

        foreach (StockRowViewModel row in _stockRows)
        {
            if (_subscribedRows.Add(row))
            {
                row.Changed += OnStockRowChanged;
            }
        }

        OnStockRowsChanged();
    }

    private void OnStockRowChanged(object? sender, EventArgs e)
    {
        RaiseRunStateChanged();
        OnPropertyChanged(nameof(StockLengthMm));
    }

    private void OnStockRowsChanged()
    {
        RaiseRunStateChanged();
        OnPropertyChanged(nameof(StockLengthMm));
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

    private void LoadRecentJob(object? parameter)
    {
        if (parameter is not RecentJob job || string.IsNullOrWhiteSpace(job.PartsDirectory))
        {
            return;
        }

        _importedParts = null;
        OnPropertyChanged(nameof(HasImportedParts));
        if (!string.Equals(_partsDirectory, job.PartsDirectory, StringComparison.Ordinal))
        {
            _partsDirectory = job.PartsDirectory;
            OnPropertyChanged(nameof(PartsDirectory));
        }

        OnPropertyChanged(nameof(PartsSummary));
        RaiseRunStateChanged();
    }

    private void ExecuteSaveJob()
    {
        _saveJob?.Invoke();
        SaveJobRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ExecuteOpenJob()
    {
        _openJob?.Invoke();
        OpenJobRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Remembers a completed run. The stock count is only known after nesting, so it is the
    /// shell that calls this once a run has returned a result.
    /// </summary>
    public void RecordCompletedRun(int stockCount)
    {
        AppSettings next = Snapshot().WithRecentJob(
            new RecentJob(DateTimeOffset.Now, PartsDirectory, stockCount));

        _recentJobs = next.RecentJobs;
        _recentJobItems = _recentJobs.Length == 0 ? Array.Empty<RecentJob>() : _recentJobs.Reverse().ToArray();
        OnPropertyChanged(nameof(RecentJobItems));
        OnPropertyChanged(nameof(HasRecentJobs));

        _persist?.Invoke(next);
    }

    /// <summary>The settings file view of the fields, carrying the history the session loaded.</summary>
    private AppSettings Snapshot() => new(
        PartsDirectory: PartsDirectory,
        OutputDirectory: OutputDirectory,
        StockLengthMm: StockLengthMm,
        StartGapMm: StartGapMm,
        InterPartGapMm: InterPartGapMm,
        RightClampDeadzoneMm: RightClampDeadzoneMm,
        KerfMm: KerfMm,
        Strategy: Strategy,
        CommonCuts: AllowCommonCuts,
        StockBatches: RackBatches(),
        RemnantThresholdMm: RemnantThresholdMm,
        PreviewMesh: PreviewMesh,
        SavedParts: SavedPartsSnapshot(),
        AssemblyMultiplier: _importedParts?.AssemblyMultiplier ?? 1)
    {
        RecentJobs = _recentJobs,
    };

    /// <summary>Builds a portable <see cref="JobDocument"/> for saving to a <c>.tpna</c> file.</summary>
    public JobDocument ToJobDocument() => new(
        Version: JobDocument.CurrentVersion,
        PartsDirectory: PartsDirectory,
        OutputDirectory: OutputDirectory,
        Parts: SavedPartsSnapshot(),
        AssemblyMultiplier: _importedParts?.AssemblyMultiplier ?? 1,
        StockLengthMm: StockLengthMm,
        StockBatches: RackBatches(),
        RemnantThresholdMm: RemnantThresholdMm,
        StartGapMm: StartGapMm,
        InterPartGapMm: InterPartGapMm,
        RightClampDeadzoneMm: RightClampDeadzoneMm,
        KerfMm: KerfMm,
        Strategy: Strategy,
        CommonCuts: AllowCommonCuts,
        PreviewMesh: PreviewMesh);

    /// <summary>Loads a saved <see cref="JobDocument"/> into Setup, replacing current fields and parts.</summary>
    public void ApplyJobDocument(JobDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        _partsDirectory = document.PartsDirectory ?? string.Empty;
        _outputDirectory = document.OutputDirectory ?? string.Empty;
        _startGapMm = document.StartGapMm;
        _interPartGapMm = document.InterPartGapMm;
        _rightClampDeadzoneMm = document.RightClampDeadzoneMm;
        _kerfMm = document.KerfMm;
        _remnantThresholdMm = document.RemnantThresholdMm;
        _strategy = document.Strategy;
        _allowCommonCuts = document.CommonCuts;
        _previewMesh = document.PreviewMesh;
        _importedParts = RestoreImportedParts(document.Parts, document.AssemblyMultiplier);

        _stockRows.Clear();
        if (document.StockBatches.IsDefaultOrEmpty)
        {
            _stockRows.Add(new StockRowViewModel(document.StockLengthMm, int.MaxValue));
        }
        else
        {
            foreach (StockBatch batch in document.StockBatches)
            {
                _stockRows.Add(new StockRowViewModel(batch.LengthMm, batch.Count));
            }
        }

        OnPropertyChanged(nameof(PartsDirectory));
        OnPropertyChanged(nameof(OutputDirectory));
        OnPropertyChanged(nameof(HasImportedParts));
        OnPropertyChanged(nameof(PartsSummary));
        OnPropertyChanged(nameof(StockLengthMm));
        OnPropertyChanged(nameof(StartGapMm));
        OnPropertyChanged(nameof(InterPartGapMm));
        OnPropertyChanged(nameof(RightClampDeadzoneMm));
        OnPropertyChanged(nameof(KerfMm));
        OnPropertyChanged(nameof(RemnantThresholdMm));
        OnPropertyChanged(nameof(Strategy));
        OnPropertyChanged(nameof(StrategyDescription));
        OnPropertyChanged(nameof(AllowCommonCuts));
        OnPropertyChanged(nameof(PreviewMesh));
        RaiseRunStateChanged();
    }

    /// <summary>Notifies Save/Open commands after external event handlers subscribe.</summary>
    public void RefreshJobFileCommands()
    {
        SaveJobCommand.RaiseCanExecuteChanged();
        OpenJobCommand.RaiseCanExecuteChanged();
    }

    private ImmutableArray<SavedPartEntry> SavedPartsSnapshot()
    {
        if (_importedParts is null || _importedParts.Rows.IsDefaultOrEmpty)
        {
            return default;
        }

        return _importedParts.Rows
            .Where(r => r.Status != PartRowStatus.Failed)
            .Select(r => new SavedPartEntry(r.FilePath, r.Quantity))
            .ToImmutableArray();
    }

    private static ImportPartsResult? RestoreImportedParts(
        ImmutableArray<SavedPartEntry> savedParts,
        int assemblyMultiplier)
    {
        if (savedParts.IsDefaultOrEmpty)
        {
            return null;
        }

        int multiplier = Math.Max(1, assemblyMultiplier);
        var snapshots = ImmutableArray.CreateBuilder<PartImportRowSnapshot>(savedParts.Length);
        var selected = new List<SelectedPart>(savedParts.Length);

        foreach (SavedPartEntry entry in savedParts)
        {
            if (string.IsNullOrWhiteSpace(entry.FilePath))
            {
                continue;
            }

            string stem = Path.GetFileNameWithoutExtension(entry.FilePath);
            int qty = Math.Clamp(entry.Quantity, 0, PartImportRowViewModel.MaxQuantity);
            snapshots.Add(new PartImportRowSnapshot(
                entry.FilePath,
                stem,
                PartRowStatus.Ready,
                string.Empty,
                null,
                null,
                qty));

            if (qty > 0)
            {
                selected.Add(new SelectedPart(stem, stem, entry.FilePath, qty * multiplier));
            }
        }

        return selected.Count > 0
            ? new ImportPartsResult(selected, snapshots.ToImmutable(), multiplier)
            : null;
    }

    /// <summary>The exact run configuration the fields describe.</summary>
    public PrototypeOptions BuildOptions() => new(
        PartsDirectory: PartsDirectory,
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
        KerfMm: KerfMm,
        StockBatches: RackBatches(),
        RemnantThresholdMm: RemnantThresholdMm,
        Quantities: _importedParts is not null ? _importedParts.Quantities : default,
        PartFiles: _importedParts is not null ? _importedParts.PartFiles : default);

    /// <summary>
    /// The rack to hand the runner, or <c>default</c> for the legacy single unlimited length. That
    /// empty array is what makes the run take the pre-rack path in
    /// <see cref="PrototypeRunner"/> — the guarantee that an unchanged screen behaves exactly as it
    /// did before the rack existed.
    /// </summary>
    private ImmutableArray<StockBatch> RackBatches() =>
        IsLegacySingleLength
            ? default
            : _stockRows.Select(row => row.ToBatch()).ToImmutableArray();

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

        if (!double.IsFinite(RemnantThresholdMm) || RemnantThresholdMm < 0)
        {
            return "Remnant minimum must be a finite number of at least 0 mm.";
        }

        if (StartGapMm + RightClampDeadzoneMm >= StockLengthMm)
        {
            return "Start gap + right clamp must leave a positive usable span.";
        }

        if (Array.IndexOf(StrategyNames, Strategy) < 0)
        {
            return "Strategy must be ffd, best-fit or random.";
        }

        return ValidateRack();
    }

    /// <summary>
    /// The rack rules, each naming the row that breaks them so an operator with six lengths knows
    /// which one to fix. Duplicate lengths use exact equality, the same test
    /// <see cref="StockInventory"/> applies when it refuses a rack.
    /// </summary>
    private string? ValidateRack()
    {
        for (int i = 0; i < _stockRows.Count; i++)
        {
            StockRowViewModel row = _stockRows[i];
            int number = i + 1;

            if (!double.IsFinite(row.LengthMm) || row.LengthMm <= 0)
            {
                return $"Stock length (row {number.ToString(CultureInfo.InvariantCulture)}) " +
                    "must be a finite number greater than 0.";
            }

            if (StartGapMm + RightClampDeadzoneMm >= row.LengthMm)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"Start gap + right clamp leaves no usable span on row {number} ({row.LengthMm:0.###} mm bar).");
            }

            if (!row.IsUnlimited && row.Count < 1)
            {
                return $"Stock count (row {number.ToString(CultureInfo.InvariantCulture)}) " +
                    "must be at least 1 bar, or mark the row unlimited.";
            }
        }

        foreach (IGrouping<double, StockRowViewModel> duplicate in _stockRows.GroupBy(row => row.LengthMm))
        {
            if (duplicate.Count() > 1)
            {
                return $"The rack lists {duplicate.Key.ToString("0.###", CultureInfo.InvariantCulture)} mm " +
                    "twice; combine them into one row.";
            }
        }

        return null;
    }

    private bool HasParts() =>
        HasImportedParts || !string.IsNullOrWhiteSpace(PartsDirectory);

    private bool HasPaths() =>
        HasParts() && !string.IsNullOrWhiteSpace(OutputDirectory);

    private void RaiseRunStateChanged()
    {
        OnPropertyChanged(nameof(IsValid));
        OnPropertyChanged(nameof(ValidationError));
        OnPropertyChanged(nameof(ValidationMessage));
        OnPropertyChanged(nameof(CanRun));
        RunCommand.RaiseCanExecuteChanged();
        SaveJobCommand.RaiseCanExecuteChanged();
        OpenJobCommand.RaiseCanExecuteChanged();
    }
}
