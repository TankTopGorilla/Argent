using System;
using System.Windows.Controls;
using Argent.Desktop.Controls;
using Argent.Desktop.ViewModels;

namespace Argent.Desktop.Views;

/// <summary>
/// The 3D preview screen. The layout is pure XAML; the only code here is the one thing XAML cannot
/// express: turning the view model's "reset the camera" request into a call on the viewport, and
/// re-fitting the camera when a new scene arrives.
/// </summary>
public partial class PreviewView : UserControl
{
    private PreviewViewModel? _viewModel;

    public PreviewView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += (_, _) => Detach();
    }

    /// <summary>The viewport, so a test can read what was actually built.</summary>
    public NestViewport Viewport3DControl => Viewport;

    private void OnLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_viewModel is null && DataContext is PreviewViewModel vm)
        {
            Attach(vm);
        }
    }

    private void OnDataContextChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
    {
        Attach(e.NewValue as PreviewViewModel);
    }

    private void Attach(PreviewViewModel? vm)
    {
        Detach();
        _viewModel = vm;
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.ResetViewRequested += OnResetViewRequested;
        _viewModel.ZoomToPartsRequested += OnZoomToPartsRequested;
        _viewModel.FocusIntervalRequested += OnFocusIntervalRequested;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnResetViewRequested(object? sender, EventArgs e) => Viewport.ResetView();

    private void OnZoomToPartsRequested(object? sender, EventArgs e) => Viewport.FitDetail();

    private void OnFocusIntervalRequested(object? sender, (double StartMm, double LengthMm) e) =>
        Viewport.FocusInterval(e.StartMm, e.LengthMm);

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PreviewViewModel.Scene))
        {
            // A new scene means a new bar: frame it as it opens rather than keeping the old camera.
            Viewport.FitOpening();
        }
    }

    private void Detach()
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.ResetViewRequested -= OnResetViewRequested;
        _viewModel.ZoomToPartsRequested -= OnZoomToPartsRequested;
        _viewModel.FocusIntervalRequested -= OnFocusIntervalRequested;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = null;
    }
}
