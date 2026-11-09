using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace TPNA_V2.Desktop.Controls;

/// <summary>
/// The placements of one stock drawn on a 0..bar-width canvas, over a full-length capacity
/// track. <see cref="Separators"/> and <see cref="CutMarks"/> are derived from
/// <see cref="Segments"/>, so the view has one source of truth for what a bar contains.
/// </summary>
public partial class StockBar : UserControl
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments),
        typeof(IEnumerable<StockBarItem>),
        typeof(StockBar),
        new PropertyMetadata(null, OnSegmentsChanged));

    private static readonly DependencyPropertyKey SeparatorsPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(Separators),
        typeof(IEnumerable<StockBarItem>),
        typeof(StockBar),
        new PropertyMetadata(Array.Empty<StockBarItem>()));

    public static readonly DependencyProperty SeparatorsProperty = SeparatorsPropertyKey.DependencyProperty;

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

    /// <summary>The segments that start after the first, drawn with a white hairline at their left edge.</summary>
    public IEnumerable<StockBarItem> Separators => (IEnumerable<StockBarItem>)GetValue(SeparatorsProperty);

    /// <summary>The segments whose left boundary is a shared cut, drawn as a 2 px line.</summary>
    public IEnumerable<StockBarItem> CutMarks => (IEnumerable<StockBarItem>)GetValue(CutMarksProperty);

    private static void OnSegmentsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StockBar)d;
        StockBarItem[] items = e.NewValue is IEnumerable<StockBarItem> source
            ? source.ToArray()
            : Array.Empty<StockBarItem>();

        bar.SetValue(SeparatorsPropertyKey, items.Where(item => item.ShowLeftSeparator).ToArray());
        bar.SetValue(CutMarksPropertyKey, items.Where(item => item.SharedCutBefore).ToArray());
    }
}
