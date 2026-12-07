using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Argent.Application;
using Argent.Desktop.Localization;
using Argent.Desktop.Models;
using Argent.Desktop.Mvvm;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.ViewModels;

/// <summary>
/// View model for the modal Import Parts dialog. Owns the part list, non-blocking recognition,
/// per-row cached single-part 3D preview, skip-vs-remove behaviour, and hand-off to
/// <see cref="PartDirectory.Select"/> on OK.
/// </summary>
public sealed class ImportPartsViewModel : ObservableObject, IDisposable
{
    public const string AllProfilesFilter = "All profiles";

    private static readonly string[] CadExtensions = { ".step", ".stp", ".iges", ".igs" };

    private readonly Func<IReadOnlyList<string>?> _pickFiles;
    private readonly Func<string?>? _pickFolder;
    private readonly Func<IReadOnlyDictionary<string, int>?>? _importBomQuantities;
    private readonly Func<CancellationToken, Task<AssemblySplitResponse?>>? _splitAssembly;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<PartRecognitionInfo>>> _recognizeParts;
    private readonly Func<string, CancellationToken, Task<PartPreviewOutcome>> _loadPreview;
    private readonly SynchronizationContext? _uiContext;
    private readonly CancellationTokenSource _cts = new();

    private PartImportRowViewModel? _selectedRow;
    private PreviewSceneView? _previewScene;
    private string _previewStatusMessage = DefaultPreviewPrompt();
    private bool _isDefaultPreviewPrompt = true;
    private string _previewStats = string.Empty;
    private bool _isLoadingPreview;
    private int _previewGeneration;
    private Task _pendingPreviewTask = Task.CompletedTask;
    private string _searchText = string.Empty;
    private string _selectedProfileFilter = AllProfilesFilter;
    private int _assemblyMultiplier = 1;
    private string _bomStatusMessage = string.Empty;
    private bool _isSplittingAssembly;
    private bool _disposed;

    public ImportPartsViewModel(
        Func<IReadOnlyList<string>?> pickFiles,
        Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<PartRecognitionInfo>>> recognizeParts,
        Func<string, CancellationToken, Task<PartPreviewOutcome>> loadPreview,
        SynchronizationContext? uiContext = null,
        IReadOnlyList<PartImportRowSnapshot>? initialRows = null,
        Func<string?>? pickFolder = null,
        Func<IReadOnlyDictionary<string, int>?>? importBomQuantities = null,
        Func<CancellationToken, Task<AssemblySplitResponse?>>? splitAssembly = null,
        int initialAssemblyMultiplier = 1)
    {
        _pickFiles = pickFiles ?? throw new ArgumentNullException(nameof(pickFiles));
        _recognizeParts = recognizeParts ?? throw new ArgumentNullException(nameof(recognizeParts));
        _loadPreview = loadPreview ?? throw new ArgumentNullException(nameof(loadPreview));
        _uiContext = uiContext;
        _pickFolder = pickFolder;
        _importBomQuantities = importBomQuantities;
        _splitAssembly = splitAssembly;
        _assemblyMultiplier = Math.Max(1, initialAssemblyMultiplier);

        Rows = new ObservableCollection<PartImportRowViewModel>();
        FilteredRows = new ObservableCollection<PartImportRowViewModel>();
        ProfileFilters = new ObservableCollection<string> { AllProfilesFilter };

        if (initialRows is not null)
        {
            foreach (PartImportRowSnapshot snapshot in initialRows)
            {
                PartImportRowViewModel row = PartImportRowViewModel.FromSnapshot(snapshot);
                row.Changed += OnRowChanged;
                Rows.Add(row);
            }
        }

        AddFilesCommand = new AsyncRelayCommand(AddFilesAsync);
        AddFolderCommand = new AsyncRelayCommand(AddFolderAsync, () => _pickFolder is not null);
        ImportBomCommand = new RelayCommand(ImportBom, () => _importBomQuantities is not null);
        SplitAssemblyCommand = new AsyncRelayCommand(SplitAssemblyAsync, () => CanSplitAssembly);
        RemoveRowCommand = new RelayCommand(RemoveRow, parameter => ResolveRow(parameter) is not null);
        ConfirmCommand = new RelayCommand(Confirm, () => CanConfirm);
        CancelCommand = new RelayCommand(Cancel);
        ResetPreviewCommand = new RelayCommand(() => ResetPreviewRequested?.Invoke(this, EventArgs.Empty), () => HasPreviewScene);

        RefreshProfileFilters();
        RebuildFilteredRows();

        if (Rows.Count > 0)
        {
            SelectedRow = Rows[0];
        }

        RefreshSummaryState();
        PropertyChangedEventManager.AddHandler(Loc.Current, OnLanguageChanged, nameof(Loc.Language));
    }

