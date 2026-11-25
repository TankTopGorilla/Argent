using System;
using System.Globalization;
using System.IO;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Models;
using TPNA_V2.Desktop.Mvvm;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>
/// One part row inside the Import Parts dialog. Owns inline quantity editing (with commit/cancel/revert
/// semantics and locked D-F semantics: <c>0</c> marks the row skipped while keeping it in the list),
/// recognition state, and the cached single-part 3D preview payload.
/// </summary>
public sealed class PartImportRowViewModel : ObservableObject
{
    public const int MaxQuantity = 9999;

    private PartRowStatus _status;
    private string _profileLabel;
    private double? _lengthMm;
    private string? _failureReason;
    private string? _warningMessage;
    private int _quantity;
    private bool _isEditingQuantity;
    private string _quantityDraft;

    public PartImportRowViewModel(string filePath, string? stem = null)
    {
        FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
        FileName = Path.GetFileName(filePath);
        Stem = string.IsNullOrWhiteSpace(stem) ? Path.GetFileNameWithoutExtension(filePath) : stem;
        _status = PartRowStatus.Measuring;
        _profileLabel = string.Empty;
        _quantity = 1;
        _quantityDraft = "1";

        IncrementQuantityCommand = new RelayCommand(
            IncrementQuantity,
            () => !IsFailed && _quantity < MaxQuantity);
        DecrementQuantityCommand = new RelayCommand(
            DecrementQuantity,
            () => !IsFailed && _quantity > 0);
    }

    public static PartImportRowViewModel FromSnapshot(PartImportRowSnapshot snapshot)
    {
        var row = new PartImportRowViewModel(snapshot.FilePath, snapshot.Stem)
        {
            _status = snapshot.Status,
            _profileLabel = snapshot.ProfileLabel,
            _lengthMm = snapshot.LengthMm,
            _failureReason = snapshot.FailureReason,
            _warningMessage = snapshot.WarningMessage,
            _quantity = Math.Clamp(snapshot.Quantity, 0, MaxQuantity),
        };
        row._quantityDraft = row._quantity.ToString(CultureInfo.InvariantCulture);
        row.IncrementQuantityCommand.RaiseCanExecuteChanged();
        row.DecrementQuantityCommand.RaiseCanExecuteChanged();
        return row;
    }

    public event EventHandler? Changed;

    public string FilePath { get; }

    public string FileName { get; }

    public string Stem { get; }

    public PartRowStatus Status => _status;

    public bool IsMeasuring => _status == PartRowStatus.Measuring;

    public bool IsReady => _status == PartRowStatus.Ready;

    public bool IsFailed => _status == PartRowStatus.Failed;

    /// <summary>Locked decision D-F: quantity 0 skips the part while keeping the row visible.</summary>
    public bool IsSkipped => _status == PartRowStatus.Ready && _quantity == 0;

    /// <summary>True when this row will actually be nested (ready and quantity &gt; 0).</summary>
    public bool IsActive => _status == PartRowStatus.Ready && _quantity > 0;

    public string ProfileLabel => _profileLabel;

    public double? LengthMm => _lengthMm;

    public string? FailureReason => _failureReason;

    public string? WarningMessage => _warningMessage;

    public bool HasWarning => !IsFailed && !string.IsNullOrEmpty(_warningMessage);

    public int Quantity => _quantity;

    public bool IsEditingQuantity
    {
        get => _isEditingQuantity;
        private set
        {
            if (SetProperty(ref _isEditingQuantity, value))
            {
                OnPropertyChanged(nameof(IsNotEditingQuantity));
            }
        }
    }

    public bool IsNotEditingQuantity => !_isEditingQuantity;

    public string QuantityDraft
    {
        get => _quantityDraft;
        set => SetProperty(ref _quantityDraft, value);
    }

    /// <summary>Per-row preview mesh cache populated on first selection.</summary>
    public PartPreviewOutcome? CachedPreview { get; set; }

    public string Subtitle => _status switch
    {
        PartRowStatus.Measuring => "Measuring…",
        PartRowStatus.Failed => string.IsNullOrWhiteSpace(_failureReason)
            ? "Recognition failed"
            : _failureReason,
        _ => _lengthMm is { } length
            ? string.Create(CultureInfo.InvariantCulture, $"{_profileLabel} · {length:0.#} mm")
            : _profileLabel,
    };

    public string QuantityDisplay => _status switch
    {
        PartRowStatus.Failed => "Excluded",
        _ when IsSkipped => "Skipped (0)",
        _ => string.Create(CultureInfo.InvariantCulture, $"Qty: {_quantity}"),
    };

    public RelayCommand IncrementQuantityCommand { get; }

