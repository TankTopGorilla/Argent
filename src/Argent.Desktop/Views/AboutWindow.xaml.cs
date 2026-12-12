using System;
using System.Windows;
using Argent.Desktop.ViewModels;

namespace Argent.Desktop.Views;

/// <summary>Compact modal dialog showing version, developer contact links, and license notices.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
        : this(new AboutViewModel())
    {
    }

    public AboutWindow(AboutViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
