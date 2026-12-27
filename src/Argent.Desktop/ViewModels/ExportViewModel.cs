using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Argent.Application;
using Argent.Desktop.Localization;
using Argent.Desktop.Mvvm;
using Argent.Domain.Toolpath;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.ViewModels;

/// <summary>One stock's outcome, ready to render.</summary>
public sealed record ExportStockItem(
    int Index,
    string JobId,
    bool Written,
    string Status,
    string Detail,
    string? MetricsSummary = null,
    string? WarningsSummary = null)
{
    public string Title => Loc.Current.Language == Loc.Turkish
        ? string.Create(CultureInfo.InvariantCulture, $"Stok {Index} · {JobId}")
        : string.Create(CultureInfo.InvariantCulture, $"Stock {Index} · {JobId}");

    public bool HasMetrics => !string.IsNullOrWhiteSpace(MetricsSummary);

    public bool HasWarnings => !string.IsNullOrWhiteSpace(WarningsSummary);
}

/// <summary>One CAM coordinate-frame convention offered on the Export screen.</summary>
public sealed record FrameConventionOption(string Key, string DisplayName);

/// <summary>One localized key/label choice offered on the Export screen.</summary>
public sealed record ExportOptionItem(string Key, string DisplayName);

/// <summary>One stock bar from the current plan that can be selected for export.</summary>
public sealed class SelectableStockExportItem : ObservableObject
{
    private string _title;
    private string _meta;
    private bool _isSelected;

    public SelectableStockExportItem(string jobId, int index, string title, string meta, bool isSelected = true)
    {
        JobId = jobId ?? throw new ArgumentNullException(nameof(jobId));
        Index = index;
        _title = title ?? string.Empty;
        _meta = meta ?? string.Empty;
        _isSelected = isSelected;
    }

    public event EventHandler? SelectionChanged;

    public string JobId { get; }

    public int Index { get; }

    public string Title => _title;

    public string Meta => _meta;

    internal void UpdateDisplay(string title, string meta)
    {
        SetProperty(ref _title, title ?? string.Empty, nameof(Title));
        SetProperty(ref _meta, meta ?? string.Empty, nameof(Meta));
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}

/// <summary>
/// The export screen: output folder, export format (STEP, Laser G-Code, or both), machine/laser
/// settings, selective stocks, and the per-stock outcome. Exporting is a delegate over
/// <see cref="ExportService"/>, and every failure — a failed stock, a thrown exchange, a folder
/// that will not open — becomes a banner instead of an exception.
/// </summary>
public sealed class ExportViewModel : ObservableObject
{
    private static FrameConventionOption[] BuildFrameConventions() => new FrameConventionOption[]
    {
        new(ExportProtocol.FramePlusXStart, Loc.Current["Export.FramePlusXStart"]),
        new(ExportProtocol.FramePlusXEnd, Loc.Current["Export.FramePlusXEnd"]),
        new(ExportProtocol.FramePlusZStart, Loc.Current["Export.FramePlusZStart"]),
    };

    private static ExportOptionItem[] BuildExportFormats() => new ExportOptionItem[]
    {
        new(ExportProtocol.FormatStep, Loc.Current["Export.FormatStep"]),
        new(ExportProtocol.FormatGCode, Loc.Current["Export.FormatGCode"]),
        new(ExportProtocol.FormatBoth, Loc.Current["Export.FormatBoth"]),
    };

    private static ExportOptionItem[] BuildPostProcessors() => new ExportOptionItem[]
    {
        new(LaserExportOptions.PostGenericIsoKey, Loc.Current["Export.PostGenericIso"]),
        new(LaserExportOptions.PostBochuFscutKey, Loc.Current["Export.PostBochuFscut"]),
        new(LaserExportOptions.PostSiemens840DKey, Loc.Current["Export.PostSiemens840D"]),
    };

    private static ExportOptionItem[] BuildKinematicsOptions() => new ExportOptionItem[]
    {
        new(LaserExportOptions.Kinematics4AxisKey, Loc.Current["Export.Kinematics4Axis"]),
        new(LaserExportOptions.Kinematics5AxisKey, Loc.Current["Export.Kinematics5Axis"]),
    };

    private static ExportOptionItem[] BuildRotaryAxisOptions() => new ExportOptionItem[]
    {
        new(LaserExportOptions.RotaryAxisCKey, Loc.Current["Export.RotaryAxisC"]),
        new(LaserExportOptions.RotaryAxisAKey, Loc.Current["Export.RotaryAxisA"]),
    };

    private readonly Func<string, CancellationToken, Task<ExportRunResult>> _exporter;
    private readonly Func<string, string, IReadOnlySet<(string JobId, int StockIndex)>?, CancellationToken, Task<ExportRunResult>>? _configuredExporter;
    private readonly Func<string, string, IReadOnlySet<(string JobId, int StockIndex)>?, string, LaserExportOptions?, CancellationToken, Task<ExportRunResult>>? _laserConfiguredExporter;
    private readonly Action<string, LaserExportOptions>? _onExportPreferencesChanged;
    private readonly Action<string> _openFolder;
    private readonly Func<string?>? _pickFolder;
    private readonly PrototypeResult? _result;