    public RelayCommand DecrementQuantityCommand { get; }

    public string StatusBadge => _status switch
    {
        PartRowStatus.Measuring => "Measuring",
        PartRowStatus.Failed => "Failed",
        _ when IsSkipped => "Skipped",
        _ => string.Empty,
    };

    public bool HasStatusBadge => !string.IsNullOrEmpty(StatusBadge);

    public void ApplyRecognition(PartRecognitionInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        _warningMessage = !info.Warnings.IsDefaultOrEmpty
            ? string.Join(" ", info.Warnings)
            : null;

        if (info.Succeeded)
        {
            _status = PartRowStatus.Ready;
            _profileLabel = info.ProfileLabel;
            _lengthMm = info.LengthMm;
            _failureReason = null;
        }
        else
        {
            _status = PartRowStatus.Failed;
            _profileLabel = info.ProfileLabel;
            _lengthMm = info.LengthMm;
            _failureReason = string.IsNullOrWhiteSpace(info.FailureReason)
                ? "Recognition failed"
                : info.FailureReason;
            _isEditingQuantity = false;
        }

        RaiseAllStateChanged();
    }

    public void MarkFailed(string reason)
    {
        _status = PartRowStatus.Failed;
        _failureReason = string.IsNullOrWhiteSpace(reason) ? "Recognition failed" : reason;
        _isEditingQuantity = false;
        RaiseAllStateChanged();
    }

    /// <summary>Starts inline editing on click or double-click; disabled for failed rows.</summary>
    public void BeginEditQuantity()
    {
        if (IsFailed)
        {
            return;
        }

        QuantityDraft = _quantity.ToString(CultureInfo.InvariantCulture);
        IsEditingQuantity = true;
    }

    /// <summary>Sets quantity directly, clamped to <c>0..MaxQuantity</c>; ignored on failed rows.</summary>
    public void SetQuantity(int quantity)
    {
        if (IsFailed)
        {
            return;
        }

        int clamped = Math.Clamp(quantity, 0, MaxQuantity);
        if (clamped == _quantity && !_isEditingQuantity)
        {
            return;
        }

        _quantity = clamped;
        _quantityDraft = _quantity.ToString(CultureInfo.InvariantCulture);
        _isEditingQuantity = false;
        RaiseAllStateChanged();
    }

    private void IncrementQuantity() => SetQuantity(_quantity + 1);

    private void DecrementQuantity() => SetQuantity(_quantity - 1);

    /// <summary>
    /// Commits <see cref="QuantityDraft"/> when it parses as an integer in <c>0..9999</c>. Any
    /// invalid, negative, or out-of-range text reverts to the previous quantity. Entering <c>0</c>
    /// marks the row skipped without deleting it.
    /// </summary>
    public void CommitEditQuantity()
    {
        if (!_isEditingQuantity)
        {
            return;
        }

        string text = (_quantityDraft ?? string.Empty).Trim();
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            && parsed >= 0
            && parsed <= MaxQuantity)
        {
            _quantity = parsed;
        }

        _quantityDraft = _quantity.ToString(CultureInfo.InvariantCulture);
        _isEditingQuantity = false;
        RaiseAllStateChanged();
    }

    /// <summary>Cancels inline editing (Esc) and restores the previous quantity.</summary>
    public void CancelEditQuantity()
    {
        if (!_isEditingQuantity)
        {
            return;
        }

        _quantityDraft = _quantity.ToString(CultureInfo.InvariantCulture);
        IsEditingQuantity = false;
        OnPropertyChanged(nameof(QuantityDraft));
    }

    public PartImportRowSnapshot ToSnapshot() => new(
        FilePath,
        Stem,
        _status,
        _profileLabel,
        _lengthMm,
        _failureReason,
        _quantity,
        _warningMessage);

    private void RaiseAllStateChanged()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsMeasuring));
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(IsSkipped));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(ProfileLabel));
        OnPropertyChanged(nameof(LengthMm));
        OnPropertyChanged(nameof(FailureReason));
        OnPropertyChanged(nameof(WarningMessage));
        OnPropertyChanged(nameof(HasWarning));
        OnPropertyChanged(nameof(Quantity));
        OnPropertyChanged(nameof(QuantityDraft));
        OnPropertyChanged(nameof(IsEditingQuantity));
        OnPropertyChanged(nameof(IsNotEditingQuantity));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(QuantityDisplay));
        OnPropertyChanged(nameof(StatusBadge));
        OnPropertyChanged(nameof(HasStatusBadge));
        IncrementQuantityCommand.RaiseCanExecuteChanged();
        DecrementQuantityCommand.RaiseCanExecuteChanged();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
