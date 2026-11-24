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

    public static readonly DependencyProperty StartGapWidthProperty = DependencyProperty.Register(
        nameof(StartGapWidth),
        typeof(double),
        typeof(StockBar),
        new PropertyMetadata(0.0, OnStartGapWidthChanged));

    public static readonly DependencyProperty RightClampXProperty = DependencyProperty.Register(
        nameof(RightClampX),
        typeof(double),
        typeof(StockBar),
        new PropertyMetadata(0.0));

    public static readonly DependencyProperty RightClampWidthProperty = DependencyProperty.Register(
        nameof(RightClampWidth),
        typeof(double),
        typeof(StockBar),
        new PropertyMetadata(0.0, OnRightClampWidthChanged));

    public static readonly DependencyProperty RemnantXProperty = DependencyProperty.Register(
        nameof(RemnantX),
        typeof(double),
        typeof(StockBar),
        new PropertyMetadata(0.0));

    public static readonly DependencyProperty RemnantWidthProperty = DependencyProperty.Register(
        nameof(RemnantWidth),
        typeof(double),
        typeof(StockBar),
        new PropertyMetadata(0.0, OnRemnantWidthChanged));

    private static readonly DependencyPropertyKey StartGapVisibilityPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(StartGapVisibility),
        typeof(Visibility),
        typeof(StockBar),
        new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty StartGapVisibilityProperty = StartGapVisibilityPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey RightClampVisibilityPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(RightClampVisibility),
        typeof(Visibility),
        typeof(StockBar),
        new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty RightClampVisibilityProperty = RightClampVisibilityPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey RemnantVisibilityPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(RemnantVisibility),
        typeof(Visibility),
        typeof(StockBar),
        new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty RemnantVisibilityProperty = RemnantVisibilityPropertyKey.DependencyProperty;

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

    public double StartGapWidth
    {
        get => (double)GetValue(StartGapWidthProperty);
        set => SetValue(StartGapWidthProperty, value);
    }

    public double RightClampX
    {
        get => (double)GetValue(RightClampXProperty);
        set => SetValue(RightClampXProperty, value);
    }

    public double RightClampWidth
    {
        get => (double)GetValue(RightClampWidthProperty);
        set => SetValue(RightClampWidthProperty, value);
    }

    public double RemnantX
    {
        get => (double)GetValue(RemnantXProperty);
        set => SetValue(RemnantXProperty, value);
    }

    public double RemnantWidth
    {
        get => (double)GetValue(RemnantWidthProperty);
        set => SetValue(RemnantWidthProperty, value);
    }

    public Visibility StartGapVisibility => (Visibility)GetValue(StartGapVisibilityProperty);

    public Visibility RightClampVisibility => (Visibility)GetValue(RightClampVisibilityProperty);

    public Visibility RemnantVisibility => (Visibility)GetValue(RemnantVisibilityProperty);

    private static void OnSegmentsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StockBar)d;
        StockBarItem[] items = e.NewValue is IEnumerable<StockBarItem> source
            ? source.ToArray()
            : Array.Empty<StockBarItem>();

        bar.SetValue(SeparatorsPropertyKey, items.Where(item => item.ShowLeftSeparator).ToArray());
        bar.SetValue(CutMarksPropertyKey, items.Where(item => item.SharedCutBefore).ToArray());
    }

    private static void OnStartGapWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StockBar)d;
        double width = e.NewValue is double v ? v : 0;
        bar.SetValue(StartGapVisibilityPropertyKey, width > 0 ? Visibility.Visible : Visibility.Collapsed);
    }

    private static void OnRightClampWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StockBar)d;
        double width = e.NewValue is double v ? v : 0;
        bar.SetValue(RightClampVisibilityPropertyKey, width > 0 ? Visibility.Visible : Visibility.Collapsed);
    }

    private static void OnRemnantWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StockBar)d;
        double width = e.NewValue is double v ? v : 0;
        bar.SetValue(RemnantVisibilityPropertyKey, width > 0 ? Visibility.Visible : Visibility.Collapsed);
    }
}
