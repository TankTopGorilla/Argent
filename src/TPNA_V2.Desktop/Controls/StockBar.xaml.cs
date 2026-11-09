using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace TPNA_V2.Desktop.Controls;

/// <summary>
/// The placements of one stock drawn on a 0..bar-width canvas, over a full-length capacity
/// track. <see cref="CutMarks"/> is derived from <see cref="Segments"/>, so the view has one
/// source of truth for what a bar contains.
/// </summary>
public partial class StockBar : UserControl
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments),
        typeof(IEnumerable<StockBarItem>),
        typeof(StockBar),
        new PropertyMetadata(null, OnSegmentsChanged));

    private static readonly DependencyPropertyKey CutMarksPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(CutMarks),
        typeof(IEnumerable<StockBarItem>),
        typeof(StockBar),
        new PropertyMetadata(Array.Empty<StockBarItem>()));

    public static readonly DependencyProperty CutMarksProperty = CutMarksPropertyKey.DependencyProperty;

    public StockBar()
    {
        InitializeComponent();
    }

    public IEnumerable<StockBarItem>? Segments
    {
        get => (IEnumerable<StockBarItem>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    /// <summary>The segments whose left boundary is a shared cut, drawn as a 2 px line.</summary>
    public IEnumerable<StockBarItem> CutMarks => (IEnumerable<StockBarItem>)GetValue(CutMarksProperty);

    private static void OnSegmentsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StockBar)d;
        bar.SetValue(
            CutMarksPropertyKey,
            e.NewValue is IEnumerable<StockBarItem> items
                ? items.Where(item => item.SharedCutBefore).ToArray()
                : Array.Empty<StockBarItem>());
    }
}