    private FrameConventionOption[] _frameConventions;
    private ExportOptionItem[] _exportFormats;
    private ExportOptionItem[] _postProcessors;
    private ExportOptionItem[] _kinematicsOptions;
    private ExportOptionItem[] _rotaryAxisOptions;
    private ExportResponse? _lastResponse;
    private bool _suppressSelectionReset;
    private bool _suppressPreferenceNotifications;
    private string _outputDirectory;
    private string _selectedFrameConvention = ExportProtocol.FramePlusXStart;
    private string _selectedExportFormat = ExportProtocol.FormatStep;
    private string _selectedPostProcessor = LaserExportOptions.PostGenericIsoKey;
    private string _selectedKinematics = LaserExportOptions.Kinematics4AxisKey;
    private string _selectedRotaryAxis = LaserExportOptions.RotaryAxisCKey;
    private double _feedRateMmPerMin = LaserExportOptions.Default.FeedRateMmPerMin;
    private double _leadInLengthMm = LaserExportOptions.Default.LeadInLengthMm;
    private double _leadOutLengthMm = LaserExportOptions.Default.LeadOutLengthMm;
    private int _pierceDelayMs = LaserExportOptions.Default.PierceDelayMs;
    private double _zSafeMm = LaserExportOptions.Default.ZSafeMm;
    private double _maxBevelAngleDeg = LaserExportOptions.Default.MaxBevelAngleDeg;
    private bool _emitToolpathJson = LaserExportOptions.Default.EmitToolpathJson;
    private string _feedRateText;
    private string _leadInLengthText;
    private string _leadOutLengthText;
    private string _pierceDelayText;
    private string _zSafeText;
    private string _maxBevelAngleText;
    private IReadOnlyList<ExportStockItem> _stocks = Array.Empty<ExportStockItem>();
    private string _banner = string.Empty;
    private bool _isWarning;
    private bool _isExporting;

    public ExportViewModel(
        Func<string, CancellationToken, Task<ExportRunResult>> exporter,
        string outputDirectory,
        PrototypeResult? result = null,
        Action<string>? openFolder = null,
        Func<string?>? pickFolder = null,
        Func<string, string, IReadOnlySet<(string JobId, int StockIndex)>?, CancellationToken, Task<ExportRunResult>>? configuredExporter = null,
        Func<string, string, IReadOnlySet<(string JobId, int StockIndex)>?, string, LaserExportOptions?, CancellationToken, Task<ExportRunResult>>? laserConfiguredExporter = null,
        AppSettings? initialSettings = null,
        Action<string, LaserExportOptions>? onExportPreferencesChanged = null)
    {
        _exporter = exporter ?? throw new ArgumentNullException(nameof(exporter));
        _configuredExporter = configuredExporter;
        _laserConfiguredExporter = laserConfiguredExporter;
        _onExportPreferencesChanged = onExportPreferencesChanged;
        _outputDirectory = outputDirectory ?? string.Empty;
        _result = result;
        _openFolder = openFolder ?? OpenWithShell;
        _pickFolder = pickFolder;

        _suppressPreferenceNotifications = true;
        try
        {
            ApplyInitialSettings(initialSettings);
        }
        finally
        {
            _suppressPreferenceNotifications = false;
        }

        _feedRateText = FormatNumber(_feedRateMmPerMin);
        _leadInLengthText = FormatNumber(_leadInLengthMm);
        _leadOutLengthText = FormatNumber(_leadOutLengthMm);
        _pierceDelayText = _pierceDelayMs.ToString(CultureInfo.InvariantCulture);
        _zSafeText = FormatNumber(_zSafeMm);
        _maxBevelAngleText = FormatNumber(_maxBevelAngleDeg);

        _frameConventions = BuildFrameConventions();
        _exportFormats = BuildExportFormats();
        _postProcessors = BuildPostProcessors();
        _kinematicsOptions = BuildKinematicsOptions();
        _rotaryAxisOptions = BuildRotaryAxisOptions();

        SelectableStocks = new ObservableCollection<SelectableStockExportItem>();
        PopulateSelectableStocks(selectedKeys: null);

        ExportCommand = new AsyncRelayCommand(ExportAsync, () => CanExport);
        BrowseOutputCommand = new RelayCommand(BrowseOutput, () => _pickFolder is not null);
        OpenFolderCommand = new RelayCommand(
            () => OpenFolder(),
            () => HasOutputDirectory && Directory.Exists(OutputDirectory));
        SelectAllStocksCommand = new RelayCommand(SelectAllStocks, () => HasSelectableStocks);
        SelectNoStocksCommand = new RelayCommand(SelectNoStocks, () => HasSelectableStocks);

        PropertyChangedEventManager.AddHandler(Loc.Current, OnLanguageChanged, nameof(Loc.Language));
    }

    public IReadOnlyList<FrameConventionOption> FrameConventionOptions => _frameConventions;

    public IReadOnlyList<ExportOptionItem> ExportFormatOptions => _exportFormats;

