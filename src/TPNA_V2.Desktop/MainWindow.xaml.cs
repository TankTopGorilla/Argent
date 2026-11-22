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
        DataContext = new ShellViewModel(PickFolder);
    }

    private static string? PickFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder" };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
