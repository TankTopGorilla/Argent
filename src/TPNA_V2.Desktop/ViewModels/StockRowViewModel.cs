using System;
using TPNA_V2.Desktop.Mvvm;
using TPNA_V2.Domain;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>
/// One row of the stock rack: a bar length and how many bars of it the workshop has. A row marked
/// unlimited becomes <see cref="StockBatch.Count"/> == <see cref="int.MaxValue"/>, the domain's
/// spelling of "as many as the job needs" — never 0 or -1, which the domain rejects.
///
/// <para>The count box edits <see cref="FiniteCount"/>, not the domain-facing <see cref="Count"/>:
/// an unlimited row must not put 2147483647 in front of an operator in a 70 px box, and the finite
/// count is remembered while the row is unlimited so unchecking restores what was typed.</para>
/// </summary>
public sealed class StockRowViewModel : ObservableObject
{
    private double _lengthMm;
    private int _finiteCount;
    private bool _isUnlimited;

    public StockRowViewModel(double lengthMm, int count)
    {
        _lengthMm = lengthMm;
        _isUnlimited = count == int.MaxValue;
        _finiteCount = _isUnlimited ? 1 : count;
    }

    /// <summary>Raised whenever a field changes, so the rack owner can re-run validation.</summary>
    internal event EventHandler? Changed;

    /// <summary>Bar length (mm). The domain validates it; this only reports what the user typed.</summary>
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

    /// <summary>The count the operator typed. Kept, and hidden, while <see cref="IsUnlimited"/> is set.</summary>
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

    /// <summary>Unlimited supply of this length: the pre-rack behaviour, kept as a checkbox.</summary>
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

    /// <summary>False when the count box must be disabled; bound by the row template.</summary>
    public bool IsFiniteCount => !_isUnlimited;

    /// <summary>
    /// How many bars the domain will see: <see cref="int.MaxValue"/> while unlimited, otherwise the
    /// typed count. Read-only on purpose — the screen edits <see cref="FiniteCount"/>.
    /// </summary>
    public int Count => _isUnlimited ? int.MaxValue : _finiteCount;

    /// <summary>The row as the domain sees it — the one place <see cref="int.MaxValue"/> is decided.</summary>
    public StockBatch ToBatch() => new(_lengthMm, Count);
}