    public IReadOnlyList<ExportOptionItem> PostProcessorOptions => _postProcessors;

    public IReadOnlyList<ExportOptionItem> KinematicsOptions => _kinematicsOptions;

    public IReadOnlyList<ExportOptionItem> RotaryAxisOptions => _rotaryAxisOptions;

    public string SelectedFrameConvention
    {
        get => _selectedFrameConvention;
        set
        {
            if (_suppressSelectionReset && string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            string normalized = string.IsNullOrWhiteSpace(value)
                ? ExportProtocol.FramePlusXStart
                : value;
            SetProperty(ref _selectedFrameConvention, normalized);
        }
    }

    public string SelectedExportFormat
    {
        get => _selectedExportFormat;
        set
        {
            if (_suppressSelectionReset && string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            string normalized = NormalizeExportFormat(value);
            if (SetProperty(ref _selectedExportFormat, normalized))
            {
                OnPropertyChanged(nameof(IsLaserSettingsVisible));
                OnPropertyChanged(nameof(ExportButtonLabel));
                OnPropertyChanged(nameof(LaserValidationError));
                OnPropertyChanged(nameof(HasLaserValidationError));
                OnPropertyChanged(nameof(CanExport));
                ExportCommand.RaiseCanExecuteChanged();
                NotifyPreferencesChanged();
            }
        }
    }

    public bool IsLaserSettingsVisible => ExportProtocol.IncludesGCode(SelectedExportFormat);

    public string ExportButtonLabel => SelectedExportFormat switch
    {
        ExportProtocol.FormatGCode => Loc.Current["Export.ExportGCodeFiles"],
        ExportProtocol.FormatBoth => Loc.Current["Export.ExportBothFiles"],
        _ => Loc.Current["Export.ExportStepFiles"],
    };

    public string SelectedPostProcessor
    {
        get => _selectedPostProcessor;
        set
        {
            if (_suppressSelectionReset && string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            string normalized = NormalizePostProcessor(value);
            if (SetProperty(ref _selectedPostProcessor, normalized))
            {
                NotifyPreferencesChanged();
            }
        }
    }

    public string SelectedKinematics
    {
        get => _selectedKinematics;
        set
        {
            if (_suppressSelectionReset && string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            string normalized = NormalizeKinematics(value);
            if (SetProperty(ref _selectedKinematics, normalized))
            {
                OnPropertyChanged(nameof(IsFiveAxisSelected));
                NotifyPreferencesChanged();
            }
        }
    }

    public bool IsFiveAxisSelected =>
        string.Equals(SelectedKinematics, LaserExportOptions.Kinematics5AxisKey, StringComparison.Ordinal);

    public string SelectedRotaryAxis
    {
        get => _selectedRotaryAxis;
        set
        {
            if (_suppressSelectionReset && string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            string normalized = NormalizeRotaryAxis(value);
            if (SetProperty(ref _selectedRotaryAxis, normalized))
            {
                NotifyPreferencesChanged();
            }
        }
    }

    public double FeedRateMmPerMin
    {
        get => _feedRateMmPerMin;
        set
        {
            string formatted = FormatNumber(value);
            bool changed = SetProperty(ref _feedRateMmPerMin, value);
            if (SetProperty(ref _feedRateText, formatted, nameof(FeedRateText)) || changed)
            {
                OnLaserNumericInputChanged();
            }
        }
    }

    public string FeedRateText
    {
        get => _feedRateText;
        set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _feedRateText, next))
            {
                if (TryParseFiniteDouble(next, out double parsed))
                {
                    SetProperty(ref _feedRateMmPerMin, parsed, nameof(FeedRateMmPerMin));
                }

                OnLaserNumericInputChanged();
            }
        }
    }

    public double LeadInLengthMm
    {
        get => _leadInLengthMm;
        set
        {
            string formatted = FormatNumber(value);
            bool changed = SetProperty(ref _leadInLengthMm, value);
            if (SetProperty(ref _leadInLengthText, formatted, nameof(LeadInLengthText)) || changed)
            {
                OnLaserNumericInputChanged();
            }
        }
    }

    public string LeadInLengthText
    {
        get => _leadInLengthText;
        set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _leadInLengthText, next))
            {
                if (TryParseFiniteDouble(next, out double parsed))
                {
                    SetProperty(ref _leadInLengthMm, parsed, nameof(LeadInLengthMm));
                }

                OnLaserNumericInputChanged();
            }
        }
    }

    public double LeadOutLengthMm
    {
        get => _leadOutLengthMm;
        set
        {
            string formatted = FormatNumber(value);
            bool changed = SetProperty(ref _leadOutLengthMm, value);
            if (SetProperty(ref _leadOutLengthText, formatted, nameof(LeadOutLengthText)) || changed)
            {
                OnLaserNumericInputChanged();
            }
        }
    }

