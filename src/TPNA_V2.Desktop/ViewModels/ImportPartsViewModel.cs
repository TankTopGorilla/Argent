using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Models;
using TPNA_V2.Desktop.Mvvm;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>
/// View model for the modal Import Parts dialog. Owns the part list, non-blocking recognition,
/// per-row cached single-part 3D preview, skip-vs-remove behaviour, and hand-off to
/// <see cref="PartDirectory.Select"/> on OK.
/// </summary>
public sealed class ImportPartsViewModel : ObservableObject, IDisposable
{
    private readonly Func<IReadOnlyList<string>?> _pickFiles;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<PartRecognitionInfo>>> _recognizeParts;
    private readonly Func<string, CancellationToken, Task<PartPreviewOutcome>> _loadPreview;
    private readonly SynchronizationContext? _uiContext;
    private readonly CancellationTokenSource _cts = new();

    private PartImportRowViewModel? _selectedRow;
    private PreviewSceneView? _previewScene;
    private string _previewStatusMessage = "Click + to add STEP or IGES parts, then select one to preview in 3D.";
    private string _previewStats = string.Empty;
    private bool _isLoadingPreview;
    private int _previewGeneration;
    private Task _pendingPreviewTask = Task.CompletedTask;
    private bool _disposed;

    public ImportPartsViewModel(
        Func<IReadOnlyList<string>?> pickFiles,
        Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<PartRecognitionInfo>>> recognizeParts,
        Func<string, CancellationToken, Task<PartPreviewOutcome>> loadPreview,
        SynchronizationContext? uiContext = null,
        IReadOnlyList<PartImportRowSnapshot>? initialRows = null)
    {
        _pickFiles = pickFiles ?? throw new ArgumentNullException(nameof(pickFiles));
        _recognizeParts = recognizeParts ?? throw new ArgumentNullException(nameof(recognizeParts));
        _loadPreview = loadPreview ?? throw new ArgumentNullException(nameof(loadPreview));
        _uiContext = uiContext;

        Rows = new ObservableCollection<PartImportRowViewModel>();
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
        RemoveRowCommand = new RelayCommand(RemoveRow, parameter => ResolveRow(parameter) is not null);
        ConfirmCommand = new RelayCommand(Confirm, () => CanConfirm);
        CancelCommand = new RelayCommand(Cancel);
        ResetPreviewCommand = new RelayCommand(() => ResetPreviewRequested?.Invoke(this, EventArgs.Empty), () => HasPreviewScene);

        if (Rows.Count > 0)
        {
            SelectedRow = Rows[0];
        }

        RefreshSummaryState();
    }

    /// <summary>Raised with <c>true</c> on OK and <c>false</c> on Cancel so the modal window can close.</summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>Raised when the operator asks to reset the 3D viewport camera.</summary>
    public event EventHandler? ResetPreviewRequested;

    public ObservableCollection<PartImportRowViewModel> Rows { get; }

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
        ? "3D part preview"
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

    public int TotalActivePieces => Rows.Where(row => row.IsActive).Sum(row => row.Quantity);

    public bool CanConfirm => !IsMeasuring && ActivePartCount > 0;

    public string ConfirmHint
    {
        get
        {
            if (Rows.Count == 0)
            {
                return "Click + to add STEP or IGES part files.";
            }

            if (IsMeasuring)
            {
                return "Measuring selected parts…";
            }

            if (Rows.All(row => row.IsFailed))
            {
                return "No valid parts to nest — fix or remove failed parts.";
            }

            if (ActivePartCount == 0)
            {
                return "Every part is skipped (quantity 0) — set at least one quantity above 0.";
            }

            int skipped = Rows.Count(row => row.IsSkipped);
            int failed = Rows.Count(row => row.IsFailed);
            string baseSummary = string.Create(
                CultureInfo.InvariantCulture,
                $"{ActivePartCount} {(ActivePartCount == 1 ? "part" : "parts")} · {TotalActivePieces} {(TotalActivePieces == 1 ? "piece" : "pieces")}");
            if (skipped > 0 && failed > 0)
            {
                return string.Create(CultureInfo.InvariantCulture, $"{baseSummary} · {skipped} skipped · {failed} failed");
            }

            if (skipped > 0)
            {
                return string.Create(CultureInfo.InvariantCulture, $"{baseSummary} · {skipped} skipped");
            }

            if (failed > 0)
            {
                return string.Create(CultureInfo.InvariantCulture, $"{baseSummary} · {failed} failed");
            }

            return baseSummary;
        }
    }

    public AsyncRelayCommand AddFilesCommand { get; }

    public RelayCommand RemoveRowCommand { get; }

    public RelayCommand ConfirmCommand { get; }

    public RelayCommand CancelCommand { get; }

    public RelayCommand ResetPreviewCommand { get; }

    /// <summary>Allows unit tests to await any in-flight preview load deterministically.</summary>
    public Task WaitForPendingPreviewAsync() => _pendingPreviewTask;

    private async Task AddFilesAsync()
    {
        if (_disposed)
        {
            return;
        }

        IReadOnlyList<string>? picked = _pickFiles();
        if (picked is null || picked.Count == 0)
        {
            return;
        }

        var newlyAdded = new List<PartImportRowViewModel>();
        PartImportRowViewModel? firstTouched = null;

        foreach (string rawPath in picked)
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
                firstTouched ??= existingSamePath;
                continue;
            }

            string stem = Path.GetFileNameWithoutExtension(fullPath);
            var row = new PartImportRowViewModel(fullPath, stem);
            row.Changed += OnRowChanged;

            // Different path with the same stem collides with PartDirectory.Select's stem key:
            // keep it visible with a named failure reason rather than silently dropping it.
            bool stemCollision = Rows.Any(
                r => !r.IsFailed && string.Equals(r.Stem, stem, StringComparison.OrdinalIgnoreCase));
            if (stemCollision)
            {
                row.MarkFailed($"Duplicate part name '{stem}' — another file with this name is already in the list.");
                Rows.Add(row);
                firstTouched ??= row;
                continue;
            }

            Rows.Add(row);
            newlyAdded.Add(row);
            firstTouched ??= row;
        }

        if (SelectedRow is null && firstTouched is not null)
        {
            SelectedRow = firstTouched;
        }

        RefreshSummaryState();

        if (newlyAdded.Count == 0)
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

            RefreshSummaryState();
        }).ConfigureAwait(false);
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

        bool wasSelected = ReferenceEquals(SelectedRow, target);
        target.Changed -= OnRowChanged;
        Rows.RemoveAt(index);

        if (wasSelected)
        {
            if (Rows.Count == 0)
            {
                SelectedRow = null;
            }
            else
            {
                int nextIndex = Math.Min(index, Rows.Count - 1);
                SelectedRow = Rows[nextIndex];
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
            .Select(row => new PartQuantity(row.Stem, row.Quantity))
            .ToImmutableArray();

        IReadOnlyList<SelectedPart> selected = PartDirectory.Select(readyPaths, readyQuantities);
        ImmutableArray<PartImportRowSnapshot> snapshot = Rows
            .Select(row => row.ToSnapshot())
            .ToImmutableArray();

        Result = new ImportPartsResult(selected, snapshot);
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

    private void OnRowChanged(object? sender, EventArgs e) => RefreshSummaryState();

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
