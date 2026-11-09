using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace TPNA_V2.Desktop.Controls;

/// <summary>The placements of one stock drawn on a 0..bar-width canvas.</summary>
public partial class StockBar : UserControl
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments),
        typeof(IEnumerable<StockBarItem>),
        typeof(StockBar),
        new PropertyMetadata(null));

    public StockBar()
    {
        InitializeComponent();
    }

    public IEnumerable<StockBarItem>? Segments
    {
        get => (IEnumerable<StockBarItem>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }
}
