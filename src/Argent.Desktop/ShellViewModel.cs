using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Argent.Application;
using Argent.Desktop.Localization;
using Argent.Desktop.Models;
using Argent.Desktop.Mvvm;
using Argent.Desktop.ViewModels;
using Argent.Domain;
using Argent.Domain.Toolpath;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop;

/// <summary>
/// Owns the current screen and the rail navigation. Screens are plain view models: MainWindow's
/// DataTemplates map each one to its view, so code-behind never builds screens itself.
/// </summary>
public sealed class ShellViewModel : ObservableObject
{
    private readonly Func<string?> _pickFolder;
    private readonly PrototypeRun _runner;
    private readonly Func<string, CancellationToken, Task<ExportRunResult>> _exportRun;
    private readonly Func<string, string, IReadOnlySet<(string JobId, int StockIndex)>?, CancellationToken, Task<ExportRunResult>>? _configuredExportRun;
    private readonly Func<string, string, IReadOnlySet<(string JobId, int StockIndex)>?, string, LaserExportOptions?, CancellationToken, Task<ExportRunResult>>? _laserConfiguredExportRun;
    private readonly Func<CancellationToken, Task> _generatePreview;
    private readonly Action? _showAbout;
    private readonly string? _settingsPath;
    private readonly string? _remnantsStorePath;
    private object _current;
    private ResultsViewModel _results;
    private ExportViewModel _export;
    private string? _lastPreviewDirectory;
    private string _exportFormat;
    private LaserExportOptions _laserExportOptions;

    public ShellViewModel(
        Func<string?> pickFolder,
        PrototypeRun? runner = null,
        Func<string, CancellationToken, Task<ExportRunResult>>? exportRun = null,
        string? settingsPath = null,
        Func<IReadOnlyList<PartImportRowSnapshot>, ImportPartsResult?>? importParts = null,
        Func<CancellationToken, Task>? generatePreview = null,
        string? remnantsStorePath = null,
        Action? showAbout = null,
        Func<string, string, IReadOnlySet<(string JobId, int StockIndex)>?, string, LaserExportOptions?, CancellationToken, Task<ExportRunResult>>? laserExportRun = null)
    {
        _pickFolder = pickFolder ?? throw new ArgumentNullException(nameof(pickFolder));
        _runner = runner ?? RunWithResolvedWorkerAsync;
        _exportRun = exportRun ?? ExportWithPreviewFlag;
        _configuredExportRun = exportRun is null && laserExportRun is null ? ExportWithOptionsAsync : null;
        _laserConfiguredExportRun = laserExportRun ?? (exportRun is null ? ExportWithLaserOptionsAsync : null);
        _generatePreview = generatePreview ?? GeneratePreviewOnDemandAsync;
        _showAbout = showAbout;
        _settingsPath = settingsPath;
        _remnantsStorePath = remnantsStorePath;

        AppSettings settings = _settingsPath is null
            ? AppSettingsStore.Load()
            : AppSettingsStore.LoadFrom(_settingsPath);
        _exportFormat = NormalizeExportFormat(settings.ExportFormat);
        _laserExportOptions = LaserOptionsFromSettings(settings);
        Loc.Current.Language = settings.Language;
        Setup = new SetupViewModel(
            pickFolder,
            settings,
            SaveSettings,
            importParts,
            remnantsStorePath: _remnantsStorePath);
        _results = CreateResults(null, null);
        _results.InspectStockIn3DRequested += OnInspectStockIn3DRequested;
        _results.RemnantsSaved += OnRemnantsSaved;
        Preview = CreatePreview();
        _export = CreateExport(null);
        _export.PropertyChanged += OnExportPropertyChanged;
        Setup.RunRequested += OnRunRequested;
        Setup.RunAndExportRequested += OnRunAndExportRequested;
        Setup.RecentJobLoaded += OnRecentJobLoaded;
        Setup.JobDocumentApplied += OnJobDocumentApplied;
        Setup.PropertyChanged += OnSetupPropertyChanged;
        _current = Setup;

        ShowSetupCommand = new RelayCommand(ShowSetup, CanNavigate);
        ShowResultsCommand = new RelayCommand(ShowResults, CanNavigate);
        ShowPreviewCommand = new RelayCommand(ShowPreview, CanNavigate);
        ShowExportCommand = new RelayCommand(ShowExport, CanNavigate);
        ToggleLanguageCommand = new RelayCommand(ToggleLanguage);
        ShowAboutCommand = new RelayCommand(ShowAbout);
    }

