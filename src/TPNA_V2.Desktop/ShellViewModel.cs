using System;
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
    private object _current;

    public ShellViewModel(Func<string?> pickFolder, Func<string?> pickCuttingList)
    {
        Setup = new SetupViewModel(
            pickFolder,
            pickCuttingList,
            AppSettingsStore.Load(),
            () => WorkerPathResolver.Resolve(null));
        Results = new ResultsViewModel(null);
        Export = new ExportViewModel();
        _current = Setup;

        ShowSetupCommand = new RelayCommand(() => Current = Setup, CanNavigate);
        ShowResultsCommand = new RelayCommand(() => Current = Results, CanNavigate);
        ShowExportCommand = new RelayCommand(() => Current = Export, CanNavigate);
    }

    public SetupViewModel Setup { get; }

    public ResultsViewModel Results { get; private set; }

    public ExportViewModel Export { get; }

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

    private bool CanNavigate() => true;

    private void RefreshNavigation()
    {
        ShowSetupCommand.RaiseCanExecuteChanged();
        ShowResultsCommand.RaiseCanExecuteChanged();
        ShowExportCommand.RaiseCanExecuteChanged();
    }
}
