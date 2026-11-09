using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Mvvm;
using TPNA_V2.Desktop.ViewModels;

namespace TPNA_V2.Desktop;

/// <summary>
/// Owns the current screen and the rail navigation. Screens are plain view models: MainWindow's
/// DataTemplates map each one to its view, so code-behind never builds screens itself.
/// </summary>
public sealed class ShellViewModel : ObservableObject
{
    private readonly PrototypeRun _runner;
    private readonly Func<string, CancellationToken, Task<ExportRunResult>> _exportRun;
    private readonly string? _settingsPath;
    private object _current;
    private ExportViewModel _export;

    public ShellViewModel(
        Func<string?> pickFolder,
        Func<string?> pickCuttingList,
        PrototypeRun? runner = null,
        Func<string, CancellationToken, Task<ExportRunResult>>? exportRun = null,
        string? settingsPath = null)
    {
        _runner = runner ?? RunWithResolvedWorker;
        _exportRun = exportRun ?? RunExportWithResolvedWorker;
        _settingsPath = settingsPath;

        AppSettings settings = AppSettingsStore.LoadFrom(SettingsPath);
        Setup = new SetupViewModel(pickFolder, pickCuttingList, settings, SaveSettings);
        Results = new ResultsViewModel(null);
        _export = CreateExport(null);
        Setup.RunRequested += OnRunRequested;
        _current = Setup;

        ShowSetupCommand = new RelayCommand(ShowSetup, CanNavigate);
        ShowResultsCommand = new RelayCommand(() => Current = Results, CanNavigate);
        ShowExportCommand = new RelayCommand(() => Current = Export, CanNavigate);
    }

    public SetupViewModel Setup { get; }

    public ResultsViewModel Results { get; private set; }

    public ExportViewModel Export
    {
        get => _export;
        private set => SetProperty(ref _export, value);
    }

    /// <summary>The active screen view model; the content control resolves its DataTemplate.</summary>
    public object Current
    {
        get => _current;
        private set
        {
            if (SetProperty(ref _current, value))
            {
                RefreshNavigation();
            }
        }
    }

    public RelayCommand ShowSetupCommand { get; }

    public RelayCommand ShowResultsCommand { get; }

    public RelayCommand ShowExportCommand { get; }

    private bool CanNavigate() => !(Current is RunViewModel { IsRunning: true });

    private async void OnRunRequested(object? sender, PrototypeOptions options)
    {
        await StartRunAsync(options);
    }

    private async Task StartRunAsync(PrototypeOptions options)
    {
        if (Current is RunViewModel { IsRunning: true })
        {
            return;
        }

        Setup.IsRunning = true;
        var run = new RunViewModel(options, _runner);
        run.Completed += OnRunCompleted;
        run.BackRequested += OnBackRequested;
        Current = run;
        await run.RunAsync();
    }

    private void OnRunCompleted(object? sender, PrototypeResult result)
    {
        Setup.IsRunning = false;
        Setup.RecordCompletedRun(result.TotalStocks);
        Results = new ResultsViewModel(result);
        Export = CreateExport(result);
        Current = Results;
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

    /// <summary>
    /// Default runner: resolves the worker inside the run so a missing worker surfaces on the run
    /// screen instead of crashing the shell before a job even starts.
    /// </summary>
    private static async Task<PrototypeResult> RunWithResolvedWorker(
        PrototypeOptions options,
        CancellationToken cancellationToken,
        IProgress<RunProgress>? progress)
    {
        PrototypeOptions resolved = options with
        {
            WorkerPath = string.IsNullOrWhiteSpace(options.WorkerPath)
                ? WorkerPathResolver.Resolve(null)
                : options.WorkerPath,
        };
        return await PrototypeRunner.RunAsync(resolved, cancellationToken, progress).ConfigureAwait(false);
    }

    /// <summary>
    /// The export screen exports the last run from its own output folder: the run writes
    /// plan.json there, and the stock STEP files land beside it.
    /// </summary>
    private static async Task<ExportRunResult> RunExportWithResolvedWorker(
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        string planPath = Path.Combine(outputDirectory, "plan.json");
        return await ExportService.RunAsync(
            planPath,
            outputDirectory,
            WorkerPathResolver.Resolve(null),
            TimeSpan.FromMinutes(10),
            cancellationToken).ConfigureAwait(false);
    }

    private ExportViewModel CreateExport(PrototypeResult? result) =>
        new(_exportRun, Setup.OutputDirectory, result);

    /// <summary>The settings file this shell remembers through; null means the machine default.</summary>
    private string SettingsPath => _settingsPath ?? AppSettings.FilePath;

    private void SaveSettings(AppSettings settings) => AppSettingsStore.SaveTo(SettingsPath, settings);

    private void RefreshNavigation()
    {
        ShowSetupCommand.RaiseCanExecuteChanged();
        ShowResultsCommand.RaiseCanExecuteChanged();
        ShowExportCommand.RaiseCanExecuteChanged();
    }
}