    /// <summary>Assembly version string (e.g. "v0.7.3") shared by the rail and the About dialog.</summary>
    public string AppVersion { get; } = ResolveVersion();

    /// <summary>Assembly version string rendered in the navigation rail (e.g. " · v0.7.3").</summary>
    public string AppVersionLabel => $" · {AppVersion}";

    internal static string ResolveVersion()
    {
        Version? version = typeof(ShellViewModel).Assembly.GetName().Version;
        return version is null
            ? "v0.7.3"
            : $"v{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }

    public SetupViewModel Setup { get; }

    public ResultsViewModel Results
    {
        get => _results;
        private set
        {
            if (ReferenceEquals(_results, value))
            {
                return;
            }

            _results.InspectStockIn3DRequested -= OnInspectStockIn3DRequested;
            _results.RemnantsSaved -= OnRemnantsSaved;
            _results = value;
            _results.InspectStockIn3DRequested += OnInspectStockIn3DRequested;
            _results.RemnantsSaved += OnRemnantsSaved;
            OnPropertyChanged();
        }
    }

    /// <summary>The 3D preview screen. It reads the export's payload folder on every refresh.</summary>
    public PreviewViewModel Preview { get; private set; }

    public ExportViewModel Export
    {
        get => _export;
        private set
        {
            if (ReferenceEquals(_export, value))
            {
                return;
            }

            _export.PropertyChanged -= OnExportPropertyChanged;
            _export = value;
            _export.PropertyChanged += OnExportPropertyChanged;
            OnPropertyChanged();
            RefreshNavigation();
        }
    }

    /// <summary>The active screen view model; the content control resolves its DataTemplate.</summary>
    public object Current
    {
        get => _current;
        private set
        {
            object? previous = _current;
            if (SetProperty(ref _current, value))
            {
                if (previous is RunViewModel oldRun && !ReferenceEquals(oldRun, value))
                {
                    oldRun.Completed -= OnRunCompleted;
                    oldRun.BackRequested -= OnBackRequested;
                    oldRun.PropertyChanged -= OnRunPropertyChanged;
                    oldRun.Dispose();
                }

                RefreshNavigation();
            }
        }
    }

    public bool IsSetupActive => ReferenceEquals(_current, Setup);

    public bool IsResultsActive => ReferenceEquals(_current, Results);

    public bool IsPreviewActive => ReferenceEquals(_current, Preview);

    public bool IsExportActive => ReferenceEquals(_current, Export);

    public RelayCommand ShowSetupCommand { get; }

    public RelayCommand ShowResultsCommand { get; }

    public RelayCommand ShowPreviewCommand { get; }

    public RelayCommand ShowExportCommand { get; }

    public RelayCommand ToggleLanguageCommand { get; }

    public RelayCommand ShowAboutCommand { get; }

    public string Language => Setup.Language;

    private bool CanNavigate() => !(Current is RunViewModel { IsRunning: true }) && !Export.IsExporting;

    private void OnExportPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ExportViewModel.IsExporting) or null)
        {
            RefreshNavigation();
        }
    }

    private void OnRunPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RunViewModel.IsRunning) or null)
        {
            RefreshNavigation();
        }
    }

    private void OnSetupPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SetupViewModel.OutputDirectory))
        {
            _lastPreviewDirectory = null;
            if (!Export.IsExporting && !string.Equals(Export.OutputDirectory, Setup.OutputDirectory, StringComparison.Ordinal))
            {
                Export.OutputDirectory = Setup.OutputDirectory;
            }
        }
    }

    private void OnJobDocumentApplied(object? sender, EventArgs e)
    {
        _lastPreviewDirectory = null;
        Results = CreateResults(null, Setup.OutputDirectory);
        Export = CreateExport(null);
        Preview.Refresh();
    }

    private void ToggleLanguage()
    {
        string next = Loc.Normalize(Setup.Language) == Loc.English ? Loc.Turkish : Loc.English;
        Setup.SetLanguage(next);
        Loc.Current.Language = next;
        OnPropertyChanged(nameof(Language));
    }

    private void ShowAbout() => _showAbout?.Invoke();

    private async void OnRunRequested(object? sender, PrototypeOptions options)
    {
        try
        {
            await StartRunAsync(options);
        }
        catch (Exception ex)
        {
            Trace.TraceError("Argent: unhandled exception in OnRunRequested: {0}", ex);
            Setup.IsRunning = false;
            RefreshNavigation();
        }
    }

    private async void OnRunAndExportRequested(object? sender, PrototypeOptions options)
    {
        try
        {
            await StartRunAndExportAsync(options);
        }
        catch (Exception ex)
        {
            Trace.TraceError("Argent: unhandled exception in OnRunAndExportRequested: {0}", ex);
            Setup.IsRunning = false;
            RefreshNavigation();
        }
    }

    internal async Task StartRunAndExportAsync(PrototypeOptions options)
    {
        bool succeeded = await StartRunAsync(options).ConfigureAwait(true);
        if (!succeeded)
        {
            return;
        }

        Current = Export;
        await Export.ExportAsync().ConfigureAwait(true);
    }

    private async Task<bool> StartRunAsync(PrototypeOptions options)
    {
        if (Current is RunViewModel { IsRunning: true } || Export.IsExporting)
        {
            return false;
        }

        Setup.IsRunning = true;
        var run = new RunViewModel(options, _runner);
        run.Completed += OnRunCompleted;
        run.BackRequested += OnBackRequested;
        run.PropertyChanged += OnRunPropertyChanged;
        Current = run;
        try
        {
            await run.RunAsync().ConfigureAwait(true);
            return run.Result is not null && !run.HasError && !run.IsCancelled;
        }
        finally
        {
            Setup.IsRunning = false;
            RefreshNavigation();
        }
    }

    private void OnRunCompleted(object? sender, PrototypeResult result)
    {
        Setup.IsRunning = false;
        string snapshotId = Guid.NewGuid().ToString("N");
        RecentJobSnapshotStore.Save(SettingsPath, snapshotId, result);
        Setup.RecordCompletedRun(result.TotalStocks, result, snapshotId);
        _lastPreviewDirectory = Setup.OutputDirectory;
        Results = CreateResults(result, Setup.OutputDirectory);
        Export = CreateExport(result);
        Preview.Refresh();
        Current = Results;
    }

    private void OnRecentJobLoaded(object? sender, RecentJob job)
    {
        if (!CanNavigate())
        {
            return;
        }

        PrototypeResult? loadedResult = RecentJobSnapshotStore.TryLoad(SettingsPath, job.SnapshotId);
        if (loadedResult is null)
        {
            string candidateOutputDir = !string.IsNullOrWhiteSpace(job.Job?.OutputDirectory)
                ? job.Job.OutputDirectory
                : Setup.OutputDirectory;
            if (!string.IsNullOrWhiteSpace(candidateOutputDir))
            {
                PrototypeResult? fromPlan = RecentJobSnapshotStore.TryLoadFromPlanJson(
                    Path.Combine(candidateOutputDir, "plan.json"));
                if (fromPlan is not null && RecentJobSnapshotStore.MatchesRecentJob(fromPlan, job))
                {
                    loadedResult = fromPlan;
                    if (job.Job is null)
                    {
                        JobDocument fallbackDoc = RecentJobSnapshotStore.BuildFallbackJobDocument(
                            fromPlan,
                            job.PartsDirectory,
                            candidateOutputDir,
                            Setup.CurrentSettingsSnapshot());
                        Setup.ApplyJobDocument(fallbackDoc);
                        SaveSettings(Setup.CurrentSettingsSnapshot());
                    }
                }
            }
        }

        if (loadedResult is null)
        {
            return;
        }

        string outputDir = Setup.OutputDirectory;
        SyncLoadedRunOutputs(
            loadedResult,
            outputDir,
            Setup.CutAngleDisplay,
            MaterialEstimator.Estimate(loadedResult, Setup.MaterialSpec));
        _lastPreviewDirectory = outputDir;
        Results = CreateResults(loadedResult, outputDir);
        Export = CreateExport(loadedResult);
        Preview.Refresh();
        Current = Results;
    }

    private static void SyncLoadedRunOutputs(
        PrototypeResult result,
        string? outputDirectory,
        CutAngleDisplayMode angleMode = CutAngleDisplayMode.NormalVsAxis,
        MaterialEstimate? estimate = null)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory) || !Directory.Exists(outputDirectory))
        {
            return;
        }

        try
        {
            string previewPath = Path.Combine(outputDirectory, PreviewMeshFormat.FileName);
            PreviewMeshLoad existingMesh = PreviewMeshJson.Read(previewPath);
            bool keepPreview = existingMesh.IsAvailable
                && existingMesh.File is not null
                && PreviewViewModel.Matches(result, existingMesh.File);

            if (keepPreview)
            {
                ReportWriter.Write(result, outputDirectory);
                HtmlReportWriter.Write(result, outputDirectory, angleMode, estimate);
                LabelsReportWriter.Write(result, outputDirectory, angleMode);
                CsvReportWriter.WriteAll(result, outputDirectory, angleMode, estimate);
            }
            else
            {
                WriteRunOutputs(result, outputDirectory, angleMode, estimate);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort sync; Results and Export continue to function in memory.
        }
    }

    private void OnRemnantsSaved(object? sender, EventArgs e)
    {
        Setup.RefreshRemnants();
    }

    private void OnBackRequested(object? sender, EventArgs e)
    {
        Setup.IsRunning = false;
        Current = Setup;
    }

    private void ShowSetup()
    {
        Setup.IsRunning = false;
        Current = Setup;
    }

    private void ShowResults()
    {
        Setup.IsRunning = false;
        Current = Results;
    }

    private void ShowExport()
    {
        Setup.IsRunning = false;
        Current = Export;
    }

    /// <summary>
    /// Shows the 3D preview, reloading the payload first: the operator may have exported from the
    /// Export screen since the last look, and a stale picture is worse than an honest "unavailable".
    /// When a completed run has no matching preview mesh yet, kicks off on-demand generation so
    /// switching to 3D preview after a new nest shows the new nest automatically.
    /// </summary>
    private void ShowPreview()
    {
        Setup.IsRunning = false;
        Preview.Refresh();
        Current = Preview;
        if (!Preview.HasScene && Preview.CanGeneratePreview)
        {
            _ = Preview.GeneratePreviewCommand.ExecuteAsync();
        }
    }

    private async void OnInspectStockIn3DRequested(object? sender, (string JobId, int StockIndex) target)
    {
        try
        {
            await InspectStockIn3DAsync(target.JobId, target.StockIndex);
        }
        catch (Exception ex)
        {
            Trace.TraceError("Argent: unhandled exception in OnInspectStockIn3DRequested: {0}", ex);
        }
    }

    internal async Task InspectStockIn3DAsync(string jobId, int stockIndex)
    {
        if (!CanNavigate())
        {
            return;
        }

        Setup.IsRunning = false;
        Preview.Refresh();
        Current = Preview;

        if (!Preview.HasScene && Preview.CanGeneratePreview)
        {
            await Preview.GeneratePreviewCommand.ExecuteAsync().ConfigureAwait(true);
        }

        Preview.SelectStock(jobId, stockIndex);
    }

    /// <summary>
    /// Default runner: resolves the worker inside the run so a missing worker surfaces on the run
    /// screen instead of crashing the shell before a job even starts. Writes plan.json, report.md,
    /// report.html, labels.html, and cutlist/purchasing CSVs using the user's active display preferences.
    /// </summary>
    private async Task<PrototypeResult> RunWithResolvedWorkerAsync(
        PrototypeOptions options,
        CancellationToken cancellationToken,
        IProgress<RunProgress>? progress)
    {
        CutAngleDisplayMode angleMode = Setup.CutAngleDisplay;
        MaterialSpec materialSpec = Setup.MaterialSpec;
        PrototypeOptions resolved = options with
        {
            WorkerPath = string.IsNullOrWhiteSpace(options.WorkerPath)
                ? WorkerPathResolver.Resolve(null)
                : options.WorkerPath,
        };
        PrototypeResult result = await PrototypeRunner.RunAsync(resolved, cancellationToken, progress).ConfigureAwait(false);
        MaterialEstimate estimate = MaterialEstimator.Estimate(result, materialSpec);
        WriteRunOutputs(result, options.OutputDirectory, angleMode, estimate);
        return result;
    }

    /// <summary>Writes the run's deliverables (plan.json, report.md, report.html, labels.html, cutlist.csv) to disk.</summary>
    internal static void WriteRunOutputs(
        PrototypeResult result,
        string outputDirectory,
        CutAngleDisplayMode angleMode = CutAngleDisplayMode.NormalVsAxis,
        MaterialEstimate? estimate = null)
    {
        ReportWriter.Write(result, outputDirectory);
        HtmlReportWriter.Write(result, outputDirectory, angleMode, estimate);
        LabelsReportWriter.Write(result, outputDirectory, angleMode);
        CsvReportWriter.WriteAll(result, outputDirectory, angleMode, estimate);

        // Remove any preview.json left behind by an earlier nest in this output folder so the 3D
        // preview never displays geometry from a previous run.
        try
        {
            string stalePreviewPath = Path.Combine(outputDirectory, PreviewMeshFormat.FileName);
            if (File.Exists(stalePreviewPath))
            {
                File.Delete(stalePreviewPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup; PreviewViewModel.Matches also rejects mismatched payloads.
        }
    }

    /// <summary>
    /// The export screen exports the last run from its own output folder: the run writes
    /// plan.json there, and the stock STEP files land beside it. The 3D preview switch is read at
    /// export time, so turning it on and pressing Export is enough to get a mesh.
    /// </summary>
    private Task<ExportRunResult> ExportWithPreviewFlag(
        string outputDirectory,
        CancellationToken cancellationToken) =>
        ExportWithOptionsAsync(outputDirectory, ExportProtocol.FramePlusXStart, selectedStocks: null, cancellationToken);

    private Task<ExportRunResult> ExportWithOptionsAsync(
        string outputDirectory,
        string frameConvention,
        IReadOnlySet<(string JobId, int StockIndex)>? selectedStocks,
        CancellationToken cancellationToken) =>
        ExportWithLaserOptionsAsync(
            outputDirectory,
            frameConvention,
            selectedStocks,
            ExportProtocol.FormatStep,
            laserOptions: null,
            cancellationToken);

    private async Task<ExportRunResult> ExportWithLaserOptionsAsync(
        string outputDirectory,
        string frameConvention,
        IReadOnlySet<(string JobId, int StockIndex)>? selectedStocks,
        string exportFormat,
        LaserExportOptions? laserOptions,
        CancellationToken cancellationToken)
    {
        string planPath = ResolveExportPlanPath(outputDirectory, Results.Result, Setup.OutputDirectory);
        ExportRunResult exported = await ExportService.RunAsync(
            planPath,
            outputDirectory,
            WorkerPathResolver.Resolve(null),
            TimeSpan.FromMinutes(10),
            cancellationToken,
            emitPreviewMesh: Setup.PreviewMesh,
            frameConvention: frameConvention,
            selectedStocks: selectedStocks,
            exportFormat: exportFormat,
            laserOptions: laserOptions).ConfigureAwait(false);

        if (Setup.PreviewMesh)
        {
            _lastPreviewDirectory = outputDirectory;
        }

        return exported;
    }

    internal static string ResolveExportPlanPath(
        string outputDirectory,
        PrototypeResult? currentResult,
        string? setupOutputDirectory)
    {
        string targetPlanPath = Path.Combine(outputDirectory, "plan.json");
        if (File.Exists(targetPlanPath))
        {
            if (currentResult is null || RecentJobSnapshotStore.MatchesResult(targetPlanPath, currentResult))
            {
                return targetPlanPath;
            }

            WriteRunOutputs(currentResult, outputDirectory);
            return targetPlanPath;
        }

        if (currentResult is not null)
        {
            WriteRunOutputs(currentResult, outputDirectory);
            return targetPlanPath;
        }

        if (!string.IsNullOrWhiteSpace(setupOutputDirectory))
        {
            string setupPlanPath = Path.Combine(setupOutputDirectory, "plan.json");
            if (File.Exists(setupPlanPath))
            {
                return setupPlanPath;
            }
        }

        return targetPlanPath;
    }

    private async Task GeneratePreviewOnDemandAsync(CancellationToken cancellationToken)
    {
        string outputDirectory = Setup.OutputDirectory;
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new InvalidOperationException("No output folder is set.");
        }

        string planPath = Path.Combine(outputDirectory, "plan.json");
        if (Results.Result is not null
            && (!File.Exists(planPath) || !RecentJobSnapshotStore.MatchesResult(planPath, Results.Result)))
        {
            WriteRunOutputs(Results.Result, outputDirectory);
        }

        await ExportService.RunAsync(
            planPath,
            outputDirectory,
            WorkerPathResolver.Resolve(null),
            TimeSpan.FromMinutes(10),
            cancellationToken,
            emitPreviewMesh: true).ConfigureAwait(false);

        _lastPreviewDirectory = outputDirectory;
    }

    /// <summary>
    /// The preview reads <c>&lt;output folder&gt;/preview.json</c> at refresh time — never a copy
    /// held in memory — so what it draws is what the export actually wrote, and a missing file is
    /// reported rather than replaced by the last picture.
    /// </summary>
    private PreviewViewModel CreatePreview() => new(
        () => PreviewMeshJson.Read(ResolvePreviewMeshPath()),
        () => Results.Result,
        _generatePreview);

    private string ResolvePreviewMeshPath()
    {
        if (!string.IsNullOrWhiteSpace(_lastPreviewDirectory))
        {
            string lastPath = Path.Combine(_lastPreviewDirectory, PreviewMeshFormat.FileName);
            if (File.Exists(lastPath))
            {
                return lastPath;
            }
        }

        return Path.Combine(Setup.OutputDirectory, PreviewMeshFormat.FileName);
    }

    private ResultsViewModel CreateResults(PrototypeResult? result, string? outputDirectory) => new(
        result,
        outputDirectory: outputDirectory,
        remnantsStorePath: _remnantsStorePath,
        initialAngleDisplayMode: Setup.CutAngleDisplay,
        initialMaterialSpec: Setup.MaterialSpec,
        onPreferencesChanged: Setup.UpdateResultsPreferences);

    private ExportViewModel CreateExport(PrototypeResult? result)
    {
        string? previousFrame = _export?.SelectedFrameConvention;
        var export = new ExportViewModel(
            _exportRun,
            Setup.OutputDirectory,
            result,
            pickFolder: _pickFolder,
            configuredExporter: _configuredExportRun,
            laserConfiguredExporter: _laserConfiguredExportRun,
            initialSettings: WithExportPreferences(new AppSettings()),
            onExportPreferencesChanged: OnExportPreferencesChanged);
        if (!string.IsNullOrWhiteSpace(previousFrame))
        {
            export.SelectedFrameConvention = previousFrame;
        }

        export.Exported += (_, _) => Preview.Refresh();
        return export;
    }

    private void OnExportPreferencesChanged(string exportFormat, LaserExportOptions laserOptions)
    {
        _exportFormat = NormalizeExportFormat(exportFormat);
        _laserExportOptions = laserOptions;
        SaveSettings(Setup.CurrentSettingsSnapshot());
    }

    private AppSettings WithExportPreferences(AppSettings settings) => settings with
    {
        ExportFormat = _exportFormat,
        LaserPostProcessor = LaserExportOptions.ToKey(_laserExportOptions.PostProcessor),
        LaserKinematics = LaserExportOptions.ToKey(_laserExportOptions.Kinematics),
        LaserRotaryAxis = LaserExportOptions.ToKey(_laserExportOptions.RotaryAxis),
        LaserFeedRateMmPerMin = _laserExportOptions.FeedRateMmPerMin,
        LaserLeadInLengthMm = _laserExportOptions.LeadInLengthMm,
        LaserLeadOutLengthMm = _laserExportOptions.LeadOutLengthMm,
        LaserPierceDelayMs = _laserExportOptions.PierceDelayMs,
        LaserZSafeMm = _laserExportOptions.ZSafeMm,
        LaserMaxBevelAngleDeg = _laserExportOptions.MaxBevelAngleDeg,
        LaserEmitToolpathJson = _laserExportOptions.EmitToolpathJson,
    };

    private static string NormalizeExportFormat(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            return ExportProtocol.FormatStep;
        }

        string normalized = format.Trim().ToLowerInvariant();
        return ExportProtocol.IsKnownFormat(normalized) ? normalized : ExportProtocol.FormatStep;
    }

    private static LaserExportOptions LaserOptionsFromSettings(AppSettings settings)
    {
        LaserExportOptions.TryParsePostProcessor(settings.LaserPostProcessor, out PostProcessorKind post);
        LaserExportOptions.TryParseKinematics(settings.LaserKinematics, out LaserKinematicsMode kin);
        LaserExportOptions.TryParseRotaryAxis(settings.LaserRotaryAxis, out LaserRotaryAxis rotary);

        return new LaserExportOptions(
            PostProcessor: post,
            Kinematics: kin,
            RotaryAxis: rotary,
            FeedRateMmPerMin: double.IsFinite(settings.LaserFeedRateMmPerMin) && settings.LaserFeedRateMmPerMin > 0
                ? settings.LaserFeedRateMmPerMin
                : LaserExportOptions.Default.FeedRateMmPerMin,
            LeadInLengthMm: double.IsFinite(settings.LaserLeadInLengthMm) && settings.LaserLeadInLengthMm >= 0
                ? settings.LaserLeadInLengthMm
                : LaserExportOptions.Default.LeadInLengthMm,
            LeadOutLengthMm: double.IsFinite(settings.LaserLeadOutLengthMm) && settings.LaserLeadOutLengthMm >= 0
                ? settings.LaserLeadOutLengthMm
                : LaserExportOptions.Default.LeadOutLengthMm,
            PierceDelayMs: settings.LaserPierceDelayMs >= 0
                ? settings.LaserPierceDelayMs
                : LaserExportOptions.Default.PierceDelayMs,
            ZSafeMm: double.IsFinite(settings.LaserZSafeMm) && settings.LaserZSafeMm > 0
                ? settings.LaserZSafeMm
                : LaserExportOptions.Default.ZSafeMm,
            MaxBevelAngleDeg: double.IsFinite(settings.LaserMaxBevelAngleDeg)
                && settings.LaserMaxBevelAngleDeg >= 0
                && settings.LaserMaxBevelAngleDeg <= 89.0
                    ? settings.LaserMaxBevelAngleDeg
                    : LaserExportOptions.Default.MaxBevelAngleDeg,
            EmitToolpathJson: settings.LaserEmitToolpathJson);
    }

    /// <summary>The settings file this shell remembers through; null means the machine default.</summary>
    private string SettingsPath => _settingsPath ?? AppSettings.FilePath;

    private void SaveSettings(AppSettings settings) =>
        AppSettingsStore.SaveTo(SettingsPath, WithExportPreferences(settings));

    private void RefreshNavigation()
    {
        OnPropertyChanged(nameof(IsSetupActive));
        OnPropertyChanged(nameof(IsResultsActive));
        OnPropertyChanged(nameof(IsPreviewActive));
        OnPropertyChanged(nameof(IsExportActive));
        ShowSetupCommand.RaiseCanExecuteChanged();
        ShowResultsCommand.RaiseCanExecuteChanged();
        ShowPreviewCommand.RaiseCanExecuteChanged();
        ShowExportCommand.RaiseCanExecuteChanged();
    }
}
