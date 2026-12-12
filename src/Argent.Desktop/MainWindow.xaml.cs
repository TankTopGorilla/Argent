using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using Argent.Application;
using Argent.Desktop.Models;
using Argent.Desktop.ViewModels;
using Argent.Desktop.Views;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop;

/// <summary>
/// Shell window: a nav rail plus the active screen. Dialogs are wrapped here and passed to the
/// view model as delegates, so every screen stays testable without a window.
/// </summary>
public partial class MainWindow : Window
{
    private readonly ShellViewModel _shell;
    private string? _initialJobLoadError;

    public MainWindow()
        : this(initialJobPath: null)
    {
    }

    public MainWindow(string? initialJobPath)
    {
        InitializeComponent();
        _shell = new ShellViewModel(PickFolder, importParts: ShowImportDialog, showAbout: ShowAboutDialog);
        _shell.Setup.SaveJobRequested += (_, _) => SaveJobFile(_shell.Setup);
        _shell.Setup.OpenJobRequested += (_, _) => OpenJobFile(_shell.Setup);
        _shell.Setup.RefreshJobFileCommands();
        if (!string.IsNullOrWhiteSpace(initialJobPath) && System.IO.File.Exists(initialJobPath))
        {
            try
            {
                _shell.Setup.ApplyJobDocument(JobFileStore.Load(initialJobPath));
            }
            catch (Exception ex)
            {
                // Keep window usable even if a double-clicked job file is corrupt, and report it once Loaded.
                _initialJobLoadError = $"Could not open job file '{Path.GetFileName(initialJobPath)}':\n{ex.Message}";
            }
        }

        Loaded += OnWindowLoaded;
        DataContext = _shell;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_initialJobLoadError))
        {
            string message = _initialJobLoadError;
            _initialJobLoadError = null;
            MessageBox.Show(
                this,
                message,
                "Open job",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private static string? PickFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder" };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private ImportPartsResult? ShowImportDialog(IReadOnlyList<PartImportRowSnapshot> existingRows)
    {
        using var viewModel = new ImportPartsViewModel(
            PickPartFiles,
            RecognizePartsAsync,
            PreviewPartAsync,
            SynchronizationContext.Current,
            existingRows,
            pickFolder: PickFolder,
            importBomQuantities: PickBomQuantities,
            splitAssembly: SplitAssemblyAsync,
            initialAssemblyMultiplier: _shell.Setup.AssemblyMultiplier);

        var window = new ImportPartsWindow(viewModel)
        {
            Owner = IsLoaded ? this : null,
        };

        return window.ShowDialog() == true ? viewModel.Result : null;
    }

    private void ShowAboutDialog()
    {
        var window = new AboutWindow(new AboutViewModel(_shell.AppVersion))
        {
            Owner = IsLoaded ? this : null,
        };

        window.ShowDialog();
    }

    private IReadOnlyDictionary<string, int>? PickBomQuantities()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import BOM / cutting list quantities",
            Multiselect = false,
            Filter = "BOM / CSV files (*.csv;*.tsv;*.txt)|*.csv;*.tsv;*.txt|All files (*.*)|*.*",
        };

        if (dialog.ShowDialog() != true)
        {
            return null;
        }

        try
        {
            BomTable table = BomQuantityImporter.Load(dialog.FileName);
            return table.QuantitiesByStem;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Could not read BOM file:\n{ex.Message}",
                "Import BOM",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return null;
        }
    }

    private void SaveJobFile(SetupViewModel setup)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save Argent job",
            Filter = "Argent job files (*.argent)|*.argent|JSON files (*.json)|*.json",
            DefaultExt = ".argent",
            FileName = "job.argent",
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            JobFileStore.Save(dialog.FileName, setup.ToJobDocument());
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Could not save job file:\n{ex.Message}",
                "Save job",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void OpenJobFile(SetupViewModel setup)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open Argent job",
            Filter = "Argent job files (*.argent;*.tpna)|*.argent;*.tpna|Legacy TPNA job files (*.tpna)|*.tpna|JSON files (*.json)|*.json|All files (*.*)|*.*",
            Multiselect = false,
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            JobDocument document = JobFileStore.Load(dialog.FileName);
            setup.ApplyJobDocument(document);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Could not open job file:\n{ex.Message}",
                "Open job",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private static IReadOnlyList<string>? PickPartFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select CAD part files",
            Multiselect = true,
            Filter = "CAD parts (*.step;*.stp;*.iges;*.igs)|*.step;*.stp;*.iges;*.igs|" +
                     "STEP files (*.step;*.stp)|*.step;*.stp|" +
                     "IGES files (*.iges;*.igs)|*.iges;*.igs|" +
                     "All files (*.*)|*.*",
        };

        return dialog.ShowDialog() == true ? dialog.FileNames : null;
    }

    private static async Task<IReadOnlyList<PartRecognitionInfo>> RecognizePartsAsync(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken)
    {
        string workerPath = WorkerPathResolver.Resolve(null);
        return await PartInspectionService.InspectBatchAsync(
            paths,
            workerPath,
            TimeSpan.FromMinutes(2),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<PartPreviewOutcome> PreviewPartAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        string workerPath;
        try
        {
            workerPath = WorkerPathResolver.Resolve(null);
        }
        catch (Exception ex)
        {
            return PartPreviewOutcome.Unavailable(ex.Message);
        }

        var previewer = new IsolatedPartPreviewer(new PartPreviewOptions
        {
            WorkerPath = workerPath,
            Timeout = TimeSpan.FromSeconds(30),
        });

        return await previewer.PreviewAsync(filePath, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<AssemblySplitResponse?> SplitAssemblyAsync(CancellationToken cancellationToken)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select multi-body STEP or IGES assembly to split",
            Multiselect = false,
            Filter = "CAD assemblies (*.step;*.stp;*.iges;*.igs)|*.step;*.stp;*.iges;*.igs|" +
                     "STEP files (*.step;*.stp)|*.step;*.stp|" +
                     "IGES files (*.iges;*.igs)|*.iges;*.igs|" +
                     "All files (*.*)|*.*",
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return null;
        }

        string file = dialog.FileName;
        string outputDirectory = Path.Combine(
            Path.GetDirectoryName(file)!,
            Path.GetFileNameWithoutExtension(file) + "_split");

        string workerPath;
        try
        {
            workerPath = WorkerPathResolver.Resolve(null);
        }
        catch (Exception ex)
        {
            return new AssemblySplitResponse(
                AssemblySplitProtocol.ProtocolVersion,
                Guid.NewGuid().ToString("N"),
                Succeeded: false,
                TotalSolids: 0,
                Parts: Array.Empty<SplitPartDto>(),
                FailureReason: ex.Message);
        }

        var splitter = new IsolatedAssemblySplitter(new AssemblySplitOptions
        {
            WorkerPath = workerPath,
            Timeout = TimeSpan.FromMinutes(5),
        });

        return await splitter.SplitAsync(file, outputDirectory, cancellationToken).ConfigureAwait(false);
    }
}
