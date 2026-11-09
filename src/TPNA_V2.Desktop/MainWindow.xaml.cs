using System;
using System.Windows;
using Microsoft.Win32;
using TPNA_V2.Desktop.ViewModels;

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
        DataContext = new ShellViewModel(PickFolder, PickCuttingList);
    }

    private static string? PickFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder" };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private static string? PickCuttingList()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a cutting list",
            Filter = "Cutting list (*.csv)|*.csv|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
