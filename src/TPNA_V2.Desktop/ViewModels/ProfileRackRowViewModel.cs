using System;
using TPNA_V2.Desktop.Mvvm;
using TPNA_V2.Domain;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>
/// One row of the per-profile stock rack overrides editor: a cross-section profile label, a bar
/// length, and how many bars of that length are available. Mirrors <see cref="StockRowViewModel"/>'s
/// unlimited/finite count semantics so operators never see <see cref="int.MaxValue"/> in a text box.
/// </summary>
public sealed class ProfileRackRowViewModel : ObservableObject
{
    private string _profileLabel;
    private double _lengthMm;
    private int _finiteCount;
    private bool _isUnlimited;

    public ProfileRackRowViewModel(string profileLabel, double lengthMm, int count)
    {
        _profileLabel = profileLabel ?? string.Empty;
        _lengthMm = lengthMm;
        _isUnlimited = count == int.MaxValue;
        _finiteCount = _isUnlimited ? 1 : count;
    }

    /// <summary>Raised whenever any field changes so the setup view model can re-run validation.</summary>
    public event EventHandler? Changed;

    /// <summary>Cross-section profile label matched case-insensitively against job cross-sections.</summary>
    public string ProfileLabel
    {
        get => _profileLabel;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _profileLabel, normalized))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Bar length (mm) for this profile override.</summary>
    public double LengthMm
    {
        get => _lengthMm;
        set
        {
            if (SetProperty(ref _lengthMm, value))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Finite bar count typed by the operator; remembered while <see cref="IsUnlimited"/> is checked.</summary>
    public int FiniteCount
    {
        get => _finiteCount;
        set
        {
            if (SetProperty(ref _finiteCount, value))
            {
                OnPropertyChanged(nameof(Count));
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Unlimited supply of this bar length for this profile.</summary>
    public bool IsUnlimited
    {
        get => _isUnlimited;
        set
        {
            if (!SetProperty(ref _isUnlimited, value))
            {
                return;
            }

            OnPropertyChanged(nameof(Count));
            OnPropertyChanged(nameof(IsFiniteCount));
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>False when the finite count editor should be disabled.</summary>
    public bool IsFiniteCount => !_isUnlimited;

    /// <summary>Domain-facing count: <see cref="int.MaxValue"/> when unlimited, otherwise <see cref="FiniteCount"/>.</summary>
    public int Count => _isUnlimited ? int.MaxValue : _finiteCount;

    /// <summary>Projects this row into a domain <see cref="StockBatch"/>.</summary>
    public StockBatch ToBatch() => new(_lengthMm, Count);
}
