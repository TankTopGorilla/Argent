using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Models;
using TPNA_V2.Desktop.ViewModels;
using TPNA_V2.Desktop.Views;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Desktop;

/// <summary>
/// Shell window: a nav rail plus the active screen. Dialogs are wrapped here and passed to the
/// view model as delegates, so every screen stays testable without a window.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new ShellViewModel(PickFolder, importParts: ShowImportDialog);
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
            existingRows);

        var window = new ImportPartsWindow(viewModel)
        {
            Owner = IsLoaded ? this : null,
        };

        return window.ShowDialog() == true ? viewModel.Result : null;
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
}
