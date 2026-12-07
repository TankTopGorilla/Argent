using System;
using Argent.Application;
using Argent.Desktop.Mvvm;
using Argent.Domain;

namespace Argent.Desktop.ViewModels;

/// <summary>
/// One row of the categorized stock inventory editor: a structural profile category, a dimension
/// specification (e.g. <c>40x60x2</c>, <c>32x2</c>, <c>80x45x8</c>), a material preset key, a bar
/// length, and how many bars of that length are available. Mirrors <see cref="StockRowViewModel"/>'s
/// unlimited/finite count semantics so operators never see <see cref="int.MaxValue"/> in a text box.
/// </summary>
public sealed class ProfileRackRowViewModel : ObservableObject
{
    private StockProfileCategory _category;
    private string _dimensionsSpec;
    private string _profileLabel;
    private string _materialKey;
    private double _lengthMm;
    private int _finiteCount;
    private bool _isUnlimited;

    public ProfileRackRowViewModel(
        string profileLabel,
        double lengthMm,
        int count,
        string? materialKey = null,
        StockProfileCategory? category = null)
    {
        _profileLabel = profileLabel ?? string.Empty;
        if (ProfileStockRack.TryParseProfileLabel(_profileLabel, out StockProfileCategory parsedCategory, out string parsedDimensions))
        {
            _category = category ?? parsedCategory;
            _dimensionsSpec = parsedDimensions;
        }
        else
        {
            _category = category ?? StockProfileCategory.RectangularTube;
            _dimensionsSpec = _profileLabel.Trim();
        }

        _materialKey = NormalizeMaterialKey(materialKey);
        _lengthMm = lengthMm;
        _isUnlimited = count == int.MaxValue;
        _finiteCount = _isUnlimited ? 1 : count;
    }

    public ProfileRackRowViewModel(
        StockProfileCategory category,
        string dimensionsSpec,
        double lengthMm,
        int count,
        string? materialKey = null)
    {
        _category = category;
        _dimensionsSpec = (dimensionsSpec ?? string.Empty).Trim();
        _profileLabel = ProfileStockRack.BuildProfileLabel(_category, _dimensionsSpec);
        _materialKey = NormalizeMaterialKey(materialKey);
        _lengthMm = lengthMm;
        _isUnlimited = count == int.MaxValue;
        _finiteCount = _isUnlimited ? 1 : count;
    }

    /// <summary>Raised whenever any field changes so the setup view model can re-run validation.</summary>
    public event EventHandler? Changed;

    /// <summary>Structural profile family for this stock inventory row.</summary>
    public StockProfileCategory Category
    {
        get => _category;
        set
        {
            if (!Enum.IsDefined(value) || !SetProperty(ref _category, value))
            {
                return;
            }

            SyncProfileLabelFromStructured();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void RefreshCategoryDisplay() => OnPropertyChanged(nameof(Category));

    /// <summary>
    /// Cross-section dimensions typed by the operator (e.g. <c>40x40x2</c>, <c>40x60x2</c>,
    /// <c>32x2</c>, <c>80x45x8</c>). Synchronizes <see cref="ProfileLabel"/> automatically.
    /// </summary>
    public string DimensionsSpec
    {
        get => _dimensionsSpec;
        set
        {
            string normalized = value ?? string.Empty;
            if (!SetProperty(ref _dimensionsSpec, normalized))
            {
                return;
            }

            SyncProfileLabelFromStructured();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Material preset key for bars of this profile (e.g. <c>"s235"</c>, <c>"ss304"</c>, <c>"al6061"</c>).
    /// </summary>
    public string MaterialKey
    {
        get => _materialKey;
        set
        {
            string normalized = NormalizeMaterialKey(value);
            if (SetProperty(ref _materialKey, normalized))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>
    /// Canonical or operator-entered cross-section profile label matched against job cross-sections.
    /// Setting this directly parses back into <see cref="Category"/> and <see cref="DimensionsSpec"/>.
    /// </summary>
    public string ProfileLabel
    {
        get => _profileLabel;
        set
        {
            string normalized = value ?? string.Empty;
            if (!SetProperty(ref _profileLabel, normalized))
            {
                return;
            }

            if (ProfileStockRack.TryParseProfileLabel(normalized, out StockProfileCategory parsedCategory, out string parsedDimensions))
            {
                SetProperty(ref _category, parsedCategory, nameof(Category));
                SetProperty(ref _dimensionsSpec, parsedDimensions, nameof(DimensionsSpec));
            }
            else
            {
                SetProperty(ref _dimensionsSpec, normalized.Trim(), nameof(DimensionsSpec));
            }

            Changed?.Invoke(this, EventArgs.Empty);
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

    private void SyncProfileLabelFromStructured()
    {
        string built = ProfileStockRack.BuildProfileLabel(_category, _dimensionsSpec);
        SetProperty(ref _profileLabel, built, nameof(ProfileLabel));
    }

    private static string NormalizeMaterialKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return MaterialEstimator.DefaultMaterialKey;
        }

        MaterialPreset preset = MaterialEstimator.FindPreset(key);
        return string.Equals(preset.Key, "custom", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(key.Trim(), "custom", StringComparison.OrdinalIgnoreCase)
                ? key.Trim()
                : preset.Key;
    }
}
