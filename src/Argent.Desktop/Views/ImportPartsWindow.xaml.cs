using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Argent.Desktop.Controls;
using Argent.Desktop.ViewModels;

namespace Argent.Desktop.Views;

/// <summary>
/// Modal Import Parts dialog. Code-behind stays thin: it bridges double-click/Enter/Esc/LostFocus
/// inline editing, Delete-key row removal, viewport camera reset, and closing with DialogResult.
/// </summary>
public partial class ImportPartsWindow : Window
{
    private readonly ImportPartsViewModel _viewModel;

    public ImportPartsWindow(ImportPartsViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = _viewModel;

        _viewModel.CloseRequested += OnCloseRequested;
        _viewModel.ResetPreviewRequested += OnResetPreviewRequested;
        Closed += OnWindowClosed;
    }

    /// <summary>The 3D viewport control, exposed for offscreen render tests.</summary>
    public NestViewport PreviewViewportControl => PreviewViewport;

    private void OnCloseRequested(object? sender, bool accepted)
    {
        try
        {
            DialogResult = accepted;
        }
        catch (InvalidOperationException)
        {
            // Not shown via ShowDialog() (e.g. non-modal test probe); close cleanly instead.
            Close();
        }
    }

    private void OnResetPreviewRequested(object? sender, EventArgs e) => PreviewViewport.ResetView();

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _viewModel.CloseRequested -= OnCloseRequested;
        _viewModel.ResetPreviewRequested -= OnResetPreviewRequested;
        _viewModel.Dispose();
    }

    private void Window_OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private async void Window_OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] paths
            && paths.Length > 0)
        {
            try
            {
                await _viewModel.AddPathsAsync(paths);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning(
                    "Argent: failed to process dropped files: {0}: {1}",
                    ex.GetType().Name, ex.Message);
            }
        }
    }

    private void QuantityDisplay_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 1
            && sender is FrameworkElement { DataContext: PartImportRowViewModel { IsFailed: false } row })
        {
            _viewModel.SelectedRow = row;
            row.BeginEditQuantity();
            e.Handled = true;
        }
    }

    private void QuantityEditor_OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox box && e.NewValue is true)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                box.Focus();
                box.SelectAll();
            });
        }
    }

    private void QuantityEditor_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PartImportRowViewModel row })
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            row.CommitEditQuantity();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            row.CancelEditQuantity();
            e.Handled = true;
        }
    }

    private void QuantityEditor_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PartImportRowViewModel { IsEditingQuantity: true } row })
        {
            row.CommitEditQuantity();
        }
    }

    private void PartsList_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete)
        {
            return;
        }

        // Do not delete the row while the operator is pressing Delete inside an inline TextBox.
        if (IsInsideTextBox(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (_viewModel.RemoveRowCommand.CanExecute(null))
        {
            _viewModel.RemoveRowCommand.Execute(null);
            e.Handled = true;
        }
    }

    private static bool IsInsideTextBox(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is TextBox)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }
}