    private static string DefaultPreviewPrompt() => Loc.Current.Language == Loc.Turkish
        ? "Parça eklemek için + butonuna tıklayın veya STEP/IGES dosyalarını sürükleyin, ardından 3B önizleme için birini seçin."
        : "Click + or drop STEP/IGES files to add parts, then select one to preview in 3D.";

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isDefaultPreviewPrompt)
        {
            _previewStatusMessage = DefaultPreviewPrompt();
            OnPropertyChanged(nameof(PreviewStatusMessage));
        }

        OnPropertyChanged(nameof(SelectedPartTitle));
        OnPropertyChanged(nameof(ConfirmHint));
    }

    /// <summary>Raised with <c>true</c> on OK and <c>false</c> on Cancel so the modal window can close.</summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>Raised when the operator asks to reset the 3D viewport camera.</summary>
    public event EventHandler? ResetPreviewRequested;

    public ObservableCollection<PartImportRowViewModel> Rows { get; }

    public ObservableCollection<PartImportRowViewModel> FilteredRows { get; }

    public ObservableCollection<string> ProfileFilters { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _searchText, normalized))
            {
                RebuildFilteredRows();
            }
        }
    }

    public string SelectedProfileFilter
    {
        get => _selectedProfileFilter;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? AllProfilesFilter : value;
            if (SetProperty(ref _selectedProfileFilter, normalized))
            {
                RebuildFilteredRows();
            }
        }
    }

    public int AssemblyMultiplier
    {
        get => _assemblyMultiplier;
        set
        {
            int clamped = Math.Max(1, value);
            if (SetProperty(ref _assemblyMultiplier, clamped))
            {
                OnPropertyChanged(nameof(TotalActivePieces));
                OnPropertyChanged(nameof(ConfirmHint));
            }
        }
    }

    public string BomStatusMessage
    {
        get => _bomStatusMessage;
        private set
        {
            if (SetProperty(ref _bomStatusMessage, value))
            {
                OnPropertyChanged(nameof(HasBomStatus));
            }
        }
    }

    public bool HasBomStatus => !string.IsNullOrEmpty(_bomStatusMessage);

    public bool IsSplittingAssembly
    {
        get => _isSplittingAssembly;
        private set
        {
            if (SetProperty(ref _isSplittingAssembly, value))
            {
                OnPropertyChanged(nameof(CanSplitAssembly));
                SplitAssemblyCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanSplitAssembly => _splitAssembly is not null && !IsSplittingAssembly;

    public PartImportRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                OnPropertyChanged(nameof(SelectedPartTitle));
                RemoveRowCommand.RaiseCanExecuteChanged();
                StartPreviewForSelectedRow();
            }
        }
    }

    public string SelectedPartTitle => _selectedRow is null
        ? (Loc.Current.Language == Loc.Turkish ? "3B parça önizleme" : "3D part preview")
        : _selectedRow.Stem;

    public PreviewSceneView? PreviewScene
    {
        get => _previewScene;
        private set
        {
            if (SetProperty(ref _previewScene, value))
            {
                OnPropertyChanged(nameof(HasPreviewScene));
                OnPropertyChanged(nameof(HasPreviewStatus));
                ResetPreviewCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasPreviewScene => _previewScene is not null;

    public string PreviewStatusMessage
    {
        get => _previewStatusMessage;
        private set
        {
            _isDefaultPreviewPrompt = false;
            if (SetProperty(ref _previewStatusMessage, value))
            {
                OnPropertyChanged(nameof(HasPreviewStatus));
            }
        }
    }

    public bool HasPreviewStatus => !HasPreviewScene && !string.IsNullOrEmpty(_previewStatusMessage);

    public string PreviewStats
    {
        get => _previewStats;
        private set => SetProperty(ref _previewStats, value);
    }

    public bool IsLoadingPreview
    {
        get => _isLoadingPreview;
        private set => SetProperty(ref _isLoadingPreview, value);
    }

    /// <summary>Confirmed selection set only on OK; null on Cancel or window close.</summary>
    public ImportPartsResult? Result { get; private set; }

    public bool IsMeasuring => Rows.Any(row => row.IsMeasuring);

    public int ActivePartCount => Rows.Count(row => row.IsActive);

    public int TotalActivePieces => Rows.Where(row => row.IsActive).Sum(row => row.Quantity) * AssemblyMultiplier;

    public bool CanConfirm => !IsMeasuring && ActivePartCount > 0;

    public string ConfirmHint
    {
        get
        {
            bool tr = Loc.Current.Language == Loc.Turkish;
            if (Rows.Count == 0)
            {
                return tr
                    ? "Parça eklemek için +, Klasör Ekle… tıklayın veya STEP/IGES dosyalarını sürükleyin."
                    : "Click +, Add folder…, or drop STEP/IGES files to add parts.";
            }

            if (IsMeasuring)
            {
                return tr ? "Seçilen parçalar ölçülüyor…" : "Measuring selected parts…";
            }

            if (Rows.All(row => row.IsFailed))
            {
                return tr
                    ? "Yerleştirilecek geçerli parça yok — başarısız parçaları düzeltin veya kaldırın."
                    : "No valid parts to nest — fix or remove failed parts.";
            }

            if (ActivePartCount == 0)
            {
                return tr
                    ? "Tüm parçalar atlandı (adet 0) — en az bir parçanın adedini 0'dan büyük yapın."
                    : "Every part is skipped (quantity 0) — set at least one quantity above 0.";
            }

            int skipped = Rows.Count(row => row.IsSkipped);
            int failed = Rows.Count(row => row.IsFailed);
            string multiplierSuffix = AssemblyMultiplier > 1
                ? string.Create(CultureInfo.InvariantCulture, $" (×{AssemblyMultiplier})")
                : string.Empty;
            string baseSummary = tr
                ? string.Create(CultureInfo.InvariantCulture, $"{ActivePartCount} parça · {TotalActivePieces} adet{multiplierSuffix}")
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{ActivePartCount} {(ActivePartCount == 1 ? "part" : "parts")} · {TotalActivePieces} {(TotalActivePieces == 1 ? "piece" : "pieces")}{multiplierSuffix}");
            if (skipped > 0 && failed > 0)
            {
                return tr
                    ? string.Create(CultureInfo.InvariantCulture, $"{baseSummary} · {skipped} atlandı · {failed} başarısız")
                    : string.Create(CultureInfo.InvariantCulture, $"{baseSummary} · {skipped} skipped · {failed} failed");
            }

            if (skipped > 0)
            {
                return tr
                    ? string.Create(CultureInfo.InvariantCulture, $"{baseSummary} · {skipped} atlandı")
                    : string.Create(CultureInfo.InvariantCulture, $"{baseSummary} · {skipped} skipped");
            }

            if (failed > 0)
            {
                return tr
                    ? string.Create(CultureInfo.InvariantCulture, $"{baseSummary} · {failed} başarısız")
                    : string.Create(CultureInfo.InvariantCulture, $"{baseSummary} · {failed} failed");
            }

            return baseSummary;
        }
    }

    public AsyncRelayCommand AddFilesCommand { get; }

    public AsyncRelayCommand AddFolderCommand { get; }

    public RelayCommand ImportBomCommand { get; }

    public AsyncRelayCommand SplitAssemblyCommand { get; }

    public RelayCommand RemoveRowCommand { get; }

    public RelayCommand ConfirmCommand { get; }

    public RelayCommand CancelCommand { get; }

    public RelayCommand ResetPreviewCommand { get; }

    /// <summary>Allows unit tests to await any in-flight preview load deterministically.</summary>
    public Task WaitForPendingPreviewAsync() => _pendingPreviewTask;

    /// <summary>
    /// Adds individual CAD files and/or recursively expands directories for STEP/IGES files.
    /// Used by drag-and-drop and the Add folder… button.
    /// </summary>
    public Task AddPathsAsync(IReadOnlyList<string> paths)
    {
        if (_disposed || paths is null || paths.Count == 0)
        {
            return Task.CompletedTask;
        }

        IReadOnlyList<string> expanded = ExpandCadPaths(paths);
        if (expanded.Count == 0)
        {
            return Task.CompletedTask;
        }

        return AddExpandedPathsAsync(expanded);
    }

    private Task AddFilesAsync()
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        IReadOnlyList<string>? picked = _pickFiles();
        if (picked is null || picked.Count == 0)
        {
            return Task.CompletedTask;
        }

        return AddExpandedPathsAsync(picked);
    }

    private Task AddFolderAsync()
    {
        if (_disposed || _pickFolder is null)
        {
            return Task.CompletedTask;
        }

        string? folder = _pickFolder();
        if (string.IsNullOrWhiteSpace(folder))
        {
            return Task.CompletedTask;
        }

        return AddPathsAsync(new[] { folder });
    }

    private async Task SplitAssemblyAsync()
    {
        if (_disposed || _splitAssembly is null)
        {
            return;
        }

        IsSplittingAssembly = true;
        AssemblySplitResponse? response = null;
        string? splitError = null;

        try
        {
            response = await _splitAssembly(_cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                await RunOnUiAsync(() => IsSplittingAssembly = false).ConfigureAwait(false);
            }

            return;
        }
        catch (Exception ex)
        {
            splitError = $"{ex.GetType().Name}: {ex.Message}";
        }

        if (_disposed)
        {
            return;
        }

        if (splitError is not null)
        {
            await RunOnUiAsync(() =>
            {
                IsSplittingAssembly = false;
                BomStatusMessage = $"Assembly split failed: {splitError}";
            }).ConfigureAwait(false);
            return;
        }

        if (response is null)
        {
            await RunOnUiAsync(() => IsSplittingAssembly = false).ConfigureAwait(false);
            return;
        }

        if (!response.Succeeded)
        {
            string reason = string.IsNullOrWhiteSpace(response.FailureReason)
                ? "Assembly split failed without a reason."
                : response.FailureReason;
            await RunOnUiAsync(() =>
            {
                IsSplittingAssembly = false;
                BomStatusMessage = $"Assembly split failed: {reason}";
            }).ConfigureAwait(false);
            return;
        }

        SplitPartDto[] parts = response.Parts ?? Array.Empty<SplitPartDto>();
        var paths = new List<string>(parts.Length);
        var initialQuantities = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (SplitPartDto part in parts)
        {
            if (part is null || string.IsNullOrWhiteSpace(part.OutputPath))
            {
                continue;
            }

            paths.Add(part.OutputPath);
            initialQuantities[Path.GetFullPath(part.OutputPath)] = part.Quantity;
        }

        try
        {
            await RunOnUiAsync(() =>
            {
                BomStatusMessage = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Split assembly: {response.TotalSolids} {(response.TotalSolids == 1 ? "solid" : "solids")} → {parts.Length} unique {(parts.Length == 1 ? "part" : "parts")}");
            }).ConfigureAwait(false);

            if (paths.Count > 0)
            {
                await AddExpandedPathsAsync(paths, initialQuantities).ConfigureAwait(false);
            }
        }
        finally
        {
            if (!_disposed)
            {
                await RunOnUiAsync(() => IsSplittingAssembly = false).ConfigureAwait(false);
            }
        }
    }

    private async Task AddExpandedPathsAsync(
        IReadOnlyList<string> paths,
        IReadOnlyDictionary<string, int>? initialQuantities = null)
    {
        var newlyAdded = new List<PartImportRowViewModel>();

        await RunOnUiAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            PartImportRowViewModel? firstTouched = null;

            foreach (string rawPath in paths)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    continue;
                }

                string fullPath = Path.GetFullPath(rawPath);

                // Re-picking the exact same file is idempotent: focus the existing row.
                PartImportRowViewModel? existingSamePath = Rows.FirstOrDefault(
                    r => string.Equals(r.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
                if (existingSamePath is not null)
                {
                    if (initialQuantities is not null
                        && !existingSamePath.IsFailed
                        && initialQuantities.TryGetValue(fullPath, out int existingQty))
                    {
                        existingSamePath.SetQuantity(existingQty);
                    }

                    firstTouched ??= existingSamePath;
                    continue;
                }

                string stem = Path.GetFileNameWithoutExtension(fullPath);
                var row = new PartImportRowViewModel(fullPath, stem);

                // Different path with the same stem collides with PartDirectory.Select's stem key:
                // keep it visible with a named failure reason rather than silently dropping it.
                bool stemCollision = Rows.Any(
                    r => !r.IsFailed && string.Equals(r.Stem, stem, StringComparison.OrdinalIgnoreCase));
                if (stemCollision)
                {
                    row.MarkFailed($"Duplicate part name '{stem}' — another file with this name is already in the list.");
                    row.Changed += OnRowChanged;
                    Rows.Add(row);
                    firstTouched ??= row;
                    continue;
                }

                if (initialQuantities is not null && initialQuantities.TryGetValue(fullPath, out int initialQty))
                {
                    row.SetQuantity(initialQty);
                }

                row.Changed += OnRowChanged;
                Rows.Add(row);
                newlyAdded.Add(row);
                firstTouched ??= row;
            }

            RefreshProfileFilters();
            RebuildFilteredRows();

            if (SelectedRow is null && firstTouched is not null)
            {
                SelectedRow = firstTouched;
            }

            RefreshSummaryState();
        }).ConfigureAwait(false);

        if (_disposed || newlyAdded.Count == 0)
        {
            return;
        }

        string[] pathsToRecognize = newlyAdded.Select(r => r.FilePath).ToArray();
        IReadOnlyList<PartRecognitionInfo>? results = null;
        string? batchError = null;

        try
        {
            results = await _recognizeParts(pathsToRecognize, _cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            batchError = $"{ex.GetType().Name}: {ex.Message}";
        }

        await RunOnUiAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            for (int i = 0; i < newlyAdded.Count; i++)
            {
                PartImportRowViewModel row = newlyAdded[i];
                if (batchError is not null)
                {
                    row.MarkFailed(batchError);
                }
                else if (results is not null && i < results.Count)
                {
                    row.ApplyRecognition(results[i]);
                }
                else
                {
                    row.MarkFailed("Recognition returned no result for this part.");
                }
            }

            RefreshProfileFilters();
            RebuildFilteredRows();
            RefreshSummaryState();
        }).ConfigureAwait(false);
    }

    private void ImportBom()
    {
        if (_importBomQuantities is null)
        {
            return;
        }

        IReadOnlyDictionary<string, int>? bom = _importBomQuantities();
        if (bom is null)
        {
            return;
        }

        var lookup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, int> entry in bom)
        {
            if (!string.IsNullOrWhiteSpace(entry.Key))
            {
                lookup[entry.Key.Trim()] = entry.Value;
            }
        }

        List<PartImportRowViewModel> readyRows = Rows.Where(row => row.IsReady).ToList();
        int applied = 0;
        foreach (PartImportRowViewModel row in readyRows)
        {
            if (lookup.TryGetValue(row.Stem, out int qty))
            {
                row.SetQuantity(qty);
                applied++;
            }
        }

        BomStatusMessage = string.Create(
            CultureInfo.InvariantCulture,
            $"Applied BOM to {applied} of {readyRows.Count} {(readyRows.Count == 1 ? "part" : "parts")}");
        RefreshSummaryState();
    }

    private void RemoveRow(object? parameter)
    {
        PartImportRowViewModel? target = ResolveRow(parameter);
        if (target is null)
        {
            return;
        }

        int index = Rows.IndexOf(target);
        if (index < 0)
        {
            return;
        }

        int filteredIndex = FilteredRows.IndexOf(target);
        bool wasSelected = ReferenceEquals(SelectedRow, target);
        target.Changed -= OnRowChanged;
        Rows.RemoveAt(index);

        RefreshProfileFilters();
        RebuildFilteredRows();

        if (wasSelected)
        {
            if (FilteredRows.Count == 0)
            {
                // Never jump selection to a row hidden by the active filter/search.
                SelectedRow = null;
            }
            else
            {
                int anchor = filteredIndex >= 0 ? filteredIndex : index;
                int nextIndex = Math.Min(anchor, FilteredRows.Count - 1);
                SelectedRow = FilteredRows[nextIndex];
            }
        }

        RefreshSummaryState();
    }

    private void Confirm()
    {
        // Commit any open inline quantity editor before building the hand-off.
        foreach (PartImportRowViewModel row in Rows)
        {
            if (row.IsEditingQuantity)
            {
                row.CommitEditQuantity();
            }
        }

        if (!CanConfirm)
        {
            return;
        }

        // Exclude failed rows (they cannot be nested), then hand every ready row (including
        // quantity 0 skipped rows) straight to PartDirectory.Select so the 0-means-skip contract
        // lives in one place rather than being reimplemented here.
        List<PartImportRowViewModel> readyRows = Rows.Where(row => row.IsReady).ToList();
        List<string> readyPaths = readyRows.Select(row => row.FilePath).ToList();
        ImmutableArray<PartQuantity> readyQuantities = readyRows
            .Select(row => new PartQuantity(row.Stem, row.Quantity * AssemblyMultiplier))
            .ToImmutableArray();

        IReadOnlyList<SelectedPart> selected = PartDirectory.Select(readyPaths, readyQuantities);
        ImmutableArray<PartImportRowSnapshot> snapshot = Rows
            .Select(row => row.ToSnapshot())
            .ToImmutableArray();

        Result = new ImportPartsResult(selected, snapshot, AssemblyMultiplier);
        CloseRequested?.Invoke(this, true);
    }

    private void Cancel()
    {
        Result = null;
        CloseRequested?.Invoke(this, false);
    }

    private void StartPreviewForSelectedRow()
    {
        int generation = ++_previewGeneration;
        PartImportRowViewModel? row = _selectedRow;

        if (row is null)
        {
            IsLoadingPreview = false;
            PreviewScene = null;
            PreviewStats = string.Empty;
            PreviewStatusMessage = Rows.Count == 0
                ? "Click + to add STEP or IGES parts, then select one to preview in 3D."
                : "Select a part to preview it in 3D.";
            _pendingPreviewTask = Task.CompletedTask;
            return;
        }

        if (row.CachedPreview is { } cached)
        {
            ApplyPreviewOutcome(cached);
            _pendingPreviewTask = Task.CompletedTask;
            return;
        }

        IsLoadingPreview = true;
        PreviewScene = null;
        PreviewStats = string.Empty;
        PreviewStatusMessage = $"Loading 3D preview for {row.Stem}…";
        _pendingPreviewTask = LoadPreviewAsync(row, generation);
    }

    private async Task LoadPreviewAsync(PartImportRowViewModel row, int generation)
    {
        PartPreviewOutcome outcome;
        try
        {
            outcome = await _loadPreview(row.FilePath, _cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            outcome = PartPreviewOutcome.Unavailable($"3D preview failed: {ex.GetType().Name}: {ex.Message}");
        }

        await RunOnUiAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            row.CachedPreview = outcome;
            if (generation != _previewGeneration || !ReferenceEquals(_selectedRow, row))
            {
                return;
            }

            ApplyPreviewOutcome(outcome);
        }).ConfigureAwait(false);
    }

    private void ApplyPreviewOutcome(PartPreviewOutcome outcome)
    {
        IsLoadingPreview = false;
        if (outcome.IsAvailable && outcome.File is { Stocks.Length: > 0 } file)
        {
            PreviewSceneView scene = PreviewSceneBuilder.BuildPart(file);
            PreviewScene = scene;
            PreviewStatusMessage = string.Empty;
            PreviewStats = string.Create(
                CultureInfo.InvariantCulture,
                $"{scene.LengthMm:0.#} mm · {scene.TotalTriangles} triangles");
            return;
        }

        PreviewScene = null;
        PreviewStats = string.Empty;
        PreviewStatusMessage = string.IsNullOrWhiteSpace(outcome.Reason)
            ? "3D preview unavailable for this part."
            : outcome.Reason;
    }

    private PartImportRowViewModel? ResolveRow(object? parameter) =>
        parameter as PartImportRowViewModel ?? _selectedRow;

    private void OnRowChanged(object? sender, EventArgs e)
    {
        RefreshProfileFilters();
        RebuildFilteredRows();
        RefreshSummaryState();
    }

    private void RefreshProfileFilters()
    {
        var desired = new List<string> { AllProfilesFilter };
        desired.AddRange(
            Rows.Where(row => row.IsReady && !string.IsNullOrWhiteSpace(row.ProfileLabel))
                .Select(row => row.ProfileLabel)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(label => label, StringComparer.OrdinalIgnoreCase));

        if (!ProfileFilters.SequenceEqual(desired, StringComparer.Ordinal))
        {
            string previous = _selectedProfileFilter;
            ProfileFilters.Clear();
            foreach (string item in desired)
            {
                ProfileFilters.Add(item);
            }

            if (!ProfileFilters.Contains(previous, StringComparer.OrdinalIgnoreCase))
            {
                _selectedProfileFilter = AllProfilesFilter;
                OnPropertyChanged(nameof(SelectedProfileFilter));
            }
        }
    }

    private void RebuildFilteredRows()
    {
        string query = _searchText.Trim();
        bool filterBySearch = query.Length > 0;
        bool filterByProfile = !string.Equals(_selectedProfileFilter, AllProfilesFilter, StringComparison.Ordinal);

        var matching = new List<PartImportRowViewModel>(Rows.Count);
        foreach (PartImportRowViewModel row in Rows)
        {
            if (filterByProfile &&
                !string.Equals(row.ProfileLabel, _selectedProfileFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (filterBySearch &&
                row.Stem.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                row.FileName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                row.ProfileLabel.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                row.Subtitle.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            matching.Add(row);
        }

        if (FilteredRows.SequenceEqual(matching))
        {
            return;
        }

        FilteredRows.Clear();
        foreach (PartImportRowViewModel row in matching)
        {
            FilteredRows.Add(row);
        }
    }

    private static IReadOnlyList<string> ExpandCadPaths(IReadOnlyList<string> paths)
    {
        var expanded = new List<string>();
        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
        };

        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            if (Directory.Exists(rawPath))
            {
                IEnumerable<string> files = Directory.EnumerateFiles(rawPath, "*", enumOptions)
                    .Where(IsCadFilePath)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);
                expanded.AddRange(files);
            }
            else if (IsCadFilePath(rawPath))
            {
                expanded.Add(rawPath);
            }
        }

        return expanded;
    }

    private static bool IsCadFilePath(string path)
    {
        string extension = Path.GetExtension(path);
        return Array.Exists(
            CadExtensions,
            ext => string.Equals(ext, extension, StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshSummaryState()
    {
        OnPropertyChanged(nameof(IsMeasuring));
        OnPropertyChanged(nameof(ActivePartCount));
        OnPropertyChanged(nameof(TotalActivePieces));
        OnPropertyChanged(nameof(CanConfirm));
        OnPropertyChanged(nameof(ConfirmHint));
        ConfirmCommand.RaiseCanExecuteChanged();
        RemoveRowCommand.RaiseCanExecuteChanged();
    }

    private Task RunOnUiAsync(Action action)
    {
        if (_uiContext is null || SynchronizationContext.Current == _uiContext)
        {
            action();
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _uiContext.Post(_ =>
        {
            try
            {
                action();
                completion.TrySetResult();
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        }, null);
        return completion.Task;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        PropertyChangedEventManager.RemoveHandler(Loc.Current, OnLanguageChanged, nameof(Loc.Language));
        foreach (PartImportRowViewModel row in Rows)
        {
            row.Changed -= OnRowChanged;
        }

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _cts.Dispose();
    }
}