    public string LeadOutLengthText
    {
        get => _leadOutLengthText;
        set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _leadOutLengthText, next))
            {
                if (TryParseFiniteDouble(next, out double parsed))
                {
                    SetProperty(ref _leadOutLengthMm, parsed, nameof(LeadOutLengthMm));
                }

                OnLaserNumericInputChanged();
            }
        }
    }

    public int PierceDelayMs
    {
        get => _pierceDelayMs;
        set
        {
            string formatted = value.ToString(CultureInfo.InvariantCulture);
            bool changed = SetProperty(ref _pierceDelayMs, value);
            if (SetProperty(ref _pierceDelayText, formatted, nameof(PierceDelayText)) || changed)
            {
                OnLaserNumericInputChanged();
            }
        }
    }

    public string PierceDelayText
    {
        get => _pierceDelayText;
        set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _pierceDelayText, next))
            {
                if (TryParseInt(next, out int parsed))
                {
                    SetProperty(ref _pierceDelayMs, parsed, nameof(PierceDelayMs));
                }

                OnLaserNumericInputChanged();
            }
        }
    }

    public double ZSafeMm
    {
        get => _zSafeMm;
        set
        {
            string formatted = FormatNumber(value);
            bool changed = SetProperty(ref _zSafeMm, value);
            if (SetProperty(ref _zSafeText, formatted, nameof(ZSafeText)) || changed)
            {
                OnLaserNumericInputChanged();
            }
        }
    }

    public string ZSafeText
    {
        get => _zSafeText;
        set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _zSafeText, next))
            {
                if (TryParseFiniteDouble(next, out double parsed))
                {
                    SetProperty(ref _zSafeMm, parsed, nameof(ZSafeMm));
                }

                OnLaserNumericInputChanged();
            }
        }
    }

    public double MaxBevelAngleDeg
    {
        get => _maxBevelAngleDeg;
        set
        {
            string formatted = FormatNumber(value);
            bool changed = SetProperty(ref _maxBevelAngleDeg, value);
            if (SetProperty(ref _maxBevelAngleText, formatted, nameof(MaxBevelAngleText)) || changed)
            {
                OnLaserNumericInputChanged();
            }
        }
    }

    public string MaxBevelAngleText
    {
        get => _maxBevelAngleText;
        set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _maxBevelAngleText, next))
            {
                if (TryParseFiniteDouble(next, out double parsed))
                {
                    SetProperty(ref _maxBevelAngleDeg, parsed, nameof(MaxBevelAngleDeg));
                }

                OnLaserNumericInputChanged();
            }
        }
    }

    public bool EmitToolpathJson
    {
        get => _emitToolpathJson;
        set
        {
            if (SetProperty(ref _emitToolpathJson, value))
            {
                NotifyPreferencesChanged();
            }
        }
    }

    /// <summary>Localized validation message for invalid laser inputs, or null when all laser inputs are valid.</summary>
    public string? LaserValidationError => ValidateLaserInputs(out _);

    public bool HasLaserValidationError => IsLaserSettingsVisible && !string.IsNullOrEmpty(LaserValidationError);

    /// <summary>
    /// Builds a <see cref="LaserExportOptions"/> instance from the current laser settings fields.
    /// Any unparseable field is projected to a sentinel value rejected by <see cref="LaserExportOptions.Validate"/>.
    /// </summary>
    public LaserExportOptions BuildLaserOptions()
    {
        _ = ValidateLaserInputs(out LaserExportOptions options);
        return options;
    }

    public bool TryBuildLaserOptions(out LaserExportOptions options, out string? validationError)
    {
        validationError = ValidateLaserInputs(out options);
        return validationError is null;
    }

    public ObservableCollection<SelectableStockExportItem> SelectableStocks { get; }

    public bool HasSelectableStocks => SelectableStocks.Count > 0;

    public string OutputDirectory
    {
        get => _outputDirectory;
        set
        {
            if (SetProperty(ref _outputDirectory, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasOutputDirectory));
                OnPropertyChanged(nameof(CanExport));
                ExportCommand.RaiseCanExecuteChanged();
                OpenFolderCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasOutputDirectory => !string.IsNullOrWhiteSpace(OutputDirectory);

    public bool CanExport =>
        HasOutputDirectory
        && (!HasSelectableStocks || SelectableStocks.Any(s => s.IsSelected))
        && (!IsLaserSettingsVisible || LaserValidationError is null);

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

    /// <summary>True when the banner reports failed stocks, warnings, or a failed exchange.</summary>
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
        : (Loc.Current.Language == Loc.Turkish
            ? "Henüz dışa aktarım yapılmadı. İşin plan.json dosyasını içeren klasörü seçip dışa aktarın."
            : "No export yet. Choose the folder that holds the run's plan.json, then export.");

    private void ApplyInitialSettings(AppSettings? settings)
    {
        if (settings is null)
        {
            return;
        }

        _selectedExportFormat = NormalizeExportFormat(settings.ExportFormat);
        _selectedPostProcessor = NormalizePostProcessor(settings.LaserPostProcessor);
        _selectedKinematics = NormalizeKinematics(settings.LaserKinematics);
        _selectedRotaryAxis = NormalizeRotaryAxis(settings.LaserRotaryAxis);
        _feedRateMmPerMin = double.IsFinite(settings.LaserFeedRateMmPerMin) && settings.LaserFeedRateMmPerMin > 0
            ? settings.LaserFeedRateMmPerMin
            : LaserExportOptions.Default.FeedRateMmPerMin;
        _leadInLengthMm = double.IsFinite(settings.LaserLeadInLengthMm) && settings.LaserLeadInLengthMm >= 0
            ? settings.LaserLeadInLengthMm
            : LaserExportOptions.Default.LeadInLengthMm;
        _leadOutLengthMm = double.IsFinite(settings.LaserLeadOutLengthMm) && settings.LaserLeadOutLengthMm >= 0
            ? settings.LaserLeadOutLengthMm
            : LaserExportOptions.Default.LeadOutLengthMm;
        _pierceDelayMs = settings.LaserPierceDelayMs >= 0
            ? settings.LaserPierceDelayMs
            : LaserExportOptions.Default.PierceDelayMs;
        _zSafeMm = double.IsFinite(settings.LaserZSafeMm) && settings.LaserZSafeMm > 0
            ? settings.LaserZSafeMm
            : LaserExportOptions.Default.ZSafeMm;
        _maxBevelAngleDeg = double.IsFinite(settings.LaserMaxBevelAngleDeg)
            && settings.LaserMaxBevelAngleDeg >= 0
            && settings.LaserMaxBevelAngleDeg <= 89.0
                ? settings.LaserMaxBevelAngleDeg
                : LaserExportOptions.Default.MaxBevelAngleDeg;
        _emitToolpathJson = settings.LaserEmitToolpathJson;
    }

    private string? ValidateLaserInputs(out LaserExportOptions options)
    {
        bool tr = Loc.Current.Language == Loc.Turkish;

        bool feedOk = TryParseFiniteDouble(_feedRateText, out double feedRate);
        bool leadInOk = TryParseFiniteDouble(_leadInLengthText, out double leadIn);
        bool leadOutOk = TryParseFiniteDouble(_leadOutLengthText, out double leadOut);
        bool pierceOk = TryParseInt(_pierceDelayText, out int pierceDelay);
        bool zSafeOk = TryParseFiniteDouble(_zSafeText, out double zSafe);
        bool maxBevelOk = TryParseFiniteDouble(_maxBevelAngleText, out double maxBevel);

        LaserExportOptions.TryParsePostProcessor(_selectedPostProcessor, out PostProcessorKind post);
        LaserExportOptions.TryParseKinematics(_selectedKinematics, out LaserKinematicsMode kinematics);
        LaserExportOptions.TryParseRotaryAxis(_selectedRotaryAxis, out LaserRotaryAxis rotary);

        options = new LaserExportOptions(
            PostProcessor: post,
            Kinematics: kinematics,
            RotaryAxis: rotary,
            FeedRateMmPerMin: feedOk ? feedRate : double.NaN,
            LeadInLengthMm: leadInOk ? leadIn : double.NaN,
            LeadOutLengthMm: leadOutOk ? leadOut : double.NaN,
            PierceDelayMs: pierceOk ? pierceDelay : -1,
            ZSafeMm: zSafeOk ? zSafe : double.NaN,
            MaxBevelAngleDeg: maxBevelOk ? maxBevel : double.NaN,
            EmitToolpathJson: _emitToolpathJson);

        if (!feedOk || feedRate <= 0)
        {
            return tr
                ? "İlerleme hızı pozitif bir sayı olmalıdır (mm/dk)."
                : "Feedrate must be a positive number (mm/min).";
        }

        if (!leadInOk || leadIn < 0)
        {
            return tr
                ? "Giriş yolu (lead-in) sıfır veya pozitif olmalıdır (mm)."
                : "Lead-in length must be zero or positive (mm).";
        }

        if (!leadOutOk || leadOut < 0)
        {
            return tr
                ? "Çıkış yolu (lead-out) sıfır veya pozitif olmalıdır (mm)."
                : "Lead-out length must be zero or positive (mm).";
        }

        if (!pierceOk || pierceDelay < 0)
        {
            return tr
                ? "Delme gecikmesi negatif olmayan bir tam sayı olmalıdır (ms)."
                : "Pierce delay must be a non-negative whole number (ms).";
        }

        if (!zSafeOk || zSafe <= 0)
        {
            return tr
                ? "Güvenli Z yüksekliği pozitif bir sayı olmalıdır (mm)."
                : "Safe Z retract must be a positive number (mm).";
        }

        if (!maxBevelOk || maxBevel < 0 || maxBevel > 89.0)
        {
            return tr
                ? "Maksimum açılı kesim (bevel) açısı 0° ile 89° arasında olmalıdır."
                : "Max bevel angle must be between 0° and 89°.";
        }

        var errors = options.Validate();
        return errors.IsEmpty ? null : string.Join("; ", errors);
    }

    private void OnLaserNumericInputChanged()
    {
        OnPropertyChanged(nameof(LaserValidationError));
        OnPropertyChanged(nameof(HasLaserValidationError));
        OnPropertyChanged(nameof(CanExport));
        ExportCommand.RaiseCanExecuteChanged();
        NotifyPreferencesChanged();
    }

    private void NotifyPreferencesChanged()
    {
        if (_suppressPreferenceNotifications || _suppressSelectionReset || _onExportPreferencesChanged is null)
        {
            return;
        }

        if (TryBuildLaserOptions(out LaserExportOptions options, out _))
        {
            _onExportPreferencesChanged(_selectedExportFormat, options);
        }
    }

    private void PopulateSelectableStocks(HashSet<(string JobId, int Index)>? selectedKeys)
    {
        foreach (SelectableStockExportItem old in SelectableStocks)
        {
            old.SelectionChanged -= OnStockSelectionChanged;
        }

        SelectableStocks.Clear();
        if (_result is null)
        {
            return;
        }

        bool tr = Loc.Current.Language == Loc.Turkish;
        string stockWord = tr ? "Stok" : "Stock";
        foreach (JobReport job in _result.Jobs)
        {
            foreach (StockRow stock in job.Stocks)
            {
                double barLength = stock.StockLengthMm > 0 ? stock.StockLengthMm : _result.Settings.StockLengthMm;
                int partCount = stock.Placements.Length;
                string partWord = tr ? "parça" : (partCount == 1 ? "part" : "parts");
                string title = string.Create(CultureInfo.InvariantCulture, $"{stockWord} {stock.Index} · {job.JobId}");
                string meta = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{job.CrossSection} · {barLength:0.#} mm · {partCount} {partWord}");
                bool isSelected = selectedKeys is null || selectedKeys.Contains((job.JobId, stock.Index));
                var item = new SelectableStockExportItem(job.JobId, stock.Index, title, meta, isSelected);
                item.SelectionChanged += OnStockSelectionChanged;
                SelectableStocks.Add(item);
            }
        }
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        string savedFrame = _selectedFrameConvention;
        string savedFormat = _selectedExportFormat;
        string savedPost = _selectedPostProcessor;
        string savedKinematics = _selectedKinematics;
        string savedRotary = _selectedRotaryAxis;

        _suppressSelectionReset = true;
        try
        {
            _frameConventions = BuildFrameConventions();
            _exportFormats = BuildExportFormats();
            _postProcessors = BuildPostProcessors();
            _kinematicsOptions = BuildKinematicsOptions();
            _rotaryAxisOptions = BuildRotaryAxisOptions();

            OnPropertyChanged(nameof(FrameConventionOptions));
            OnPropertyChanged(nameof(ExportFormatOptions));
            OnPropertyChanged(nameof(PostProcessorOptions));
            OnPropertyChanged(nameof(KinematicsOptions));
            OnPropertyChanged(nameof(RotaryAxisOptions));
        }
        finally
        {
            _suppressSelectionReset = false;
        }

        _selectedFrameConvention = savedFrame;
        _selectedExportFormat = savedFormat;
        _selectedPostProcessor = savedPost;
        _selectedKinematics = savedKinematics;
        _selectedRotaryAxis = savedRotary;

        OnPropertyChanged(nameof(SelectedFrameConvention));
        OnPropertyChanged(nameof(SelectedExportFormat));
        OnPropertyChanged(nameof(SelectedPostProcessor));
        OnPropertyChanged(nameof(SelectedKinematics));
        OnPropertyChanged(nameof(SelectedRotaryAxis));
        OnPropertyChanged(nameof(IsLaserSettingsVisible));
        OnPropertyChanged(nameof(IsFiveAxisSelected));
        OnPropertyChanged(nameof(ExportButtonLabel));
        OnPropertyChanged(nameof(LaserValidationError));
        OnPropertyChanged(nameof(HasLaserValidationError));

        if (_result is not null)
        {
            RefreshSelectableStockDisplays();
        }

        if (_lastResponse is not null)
        {
            Apply(_lastResponse);
        }

        OnPropertyChanged(nameof(IdleText));
    }

    private void RefreshSelectableStockDisplays()
    {
        if (_result is null || SelectableStocks.Count == 0)
        {
            return;
        }

        bool tr = Loc.Current.Language == Loc.Turkish;
        string stockWord = tr ? "Stok" : "Stock";
        int itemIndex = 0;
        foreach (JobReport job in _result.Jobs)
        {
            foreach (StockRow stock in job.Stocks)
            {
                if (itemIndex >= SelectableStocks.Count)
                {
                    return;
                }

                double barLength = stock.StockLengthMm > 0 ? stock.StockLengthMm : _result.Settings.StockLengthMm;
                int partCount = stock.Placements.Length;
                string partWord = tr ? "parça" : (partCount == 1 ? "part" : "parts");
                string title = string.Create(CultureInfo.InvariantCulture, $"{stockWord} {stock.Index} · {job.JobId}");
                string meta = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{job.CrossSection} · {barLength:0.#} mm · {partCount} {partWord}");
                SelectableStocks[itemIndex].UpdateDisplay(title, meta);
                itemIndex++;
            }
        }
    }

    public AsyncRelayCommand ExportCommand { get; }

    public RelayCommand BrowseOutputCommand { get; }

    public RelayCommand OpenFolderCommand { get; }

    public RelayCommand SelectAllStocksCommand { get; }

    public RelayCommand SelectNoStocksCommand { get; }

    /// <summary>
    /// Raised after an export exchange returned a response (a partial failure still raises it: the
    /// stocks that were written have a mesh). The shell uses it to reload the 3D preview.
    /// </summary>
    public event EventHandler? Exported;

    public async Task ExportAsync()
    {
        if (!CanExport)
        {
            return;
        }

        LaserExportOptions? laserOptions = null;
        if (IsLaserSettingsVisible)
        {
            if (!TryBuildLaserOptions(out LaserExportOptions built, out string? validationError))
            {
                IsWarning = true;
                Banner = validationError ?? string.Empty;
                return;
            }

            laserOptions = built;
        }

        IsExporting = true;
        _lastResponse = null;
        Banner = string.Empty;
        Stocks = Array.Empty<ExportStockItem>();

        try
        {
            IReadOnlySet<(string JobId, int StockIndex)>? selectedStocks = BuildSelectedStocksFilter();
            ExportRunResult run = _laserConfiguredExporter is not null
                ? await _laserConfiguredExporter(
                    OutputDirectory,
                    SelectedFrameConvention,
                    selectedStocks,
                    SelectedExportFormat,
                    laserOptions,
                    CancellationToken.None).ConfigureAwait(true)
                : _configuredExporter is not null
                    ? await _configuredExporter(OutputDirectory, SelectedFrameConvention, selectedStocks, CancellationToken.None).ConfigureAwait(true)
                    : await _exporter(OutputDirectory, CancellationToken.None).ConfigureAwait(true);
            _lastResponse = run.Response;
            Apply(run.Response);
            Exported?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            IsWarning = true;
            Banner = Loc.Current.Language == Loc.Turkish
                ? "Dışa aktarım başarısız: " + ex.Message
                : "Export failed: " + ex.Message;
        }
        finally
        {
            IsExporting = false;
            OpenFolderCommand.RaiseCanExecuteChanged();
        }
    }

    private IReadOnlySet<(string JobId, int StockIndex)>? BuildSelectedStocksFilter()
    {
        if (SelectableStocks.Count == 0 || SelectableStocks.All(s => s.IsSelected))
        {
            return null;
        }

        var selected = new HashSet<(string JobId, int StockIndex)>();
        foreach (SelectableStockExportItem item in SelectableStocks)
        {
            if (item.IsSelected)
            {
                selected.Add((item.JobId, item.Index));
            }
        }

        return selected;
    }

    private void SelectAllStocks()
    {
        foreach (SelectableStockExportItem item in SelectableStocks)
        {
            item.IsSelected = true;
        }
    }

    private void SelectNoStocks()
    {
        foreach (SelectableStockExportItem item in SelectableStocks)
        {
            item.IsSelected = false;
        }
    }

    private void OnStockSelectionChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CanExport));
        ExportCommand.RaiseCanExecuteChanged();
    }

    private void Apply(ExportResponse response)
    {
        bool tr = Loc.Current.Language == Loc.Turkish;
        ExportStockItem[] items = response.Results
            .Select(r =>
            {
                bool written = string.Equals(r.Status, ExportProtocol.WrittenStatus, StringComparison.Ordinal);
                string detail = written
                    ? FormatWrittenDetail(r, tr)
                    : r.FailureReason ?? (tr ? "dışa aktarım neden belirtmeden başarısız oldu" : "export failed without a reason");
                string? metrics = written && r.ToolpathSummary is { } summary
                    ? FormatToolpathMetrics(summary, tr)
                    : null;
                string? warnings = FormatWarnings(r.Warnings, tr);

                return new ExportStockItem(
                    r.Index,
                    r.JobId,
                    written,
                    written ? (tr ? "Yazıldı" : "Written") : (tr ? "Başarısız" : "Failed"),
                    detail,
                    metrics,
                    warnings);
            })
            .ToArray();

        Stocks = items;

        int failed = items.Count(i => !i.Written);
        int warningCount = response.Results.Sum(r => r.Warnings?.Count(w => !string.IsNullOrWhiteSpace(w)) ?? 0);
        if (failed == 0)
        {
            IsWarning = warningCount > 0;
            if (warningCount > 0)
            {
                Banner = tr
                    ? string.Create(CultureInfo.InvariantCulture, $"{items.Length} stok boyunun tamamı yazıldı ({warningCount} uyarı).")
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"All {items.Length} stock bars written ({warningCount} {(warningCount == 1 ? "warning" : "warnings")}).");
            }
            else
            {
                Banner = tr
                    ? string.Create(CultureInfo.InvariantCulture, $"{items.Length} stok boyunun tamamı yazıldı.")
                    : string.Create(CultureInfo.InvariantCulture, $"All {items.Length} stock bars written.");
            }

            return;
        }

        int partsNotWritten = PartsInFailedStocks(response);
        IsWarning = true;
        Banner = partsNotWritten > 0
            ? (tr ? $"{partsNotWritten} parça yazılamadı" : $"{partsNotWritten} parts not written")
            : (tr ? $"{failed} stok boyu yazılamadı" : $"{failed} stock bars not written");
    }

    private static string FormatWrittenDetail(ExportStockResultDto r, bool tr)
    {
        var paths = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(r.Path))
        {
            paths.Add(r.Path);
        }

        if (!string.IsNullOrWhiteSpace(r.GCodePath))
        {
            paths.Add(r.GCodePath);
        }

        if (!string.IsNullOrWhiteSpace(r.ToolpathJsonPath))
        {
            paths.Add(r.ToolpathJsonPath);
        }

        string countPrefix = tr
            ? string.Create(CultureInfo.InvariantCulture, $"{r.PlacedCount} parça")
            : string.Create(CultureInfo.InvariantCulture, $"{r.PlacedCount} parts");

        return paths.Count > 0
            ? $"{countPrefix} · {string.Join(" · ", paths)}"
            : countPrefix;
    }

    private static string FormatToolpathMetrics(ExportToolpathSummaryDto summary, bool tr)
    {
        var parts = new List<string>(5)
        {
            tr
                ? string.Create(CultureInfo.InvariantCulture, $"{summary.ContourCount} kontur")
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{summary.ContourCount} {(summary.ContourCount == 1 ? "contour" : "contours")}"),
            tr
                ? string.Create(CultureInfo.InvariantCulture, $"{summary.PierceCount} delme")
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{summary.PierceCount} {(summary.PierceCount == 1 ? "pierce" : "pierces")}"),
        };

        if (double.IsFinite(summary.CutLengthMm))
        {
            parts.Add(tr
                ? string.Create(CultureInfo.InvariantCulture, $"kesim {summary.CutLengthMm:0.#} mm")
                : string.Create(CultureInfo.InvariantCulture, $"cut {summary.CutLengthMm:0.#} mm"));
        }

        if (summary.CommonCutSavedCount > 0)
        {
            parts.Add(tr
                ? string.Create(CultureInfo.InvariantCulture, $"{summary.CommonCutSavedCount} ortak kesim tasarrufu")
                : string.Create(CultureInfo.InvariantCulture, $"{summary.CommonCutSavedCount} common-cut saved"));
        }

        if (double.IsFinite(summary.EstimatedTimeSec))
        {
            parts.Add(tr
                ? string.Create(CultureInfo.InvariantCulture, $"~{summary.EstimatedTimeSec:0.#} sn")
                : string.Create(CultureInfo.InvariantCulture, $"~{summary.EstimatedTimeSec:0.#} s"));
        }

        return string.Join(" · ", parts);
    }

    private static string? FormatWarnings(string[]? warnings, bool tr)
    {
        if (warnings is null || warnings.Length == 0)
        {
            return null;
        }

        string[] nonEmpty = warnings
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Select(w => w.Trim())
            .ToArray();
        if (nonEmpty.Length == 0)
        {
            return null;
        }

        string prefix = tr
            ? (nonEmpty.Length == 1
                ? "Uyarı"
                : string.Create(CultureInfo.InvariantCulture, $"Uyarılar ({nonEmpty.Length})"))
            : (nonEmpty.Length == 1
                ? "Warning"
                : string.Create(CultureInfo.InvariantCulture, $"Warnings ({nonEmpty.Length})"));

        return $"{prefix}: {string.Join(" · ", nonEmpty)}";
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
            Banner = Loc.Current.Language == Loc.Turkish
                ? "Klasör açılamadı: " + ex.Message
                : "Could not open the folder: " + ex.Message;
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

    private static string NormalizeExportFormat(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return ExportProtocol.FormatStep;
        }

        string candidate = value.Trim().ToLowerInvariant();
        return ExportProtocol.IsKnownFormat(candidate) ? candidate : ExportProtocol.FormatStep;
    }

    private static string NormalizePostProcessor(string? value) =>
        LaserExportOptions.TryParsePostProcessor(value, out PostProcessorKind parsed)
            ? LaserExportOptions.ToKey(parsed)
            : LaserExportOptions.PostGenericIsoKey;

    private static string NormalizeKinematics(string? value) =>
        LaserExportOptions.TryParseKinematics(value, out LaserKinematicsMode parsed)
            ? LaserExportOptions.ToKey(parsed)
            : LaserExportOptions.Kinematics4AxisKey;

    private static string NormalizeRotaryAxis(string? value) =>
        LaserExportOptions.TryParseRotaryAxis(value, out LaserRotaryAxis parsed)
            ? LaserExportOptions.ToKey(parsed)
            : LaserExportOptions.RotaryAxisCKey;

    private static bool TryParseFiniteDouble(string? text, out double value)
    {
        if (!string.IsNullOrWhiteSpace(text)
            && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value))
        {
            return true;
        }

        value = double.NaN;
        return false;
    }

    private static bool TryParseInt(string? text, out int value)
    {
        if (!string.IsNullOrWhiteSpace(text)
            && int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        value = -1;
        return false;
    }

    private static string FormatNumber(double value) =>
        double.IsFinite(value)
            ? value.ToString("0.###", CultureInfo.InvariantCulture)
            : string.Empty;
}
