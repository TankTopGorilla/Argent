using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using Argent.Application;
using Argent.Desktop.Localization;
using Argent.Desktop.Models;
using Argent.Desktop.Mvvm;
using Argent.Domain;

namespace Argent.Desktop.ViewModels;

/// <summary>One optimization objective choice shown in Setup.</summary>
public sealed record ObjectiveOption(NestObjective Value, string DisplayName);

/// <summary>One stock profile category choice shown in Setup.</summary>
public sealed record ProfileCategoryOption(StockProfileCategory Value, string DisplayName);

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
    private const string DefaultProfileOverrideLabel = "RectangularTube 40x40x4";

    private static readonly string[] StrategyNames =
        StrategyCatalog.All.Select(option => option.Key).ToArray();

    private static ImmutableArray<ObjectiveOption> BuildObjectiveOptions() => ImmutableArray.Create(
        new ObjectiveOption(NestObjective.MinimizeStocks, Loc.Current["Setup.ObjectiveMinStocks"]),
        new ObjectiveOption(NestObjective.MaximizeLongestRemnant, Loc.Current["Setup.ObjectiveMaxRemnant"]));

    private static ImmutableArray<ProfileCategoryOption> BuildProfileCategoryOptions() => ImmutableArray.Create(
        new ProfileCategoryOption(StockProfileCategory.RectangularTube, Loc.Current["Setup.CategoryRectTube"]),
        new ProfileCategoryOption(StockProfileCategory.RoundPipe, Loc.Current["Setup.CategoryRoundPipe"]),
        new ProfileCategoryOption(StockProfileCategory.Channel, Loc.Current["Setup.CategoryChannel"]),
        new ProfileCategoryOption(StockProfileCategory.Angle, Loc.Current["Setup.CategoryAngle"]),
        new ProfileCategoryOption(StockProfileCategory.IBeam, Loc.Current["Setup.CategoryIBeam"]));

    private ImmutableArray<ObjectiveOption> _objectiveOptions;
    private ImmutableArray<ProfileCategoryOption> _profileCategoryOptions;

    private readonly Func<string?> _pickFolder;
    private readonly Action<AppSettings>? _persist;
    private readonly Func<IReadOnlyList<PartImportRowSnapshot>, ImportPartsResult?>? _importParts;
    private readonly Action? _saveJob;
    private readonly Action? _openJob;
    private readonly string _remnantsPath;

    private string _partsDirectory;
    private ImportPartsResult? _importedParts;
    private string _outputDirectory;
    private double _startGapMm;
    private double _headTrimMm;
    private double _interPartGapMm;
    private double _rightClampDeadzoneMm;
    private double _kerfMm;
    private double _remnantThresholdMm;
    private string _strategy;
    private NestObjective _objective;
    private bool _allowCommonCuts;
    private bool _allowClampTailRecovery;
    private bool _previewMesh;
    private bool _isRunning;
    private CutAngleDisplayMode _cutAngleDisplay;
    private string _materialKey;
    private double _materialDensityKgPerM3;
    private MaterialPricingMode _pricingMode;
    private double _materialUnitPrice;
    private string _currencySymbol;
    private string _language;
    private bool _allowUnlistedProfileFallback;
    private bool _suppressJobDocumentApplied;
    private RecentJob[] _recentJobs;
    private RecentJob[] _recentJobItems;
    private ImmutableArray<RemnantStockItem> _savedRemnants = ImmutableArray<RemnantStockItem>.Empty;
    private readonly ObservableCollection<StockRowViewModel> _stockRows;
    private readonly HashSet<StockRowViewModel> _subscribedRows = new(ReferenceEqualityComparer.Instance);
    private readonly ObservableCollection<ProfileRackRowViewModel> _profileRackRows;
    private readonly HashSet<ProfileRackRowViewModel> _subscribedProfileRows = new(ReferenceEqualityComparer.Instance);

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
        Action? openJob = null,
        string? remnantsStorePath = null)
    {
        _pickFolder = pickFolder ?? throw new ArgumentNullException(nameof(pickFolder));
        _persist = persist;
        _importParts = importParts;
        _saveJob = saveJob;
        _openJob = openJob;
        _remnantsPath = string.IsNullOrWhiteSpace(remnantsStorePath)
            ? RemnantInventoryStore.DefaultPath
            : remnantsStorePath;

        _partsDirectory = defaults.PartsDirectory;
        _outputDirectory = defaults.OutputDirectory;
        _startGapMm = defaults.StartGapMm;
        _headTrimMm = defaults.HeadTrimMm;
        _interPartGapMm = defaults.InterPartGapMm;
        _rightClampDeadzoneMm = defaults.RightClampDeadzoneMm;
        _kerfMm = defaults.KerfMm;
        _remnantThresholdMm = defaults.RemnantThresholdMm;
        _strategy = defaults.Strategy;
        _objective = defaults.Objective;
        _allowCommonCuts = defaults.CommonCuts;
        _allowClampTailRecovery = defaults.ClampTailRecovery;
        _previewMesh = defaults.PreviewMesh;
        _cutAngleDisplay = Enum.IsDefined(defaults.CutAngleDisplay)
            ? defaults.CutAngleDisplay
            : CutAngleDisplayMode.NormalVsAxis;
        _materialKey = string.IsNullOrWhiteSpace(defaults.MaterialKey)
            ? MaterialEstimator.DefaultMaterialKey
            : defaults.MaterialKey;
        _materialDensityKgPerM3 = double.IsFinite(defaults.MaterialDensityKgPerM3) && defaults.MaterialDensityKgPerM3 >= 0
            ? defaults.MaterialDensityKgPerM3
            : MaterialEstimator.DefaultDensityKgPerM3;
        _pricingMode = defaults.PricingMode is MaterialPricingMode.PerKg or MaterialPricingMode.PerMeter
            ? defaults.PricingMode
            : MaterialPricingMode.PerKg;
        _materialUnitPrice = double.IsFinite(defaults.MaterialUnitPrice) && defaults.MaterialUnitPrice >= 0
            ? defaults.MaterialUnitPrice
            : 0;
        _currencySymbol = string.IsNullOrEmpty(defaults.CurrencySymbol)
            ? "$"
            : defaults.CurrencySymbol;
        _language = Loc.Normalize(defaults.Language);
        _allowUnlistedProfileFallback = defaults.AllowUnlistedProfileFallback;
        _recentJobs = defaults.RecentJobs ?? Array.Empty<RecentJob>();
        _recentJobItems = _recentJobs.Length == 0 ? Array.Empty<RecentJob>() : _recentJobs.Reverse().ToArray();
        _stockRows = new ObservableCollection<StockRowViewModel>(RowsFrom(defaults));
        _profileRackRows = new ObservableCollection<ProfileRackRowViewModel>(ProfileRowsFrom(defaults.ProfileStockRacks));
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

        _profileRackRows.CollectionChanged += OnProfileRackRowsCollectionChanged;
        foreach (ProfileRackRowViewModel row in _profileRackRows)
        {
            if (_subscribedProfileRows.Add(row))
            {
                row.Changed += OnProfileRackRowChanged;
            }
        }

        ImportPartsCommand = new RelayCommand(ImportParts);
        BrowsePartsCommand = new RelayCommand(BrowseParts);
        BrowseOutputCommand = new RelayCommand(BrowseOutput);
        AddStockRowCommand = new RelayCommand(AddStockRow);
        RemoveStockRowCommand = new RelayCommand(RemoveStockRow, parameter => parameter is StockRowViewModel);
        AddProfileRackRowCommand = new RelayCommand(AddProfileRackRow);
        RemoveProfileRackRowCommand = new RelayCommand(RemoveProfileRackRow, parameter => parameter is ProfileRackRowViewModel);
        PopulateProfileRackFromImportedCommand = new RelayCommand(
            PopulateProfileRackFromImported,
            () => CanPopulateProfileRackFromImported);
        LoadRemnantsIntoRackCommand = new RelayCommand(LoadRemnantsIntoRack, () => HasSavedRemnants);
        ClearSavedRemnantsCommand = new RelayCommand(ClearSavedRemnants, () => HasSavedRemnants);
        LoadRecentJobCommand = new RelayCommand(LoadRecentJob, parameter => parameter is RecentJob);
        SaveJobCommand = new RelayCommand(ExecuteSaveJob, () => !IsRunning && (_saveJob is not null || SaveJobRequested is not null));
        OpenJobCommand = new RelayCommand(ExecuteOpenJob, () => !IsRunning && (_openJob is not null || OpenJobRequested is not null));
        RunCommand = new RelayCommand(ExecuteRun, () => CanRun);
        RunAndExportCommand = new RelayCommand(ExecuteRunAndExport, () => CanRun);

        _objectiveOptions = BuildObjectiveOptions();
        _profileCategoryOptions = BuildProfileCategoryOptions();

        RefreshRemnants();
        PropertyChangedEventManager.AddHandler(Loc.Current, OnLanguageChanged, nameof(Loc.Language));
    }

    /// <summary>Raised with a fully built <see cref="PrototypeOptions"/> when Run is pressed.</summary>
    public event EventHandler<PrototypeOptions>? RunRequested;

    /// <summary>Raised with a fully built <see cref="PrototypeOptions"/> when Nest &amp; export is pressed.</summary>
    public event EventHandler<PrototypeOptions>? RunAndExportRequested;

    /// <summary>Raised when the operator clicks "Save job…".</summary>
    public event EventHandler? SaveJobRequested;

    /// <summary>Raised when the operator clicks "Open job…".</summary>
    public event EventHandler? OpenJobRequested;

    /// <summary>Raised when the operator loads an entry from the Recent jobs card.</summary>
    public event EventHandler<RecentJob>? RecentJobLoaded;

    /// <summary>Raised after <see cref="ApplyJobDocument"/> replaces setup fields (e.g. Open job file).</summary>
    public event EventHandler? JobDocumentApplied;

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

    /// <summary>Current assembly quantity multiplier carried by the imported part list (at least 1).</summary>
    public int AssemblyMultiplier => _importedParts?.AssemblyMultiplier ?? 1;

    /// <summary>Read-only summary displayed beside the Import button on Setup.</summary>
    public string PartsSummary
    {
        get
        {
            bool tr = Loc.Current.Language == Loc.Turkish;
            if (_importedParts is { SelectedParts.Count: > 0 } imported)
            {
                int active = imported.SelectedParts.Count;
                int pieces = imported.TotalPieces;
                int skipped = imported.Rows.Count(r => r.Status == PartRowStatus.Ready && r.Quantity == 0);
                string text = tr
                    ? string.Create(CultureInfo.InvariantCulture, $"{active} parça · {pieces} adet")
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"{active} {(active == 1 ? "part" : "parts")} · {pieces} {(pieces == 1 ? "piece" : "pieces")}");
                if (imported.AssemblyMultiplier > 1)
                {
                    text = string.Create(CultureInfo.InvariantCulture, $"{text} (×{imported.AssemblyMultiplier})");
                }

                return skipped > 0
                    ? (tr
                        ? string.Create(CultureInfo.InvariantCulture, $"{text} ({skipped} atlandı)")
                        : string.Create(CultureInfo.InvariantCulture, $"{text} ({skipped} skipped)"))
                    : text;
            }

            if (!string.IsNullOrWhiteSpace(PartsDirectory))
            {
                return tr ? $"Klasör: {PartsDirectory}" : $"Folder: {PartsDirectory}";
            }

            return tr
                ? "Henüz parça içe aktarılmadı — CAD dosyalarını seçmek için Parçaları İçe Aktar… butonuna tıklayın."
                : "No parts imported yet — click Import parts… to choose CAD files.";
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
    /// <c>--stock-batch</c> (see <c>Argent.Cli/Program.cs</c>).</para>
    ///
    /// <para>Assigning only means anything while there is a single unlimited row (nothing on the
    /// screen binds this property any more); on a real rack it is a no-op.</para>
    /// </summary>
    public double StockLengthMm
    {
        get
        {
            if (!_allowUnlistedProfileFallback)
            {
                return _profileRackRows.Count > 0
                    ? _profileRackRows.Max(row => row.LengthMm)
                    : 6000;
            }

            return IsLegacySingleLength ? _stockRows[0].LengthMm : LongestLengthMm;
        }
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

    /// <summary>
    /// When true, profiles not listed in the categorized stock rack fall back to the fallback bars
    /// below; when false, unlisted profiles fail cleanly with a clear profile shortage reason.
    /// </summary>
    public bool AllowUnlistedProfileFallback
    {
        get => _allowUnlistedProfileFallback;
        set
        {
            if (SetProperty(ref _allowUnlistedProfileFallback, value))
            {
                OnPropertyChanged(nameof(StockLengthMm));
                RaiseRunStateChanged();
            }
        }
    }

    /// <summary>The rack as editable rows. The screen's editor; the run reads it through <see cref="BuildOptions"/>.</summary>
    public ObservableCollection<StockRowViewModel> StockRows => _stockRows;

    /// <summary>Optional per-profile stock rack overrides.</summary>
    public ObservableCollection<ProfileRackRowViewModel> ProfileRackRows => _profileRackRows;

    /// <summary>True when at least one per-profile stock override row exists.</summary>
    public bool HasProfileRackRows => _profileRackRows.Count > 0;

    /// <summary>Number of reusable remnants currently stored in the persistent rack inventory.</summary>
    public int SavedRemnantCount => _savedRemnants.Length;

    /// <summary>True when at least one saved remnant is available to pull into the rack.</summary>
    public bool HasSavedRemnants => _savedRemnants.Length > 0;

    /// <summary>Operator-facing summary of saved remnants on the rack.</summary>
    public string SavedRemnantsSummary
    {
        get
        {
            bool tr = Loc.Current.Language == Loc.Turkish;
            if (_savedRemnants.Length == 0)
            {
                return tr ? "Kayıtlı artık yok" : "No saved remnants";
            }

            double totalMm = _savedRemnants.Sum(item => item.LengthMm);
            return tr
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"Rafta {_savedRemnants.Length} kayıtlı artık (toplam {totalMm:0.#} mm)")
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{_savedRemnants.Length} saved {(_savedRemnants.Length == 1 ? "remnant" : "remnants")} on rack (total {totalMm:0.#} mm)");
        }
    }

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

    public double HeadTrimMm
    {
        get => _headTrimMm;
        set
        {
            if (SetProperty(ref _headTrimMm, value))
            {
                RaiseRunStateChanged();
            }
        }
    }

    private double EffectiveStartMm => StartGapMm + (HeadTrimMm > 0 ? HeadTrimMm + KerfMm : 0.0);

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
                OnPropertyChanged(nameof(HasClampTailHint));
                OnPropertyChanged(nameof(ClampTailHint));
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

    public NestObjective Objective
    {
        get => _objective;
        set => SetProperty(ref _objective, value);
    }

    public bool AllowCommonCuts
    {
        get => _allowCommonCuts;
        set => SetProperty(ref _allowCommonCuts, value);
    }

    public bool AllowClampTailRecovery
    {
        get => _allowClampTailRecovery;
        set
        {
            if (SetProperty(ref _allowClampTailRecovery, value))
            {
                OnPropertyChanged(nameof(HasClampTailHint));
                OnPropertyChanged(nameof(ClampTailHint));
            }
        }
    }

    /// <summary>Non-blocking operator hint when clamp tail recovery is enabled with 0 mm clamp deadzone.</summary>
    public bool HasClampTailHint => AllowClampTailRecovery && (!double.IsFinite(RightClampDeadzoneMm) || RightClampDeadzoneMm <= 0);

    public string ClampTailHint => HasClampTailHint
        ? (Loc.Current.Language == Loc.Turkish
            ? "Sağ klemp bölgesi 0 mm olduğu için klemp payı geri kazanımı şu an etkili olmaz — klemp değerini girin (örn. 250 mm)."
            : "Right clamp deadzone is 0 mm, so clamp tail recovery has no deadzone to reclaim yet — enter your chuck deadzone (e.g. 250 mm).")
        : string.Empty;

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

    public IReadOnlyList<ObjectiveOption> ObjectiveOptions => _objectiveOptions;

    /// <summary>Built-in workshop material presets selectable for the default rack and per-profile rows.</summary>
    public ImmutableArray<MaterialPreset> MaterialPresets => MaterialEstimator.Presets;

    /// <summary>Structural profile families selectable in the categorized stock inventory editor.</summary>
    public IReadOnlyList<ProfileCategoryOption> ProfileCategoryOptions => _profileCategoryOptions;

    /// <summary>Default stock material preset key applied to profiles without a categorized material override.</summary>
    public string DefaultMaterialKey
    {
        get => _materialKey;
        set
        {
            string requested = string.IsNullOrWhiteSpace(value)
                ? MaterialEstimator.DefaultMaterialKey
                : value.Trim();
            MaterialPreset preset = MaterialEstimator.FindPreset(requested);
            string nextKey = string.Equals(preset.Key, "custom", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(requested, "custom", StringComparison.OrdinalIgnoreCase)
                    ? requested
                    : preset.Key;

            if (SetProperty(ref _materialKey, nextKey))
            {
                if (!string.Equals(preset.Key, "custom", StringComparison.OrdinalIgnoreCase))
                {
                    _materialDensityKgPerM3 = preset.DensityKgPerM3;
                }

                OnPropertyChanged(nameof(MaterialSpec));
            }
        }
    }

    public string StrategyDescription => StrategyCatalog.DescriptionForKey(Strategy);

    /// <summary>Null when every numeric/strategy field satisfies the job settings contract.</summary>
    public string? ValidationError => Validate();

    /// <summary>
    /// Why Run is disabled, in the order the user can fix it: missing paths first, then the first
    /// invalid field. Empty only when nothing blocks a run.
    /// </summary>
    public string ValidationMessage => !HasPaths()
        ? (Loc.Current.Language == Loc.Turkish
            ? (!HasParts()
                ? "Parçaları içe aktarın ve bir çıktı klasörü seçin."
                : "Bir çıktı klasörü seçin.")
            : (!HasParts()
                ? "Import parts and select an output folder."
                : "Select an output folder."))
        : ValidationError ?? string.Empty;

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        _objectiveOptions = BuildObjectiveOptions();
        _profileCategoryOptions = BuildProfileCategoryOptions();

        OnPropertyChanged(nameof(ObjectiveOptions));
        OnPropertyChanged(nameof(Objective));
        OnPropertyChanged(nameof(ProfileCategoryOptions));
        foreach (ProfileRackRowViewModel row in _profileRackRows)
        {
            row.RefreshCategoryDisplay();
        }

        OnPropertyChanged(nameof(PartsSummary));
        OnPropertyChanged(nameof(SavedRemnantsSummary));
        OnPropertyChanged(nameof(ClampTailHint));
        OnPropertyChanged(nameof(ValidationMessage));
        OnPropertyChanged(nameof(StrategyDescription));
    }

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

    public RelayCommand AddProfileRackRowCommand { get; }

    /// <summary>Removes the per-profile override row passed as the command parameter.</summary>
    public RelayCommand RemoveProfileRackRowCommand { get; }

    /// <summary>Adds one categorized stock row for every unique recognized profile in imported parts not yet listed.</summary>
    public RelayCommand PopulateProfileRackFromImportedCommand { get; }

    /// <summary>Merges saved remnants from the persistent store into <see cref="StockRows"/>.</summary>
    public RelayCommand LoadRemnantsIntoRackCommand { get; }

    /// <summary>Clears all saved remnants from the persistent store.</summary>
    public RelayCommand ClearSavedRemnantsCommand { get; }

    /// <summary>Loads a recent job's parts folder and clears any prior per-file import selection.</summary>
    public RelayCommand LoadRecentJobCommand { get; }

    public RelayCommand SaveJobCommand { get; }

    public RelayCommand OpenJobCommand { get; }

    public RelayCommand RunCommand { get; }

    public RelayCommand RunAndExportCommand { get; }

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
        OnPropertyChanged(nameof(AssemblyMultiplier));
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

    private static IEnumerable<ProfileRackRowViewModel> ProfileRowsFrom(ImmutableArray<ProfileStockRack> racks)
    {
        if (racks.IsDefaultOrEmpty)
        {
            return Array.Empty<ProfileRackRowViewModel>();
        }

        var rows = new List<ProfileRackRowViewModel>();
        foreach (ProfileStockRack rack in racks)
        {
            if (string.IsNullOrWhiteSpace(rack.ProfileLabel) || rack.StockBatches.IsDefaultOrEmpty)
            {
                continue;
            }

            foreach (StockBatch batch in rack.StockBatches)
            {
                rows.Add(new ProfileRackRowViewModel(
                    rack.ProfileLabel,
                    batch.LengthMm,
                    batch.Count,
                    materialKey: rack.MaterialKey,
                    category: rack.Category));
            }
        }

        return rows;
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
        var current = new HashSet<StockRowViewModel>(_stockRows, ReferenceEqualityComparer.Instance);
        var removed = _subscribedRows.Where(row => !current.Contains(row)).ToArray();
        foreach (StockRowViewModel row in removed)
        {
            row.Changed -= OnStockRowChanged;
            _subscribedRows.Remove(row);
        }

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

    private bool CanPopulateProfileRackFromImported =>
        _importedParts is not null
        && !_importedParts.Rows.IsDefaultOrEmpty
        && _importedParts.Rows.Any(r =>
            r.Status == PartRowStatus.Ready && !string.IsNullOrWhiteSpace(r.ProfileLabel));

    private void AddProfileRackRow()
    {
        double length = LongestLengthMm > 0 ? LongestLengthMm : 6000;
        var row = new ProfileRackRowViewModel(
            SuggestProfileLabel(),
            length,
            int.MaxValue,
            materialKey: DefaultMaterialKey);
        _profileRackRows.Add(row);
    }

    private void PopulateProfileRackFromImported()
    {
        if (!CanPopulateProfileRackFromImported || _importedParts is null)
        {
            return;
        }

        var existingKeys = new HashSet<string>(
            _profileRackRows
                .Where(r => !string.IsNullOrWhiteSpace(r.ProfileLabel))
                .Select(r => ProfileStockRack.CanonicalGroupKey(r.Category, r.ProfileLabel)),
            StringComparer.OrdinalIgnoreCase);

        foreach (PartImportRowSnapshot importedRow in _importedParts.Rows)
        {
            if (importedRow.Status != PartRowStatus.Ready || string.IsNullOrWhiteSpace(importedRow.ProfileLabel))
            {
                continue;
            }

            string candidate = importedRow.ProfileLabel.Trim();
            string candidateKey = ProfileStockRack.CanonicalGroupKey(category: null, candidate);
            bool alreadyCovered = existingKeys.Contains(candidateKey)
                || _profileRackRows.Any(existing =>
                    !string.IsNullOrWhiteSpace(existing.ProfileLabel)
                    && new ProfileStockRack(existing.ProfileLabel, default, existing.MaterialKey, existing.Category)
                        .Matches(candidate));

            if (alreadyCovered)
            {
                continue;
            }

            existingKeys.Add(candidateKey);
            _profileRackRows.Add(new ProfileRackRowViewModel(
                candidate,
                lengthMm: 6000,
                count: 1,
                materialKey: DefaultMaterialKey));
        }
    }

    private void RemoveProfileRackRow(object? parameter)
    {
        if (parameter is not ProfileRackRowViewModel row || !_profileRackRows.Contains(row))
        {
            return;
        }

        _profileRackRows.Remove(row);
    }

    private string SuggestProfileLabel()
    {
        var overridden = new HashSet<string>(
            _profileRackRows
                .Select(r => r.ProfileLabel.Trim())
                .Where(label => label.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        if (_importedParts is not null && !_importedParts.Rows.IsDefaultOrEmpty)
        {
            foreach (PartImportRowSnapshot row in _importedParts.Rows)
            {
                if (row.Status != PartRowStatus.Ready || string.IsNullOrWhiteSpace(row.ProfileLabel))
                {
                    continue;
                }

                string candidate = row.ProfileLabel.Trim();
                if (!overridden.Contains(candidate))
                {
                    return candidate;
                }
            }
        }

        return DefaultProfileOverrideLabel;
    }

    private void OnProfileRackRowsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var current = new HashSet<ProfileRackRowViewModel>(_profileRackRows, ReferenceEqualityComparer.Instance);
        var removed = _subscribedProfileRows.Where(row => !current.Contains(row)).ToArray();
        foreach (ProfileRackRowViewModel row in removed)
        {
            row.Changed -= OnProfileRackRowChanged;
            _subscribedProfileRows.Remove(row);
        }

        foreach (ProfileRackRowViewModel row in _profileRackRows)
        {
            if (_subscribedProfileRows.Add(row))
            {
                row.Changed += OnProfileRackRowChanged;
            }
        }

        OnPropertyChanged(nameof(HasProfileRackRows));
        OnPropertyChanged(nameof(StockLengthMm));
        RaiseRunStateChanged();
    }

    private void OnProfileRackRowChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(StockLengthMm));
        RaiseRunStateChanged();
    }

    /// <summary>Reloads saved remnants from disk and updates the setup rack strip.</summary>
    public void RefreshRemnants()
    {
        _savedRemnants = RemnantInventoryStore.LoadFrom(_remnantsPath);
        OnPropertyChanged(nameof(SavedRemnantCount));
        OnPropertyChanged(nameof(SavedRemnantsSummary));
        OnPropertyChanged(nameof(HasSavedRemnants));
        LoadRemnantsIntoRackCommand.RaiseCanExecuteChanged();
        ClearSavedRemnantsCommand.RaiseCanExecuteChanged();
    }

    private void LoadRemnantsIntoRack()
    {
        RefreshRemnants();
        if (_savedRemnants.IsDefaultOrEmpty)
        {
            return;
        }

        foreach (IGrouping<(string ProfileKey, double LengthMm), RemnantStockItem> group in _savedRemnants
                     .GroupBy(item => (
                         ProfileKey: ProfileStockRack.CanonicalGroupKey(null, item.ProfileLabel),
                         LengthMm: item.LengthMm)))
        {
            int count = group.Count();
            string sampleLabel = group.First().ProfileLabel.Trim();
            double lengthMm = group.Key.LengthMm;

            ProfileRackRowViewModel? existingSameLength = _profileRackRows.FirstOrDefault(row =>
                !string.IsNullOrWhiteSpace(row.ProfileLabel)
                && new ProfileStockRack(row.ProfileLabel, default, row.MaterialKey, row.Category).Matches(sampleLabel)
                && row.LengthMm.Equals(lengthMm));

            if (existingSameLength is not null)
            {
                if (!existingSameLength.IsUnlimited)
                {
                    long combined = (long)existingSameLength.FiniteCount + count;
                    existingSameLength.FiniteCount = (int)Math.Min(int.MaxValue - 1, combined);
                }
                continue;
            }

            ProfileRackRowViewModel? sameProfileRow = _profileRackRows.FirstOrDefault(row =>
                !string.IsNullOrWhiteSpace(row.ProfileLabel)
                && new ProfileStockRack(row.ProfileLabel, default, row.MaterialKey, row.Category).Matches(sampleLabel));

            string materialKey = sameProfileRow?.MaterialKey ?? DefaultMaterialKey;
            _profileRackRows.Add(new ProfileRackRowViewModel(
                sampleLabel,
                lengthMm,
                count,
                materialKey: materialKey,
                category: sameProfileRow?.Category));
        }
    }

    private void ClearSavedRemnants()
    {
        if (!HasSavedRemnants)
        {
            return;
        }

        RemnantInventoryStore.Clear(_remnantsPath);
        RefreshRemnants();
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

    private void ExecuteRunAndExport()
    {
        if (!CanRun)
        {
            return;
        }

        _persist?.Invoke(Snapshot());
        RunAndExportRequested?.Invoke(this, BuildOptions());
    }

    private void LoadRecentJob(object? parameter)
    {
        if (parameter is not RecentJob job)
        {
            return;
        }

        if (job.Job is not null)
        {
            _suppressJobDocumentApplied = true;
            try
            {
                ApplyJobDocument(job.Job);
            }
            finally
            {
                _suppressJobDocumentApplied = false;
            }

            if (!HasImportedParts
                && !string.IsNullOrWhiteSpace(PartsDirectory)
                && TryPopulateImportedPartsFromDirectory(PartsDirectory))
            {
                OnPropertyChanged(nameof(HasImportedParts));
                OnPropertyChanged(nameof(AssemblyMultiplier));
                OnPropertyChanged(nameof(PartsSummary));
                RaiseRunStateChanged();
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(job.PartsDirectory))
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

            if (TryPopulateImportedPartsFromDirectory(job.PartsDirectory))
            {
                OnPropertyChanged(nameof(HasImportedParts));
            }

            OnPropertyChanged(nameof(PartsSummary));
            RaiseRunStateChanged();
        }

        _persist?.Invoke(Snapshot());
        RecentJobLoaded?.Invoke(this, job);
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
    public void RecordCompletedRun(int stockCount) =>
        RecordCompletedRun(stockCount, result: null, snapshotId: null);

    /// <summary>
    /// Remembers a completed run together with its full <see cref="JobDocument"/> and optional
    /// sidecar snapshot id so loading it from Recent jobs restores both Setup and Results.
    /// </summary>
    public void RecordCompletedRun(int stockCount, PrototypeResult? result, string? snapshotId = null)
    {
        JobDocument jobDoc = BuildCompletedJobDocument(result);
        AppSettings next = Snapshot().WithRecentJob(
            new RecentJob(DateTimeOffset.Now, PartsDirectory, stockCount, Job: jobDoc, SnapshotId: snapshotId));

        _recentJobs = next.RecentJobs;
        _recentJobItems = _recentJobs.Length == 0 ? Array.Empty<RecentJob>() : _recentJobs.Reverse().ToArray();
        OnPropertyChanged(nameof(RecentJobItems));
        OnPropertyChanged(nameof(HasRecentJobs));

        _persist?.Invoke(next);
    }

    private JobDocument BuildCompletedJobDocument(PrototypeResult? result)
    {
        JobDocument doc = ToJobDocument();
        if (doc.Parts.IsDefaultOrEmpty && result is not null && !result.Definitions.IsDefaultOrEmpty)
        {
            ImmutableArray<SavedPartEntry> derivedParts = result.Definitions
                .Where(d => !string.IsNullOrWhiteSpace(d.SourcePath))
                .Select(d => new SavedPartEntry(d.SourcePath!, Math.Max(0, d.Quantity)))
                .ToImmutableArray();
            if (!derivedParts.IsDefaultOrEmpty)
            {
                doc = doc with { Parts = derivedParts, AssemblyMultiplier = 1 };
            }
        }

        return doc;
    }

    /// <summary>Saved cut-angle display preference preserved across runs and restarts.</summary>
    public CutAngleDisplayMode CutAngleDisplay => _cutAngleDisplay;

    /// <summary>Saved material &amp; pricing specification preserved across runs and restarts.</summary>
    public MaterialSpec MaterialSpec => new(
        _materialKey,
        _materialDensityKgPerM3,
        _pricingMode,
        _materialUnitPrice,
        _currencySymbol);

    /// <summary>Updates remembered results-screen preferences and persists them to settings.</summary>
    public void UpdateResultsPreferences(CutAngleDisplayMode angleDisplay, MaterialSpec materialSpec)
    {
        ArgumentNullException.ThrowIfNull(materialSpec);

        _cutAngleDisplay = angleDisplay;
        _materialKey = string.IsNullOrWhiteSpace(materialSpec.MaterialKey)
            ? MaterialEstimator.DefaultMaterialKey
            : materialSpec.MaterialKey;
        _materialDensityKgPerM3 = double.IsFinite(materialSpec.DensityKgPerM3) && materialSpec.DensityKgPerM3 >= 0
            ? materialSpec.DensityKgPerM3
            : MaterialEstimator.DefaultDensityKgPerM3;
        _pricingMode = materialSpec.PricingMode;
        _materialUnitPrice = double.IsFinite(materialSpec.UnitPrice) && materialSpec.UnitPrice >= 0
            ? materialSpec.UnitPrice
            : 0;
        _currencySymbol = string.IsNullOrEmpty(materialSpec.CurrencySymbol)
            ? "$"
            : materialSpec.CurrencySymbol;
        OnPropertyChanged(nameof(DefaultMaterialKey));
        OnPropertyChanged(nameof(MaterialSpec));
        _persist?.Invoke(Snapshot());
    }

    /// <summary>Saved UI language preference (<c>"en"</c> or <c>"tr"</c>).</summary>
    public string Language => _language;

    /// <summary>Updates remembered UI language preference and persists it to settings.</summary>
    public void SetLanguage(string language)
    {
        string normalized = Loc.Normalize(language);
        if (SetProperty(ref _language, normalized, nameof(Language)))
        {
            _persist?.Invoke(Snapshot());
        }
    }

    /// <summary>The settings file view of the fields, carrying the history the session loaded.</summary>
    internal AppSettings CurrentSettingsSnapshot() => Snapshot();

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
        AssemblyMultiplier: _importedParts?.AssemblyMultiplier ?? 1,
        Objective: Objective,
        ProfileStockRacks: BuildProfileStockRacks(),
        CutAngleDisplay: _cutAngleDisplay,
        MaterialKey: _materialKey,
        MaterialDensityKgPerM3: _materialDensityKgPerM3,
        PricingMode: _pricingMode,
        MaterialUnitPrice: _materialUnitPrice,
        CurrencySymbol: _currencySymbol,
        Language: _language,
        AllowUnlistedProfileFallback: AllowUnlistedProfileFallback,
        HeadTrimMm: HeadTrimMm,
        ClampTailRecovery: AllowClampTailRecovery)
    {
        RecentJobs = _recentJobs,
    };

    /// <summary>Builds a portable <see cref="JobDocument"/> for saving to an <c>.argent</c> file.</summary>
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
        PreviewMesh: PreviewMesh,
        Objective: Objective,
        ProfileStockRacks: BuildProfileStockRacks(),
        MaterialKey: _materialKey,
        AllowUnlistedProfileFallback: AllowUnlistedProfileFallback,
        HeadTrimMm: HeadTrimMm,
        ClampTailRecovery: AllowClampTailRecovery);

    /// <summary>Loads a saved <see cref="JobDocument"/> into Setup, replacing current fields and parts.</summary>
    public void ApplyJobDocument(JobDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        _partsDirectory = document.PartsDirectory ?? string.Empty;
        _outputDirectory = document.OutputDirectory ?? string.Empty;
        _startGapMm = document.StartGapMm;
        _headTrimMm = document.HeadTrimMm;
        _interPartGapMm = document.InterPartGapMm;
        _rightClampDeadzoneMm = document.RightClampDeadzoneMm;
        _kerfMm = document.KerfMm;
        _remnantThresholdMm = document.RemnantThresholdMm;
        _strategy = document.Strategy;
        _objective = document.Objective;
        _allowCommonCuts = document.CommonCuts;
        _allowClampTailRecovery = document.ClampTailRecovery;
        _previewMesh = document.PreviewMesh;
        _allowUnlistedProfileFallback = document.AllowUnlistedProfileFallback;
        _materialKey = string.IsNullOrWhiteSpace(document.MaterialKey)
            ? MaterialEstimator.DefaultMaterialKey
            : document.MaterialKey.Trim();
        MaterialPreset docPreset = MaterialEstimator.FindPreset(_materialKey);
        if (!string.Equals(docPreset.Key, "custom", StringComparison.OrdinalIgnoreCase))
        {
            _materialDensityKgPerM3 = docPreset.DensityKgPerM3;
        }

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

        _profileRackRows.Clear();
        foreach (ProfileRackRowViewModel row in ProfileRowsFrom(document.ProfileStockRacks))
        {
            _profileRackRows.Add(row);
        }

        OnPropertyChanged(nameof(PartsDirectory));
        OnPropertyChanged(nameof(OutputDirectory));
        OnPropertyChanged(nameof(HasImportedParts));
        OnPropertyChanged(nameof(AssemblyMultiplier));
        OnPropertyChanged(nameof(PartsSummary));
        OnPropertyChanged(nameof(StockLengthMm));
        OnPropertyChanged(nameof(StartGapMm));
        OnPropertyChanged(nameof(HeadTrimMm));
        OnPropertyChanged(nameof(InterPartGapMm));
        OnPropertyChanged(nameof(RightClampDeadzoneMm));
        OnPropertyChanged(nameof(KerfMm));
        OnPropertyChanged(nameof(RemnantThresholdMm));
        OnPropertyChanged(nameof(Strategy));
        OnPropertyChanged(nameof(StrategyDescription));
        OnPropertyChanged(nameof(Objective));
        OnPropertyChanged(nameof(AllowCommonCuts));
        OnPropertyChanged(nameof(AllowClampTailRecovery));
        OnPropertyChanged(nameof(HasClampTailHint));
        OnPropertyChanged(nameof(ClampTailHint));
        OnPropertyChanged(nameof(PreviewMesh));
        OnPropertyChanged(nameof(DefaultMaterialKey));
        OnPropertyChanged(nameof(MaterialSpec));
        OnPropertyChanged(nameof(AllowUnlistedProfileFallback));
        OnPropertyChanged(nameof(HasProfileRackRows));
        RaiseRunStateChanged();

        if (!_suppressJobDocumentApplied)
        {
            JobDocumentApplied?.Invoke(this, EventArgs.Empty);
        }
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

        string? cachedWorkerPath = TryResolveWorkerForCache();

        foreach (SavedPartEntry entry in savedParts)
        {
            if (string.IsNullOrWhiteSpace(entry.FilePath))
            {
                continue;
            }

            string stem = Path.GetFileNameWithoutExtension(entry.FilePath);
            int qty = Math.Clamp(entry.Quantity, 0, PartImportRowViewModel.MaxQuantity);
            string profileLabel = string.Empty;
            double? lengthMm = null;
            if (cachedWorkerPath is not null
                && RecognitionCache.TryGet(cachedWorkerPath, entry.FilePath, out Argent.Geometry.Mapping.RecognitionOutcome? cached)
                && cached.Definition is { } def)
            {
                profileLabel = PrototypeRunner.CrossSectionLabel(def.Profile.Measured.Shape, def.Profile.Measured.Dimensions);
                lengthMm = def.LengthMm;
            }

            snapshots.Add(new PartImportRowSnapshot(
                entry.FilePath,
                stem,
                PartRowStatus.Ready,
                profileLabel,
                lengthMm,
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

    private static string? TryResolveWorkerForCache()
    {
        try
        {
            return WorkerPathResolver.Resolve(null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The exact run configuration the fields describe.</summary>
    public PrototypeOptions BuildOptions() => new(
        PartsDirectory: PartsDirectory,
        StockLengthMm: StockLengthMm,
        StartGapMm: StartGapMm,
        InterPartGapMm: InterPartGapMm,
        RightClampDeadzoneMm: RightClampDeadzoneMm,
        Strategy: Strategy,
        Format: InferDirectoryFormat(PartsDirectory, _importedParts),
        WorkerPath: string.Empty,
        Timeout: TimeSpan.FromMinutes(15),
        OutputDirectory: OutputDirectory,
        AllowCommonCuts: AllowCommonCuts,
        KerfMm: KerfMm,
        StockBatches: RackBatches(),
        RemnantThresholdMm: RemnantThresholdMm,
        Quantities: _importedParts is not null ? _importedParts.Quantities : default,
        PartFiles: _importedParts is not null ? _importedParts.PartFiles : default,
        Objective: Objective,
        ProfileStockRacks: BuildProfileStockRacks(),
        DefaultMaterialKey: DefaultMaterialKey,
        AllowUnlistedProfileFallback: AllowUnlistedProfileFallback,
        HeadTrimMm: HeadTrimMm,
        AllowClampTailRecovery: AllowClampTailRecovery);

    private bool TryPopulateImportedPartsFromDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return false;
        }

        try
        {
            ImmutableArray<string> stepExt = PartDirectory.ExtensionsFor("STEP");
            ImmutableArray<string> igesExt = PartDirectory.ExtensionsFor("IGES");

            List<string> files = Directory
                .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Where(path =>
                {
                    string ext = Path.GetExtension(path);
                    return stepExt.Contains(ext, StringComparer.OrdinalIgnoreCase)
                        || igesExt.Contains(ext, StringComparer.OrdinalIgnoreCase);
                })
                .Select(Path.GetFullPath)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();

            if (files.Count == 0)
            {
                return false;
            }

            bool hasDuplicateStem = files
                .GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
                .Any(group => group.Count() > 1);
            if (hasDuplicateStem)
            {
                return false;
            }

            ImmutableArray<SavedPartEntry> entries = files
                .Select(path => new SavedPartEntry(path, 1))
                .ToImmutableArray();
            _importedParts = RestoreImportedParts(entries, assemblyMultiplier: 1);
            return _importedParts is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static string InferDirectoryFormat(string partsDirectory, ImportPartsResult? importedParts)
    {
        ImmutableArray<string> stepExt = PartDirectory.ExtensionsFor("STEP");
        ImmutableArray<string> igesExt = PartDirectory.ExtensionsFor("IGES");

        if (importedParts is not null)
        {
            if (!importedParts.PartFiles.IsDefaultOrEmpty)
            {
                bool anyImportedStep = false;
                bool anyImportedIges = false;
                foreach (string path in importedParts.PartFiles)
                {
                    string ext = Path.GetExtension(path);
                    if (stepExt.Contains(ext, StringComparer.OrdinalIgnoreCase))
                    {
                        anyImportedStep = true;
                        break;
                    }

                    if (igesExt.Contains(ext, StringComparer.OrdinalIgnoreCase))
                    {
                        anyImportedIges = true;
                    }
                }

                if (!anyImportedStep && anyImportedIges)
                {
                    return "IGES";
                }
            }

            return "STEP";
        }

        if (string.IsNullOrWhiteSpace(partsDirectory) || !Directory.Exists(partsDirectory))
        {
            return "STEP";
        }

        try
        {
            bool anyStep = false;
            bool anyIges = false;
            foreach (string path in Directory.EnumerateFiles(partsDirectory, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(path);
                if (stepExt.Contains(ext, StringComparer.OrdinalIgnoreCase))
                {
                    anyStep = true;
                    break;
                }

                if (igesExt.Contains(ext, StringComparer.OrdinalIgnoreCase))
                {
                    anyIges = true;
                }
            }

            return !anyStep && anyIges ? "IGES" : "STEP";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "STEP";
        }
    }

    /// <summary>
    /// The rack to hand the runner, or <c>default</c> for the legacy single unlimited length (or
    /// when fallback bars are disabled and all stock comes from categorized profile racks).
    /// </summary>
    private ImmutableArray<StockBatch> RackBatches() =>
        !_allowUnlistedProfileFallback || IsLegacySingleLength
            ? default
            : _stockRows.Select(row => row.ToBatch()).ToImmutableArray();

    private ImmutableArray<ProfileStockRack> BuildProfileStockRacks()
    {
        if (_profileRackRows.Count == 0)
        {
            return default;
        }

        return _profileRackRows
            .Where(row => !string.IsNullOrWhiteSpace(row.ProfileLabel))
            .GroupBy(
                row => ProfileStockRack.CanonicalGroupKey(row.Category, row.ProfileLabel),
                StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                ProfileRackRowViewModel first = group.First();
                return new ProfileStockRack(
                    first.ProfileLabel.Trim(),
                    group.Select(row => row.ToBatch()).ToImmutableArray(),
                    MaterialKey: first.MaterialKey,
                    Category: first.Category);
            })
            .ToImmutableArray();
    }

    private string? Validate()
    {
        if (_allowUnlistedProfileFallback && (!double.IsFinite(StockLengthMm) || StockLengthMm <= 0))
        {
            return "Stock length must be a finite number greater than 0.";
        }

        if (!double.IsFinite(StartGapMm) || StartGapMm < 0)
        {
            return "Start gap must be a finite number of at least 0 mm.";
        }

        if (!double.IsFinite(HeadTrimMm) || HeadTrimMm < 0)
        {
            return "Head trim must be a finite number of at least 0 mm.";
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

        if (_allowUnlistedProfileFallback && EffectiveStartMm + RightClampDeadzoneMm >= StockLengthMm)
        {
            return HeadTrimMm > 0
                ? "Start gap + head trim (+ kerf) + right clamp must leave a positive usable span."
                : "Start gap + right clamp must leave a positive usable span.";
        }

        if (!StrategyCatalog.All.Any(option => string.Equals(option.Key, Strategy, StringComparison.OrdinalIgnoreCase)))
        {
            string allowed = string.Join(", ", StrategyCatalog.All.Select(option => option.Key));
            return $"Strategy must be one of: {allowed}.";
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
        if (!_allowUnlistedProfileFallback && _profileRackRows.Count == 0)
        {
            return "Add at least one stock profile to the rack, or enable fallback bars for unlisted profiles.";
        }

        if (_allowUnlistedProfileFallback)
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

                if (EffectiveStartMm + RightClampDeadzoneMm >= row.LengthMm)
                {
                    return HeadTrimMm > 0
                        ? string.Create(
                            CultureInfo.InvariantCulture,
                            $"Start gap + head trim (+ kerf) + right clamp leaves no usable span on row {number} ({row.LengthMm:0.###} mm bar).")
                        : string.Create(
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
        }

        for (int i = 0; i < _profileRackRows.Count; i++)
        {
            ProfileRackRowViewModel row = _profileRackRows[i];
            int number = i + 1;

            if (string.IsNullOrWhiteSpace(row.ProfileLabel))
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"Stock profile (row {number}) must specify profile dimensions.");
            }

            if (!double.IsFinite(row.LengthMm) || row.LengthMm <= 0)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"Stock length (row {number}) must be a finite number greater than 0.");
            }

            if (EffectiveStartMm + RightClampDeadzoneMm >= row.LengthMm)
            {
                return HeadTrimMm > 0
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"Start gap + head trim (+ kerf) + right clamp leaves no usable span on stock row {number} ({row.LengthMm:0.###} mm bar).")
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"Start gap + right clamp leaves no usable span on stock row {number} ({row.LengthMm:0.###} mm bar).");
            }

            if (!row.IsUnlimited && row.Count < 1)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"Stock count (row {number}) must be at least 1 bar, or mark the row unlimited.");
            }
        }

        foreach (IGrouping<string, ProfileRackRowViewModel> profileGroup in _profileRackRows
                     .GroupBy(
                         row => ProfileStockRack.CanonicalGroupKey(row.Category, row.ProfileLabel),
                         StringComparer.OrdinalIgnoreCase))
        {
            string[] distinctMaterials = profileGroup
                .Select(row => string.IsNullOrWhiteSpace(row.MaterialKey) ? MaterialEstimator.DefaultMaterialKey : row.MaterialKey.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (distinctMaterials.Length > 1)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"Stock profile '{profileGroup.Key}' assigns conflicting materials ({string.Join(", ", distinctMaterials)}); use one material per profile.");
            }

            foreach (IGrouping<double, ProfileRackRowViewModel> duplicate in profileGroup.GroupBy(row => row.LengthMm))
            {
                if (duplicate.Count() > 1)
                {
                    return string.Create(
                        CultureInfo.InvariantCulture,
                        $"Stock profile '{profileGroup.Key}' lists {duplicate.Key:0.###} mm twice; combine them into one row.");
                }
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
        RunAndExportCommand.RaiseCanExecuteChanged();
        SaveJobCommand.RaiseCanExecuteChanged();
        OpenJobCommand.RaiseCanExecuteChanged();
        PopulateProfileRackFromImportedCommand.RaiseCanExecuteChanged();
    }
}
