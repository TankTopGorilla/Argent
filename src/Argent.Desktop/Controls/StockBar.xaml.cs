using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Argent.Desktop.Controls;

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

    public static readonly DependencyProperty SelectedInstanceIdProperty = DependencyProperty.Register(
        nameof(SelectedInstanceId),
        typeof(string),
        typeof(StockBar),
        new PropertyMetadata(null, OnSelectedInstanceIdChanged));

    public static readonly DependencyProperty SelectSegmentCommandProperty = DependencyProperty.Register(
        nameof(SelectSegmentCommand),
        typeof(ICommand),
        typeof(StockBar),
        new PropertyMetadata(null));

    private static readonly DependencyPropertyKey SelectedSegmentsPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(SelectedSegments),
        typeof(IEnumerable<StockBarItem>),
        typeof(StockBar),
        new PropertyMetadata(Array.Empty<StockBarItem>()));

    public static readonly DependencyProperty SelectedSegmentsProperty = SelectedSegmentsPropertyKey.DependencyProperty;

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

    private static readonly DependencyPropertyKey InterlocksPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(Interlocks),
        typeof(IEnumerable<StockBarItem>),
        typeof(StockBar),
        new PropertyMetadata(Array.Empty<StockBarItem>()));

    public static readonly DependencyProperty InterlocksProperty = InterlocksPropertyKey.DependencyProperty;

    public static readonly DependencyProperty StartGapWidthProperty = DependencyProperty.Register(
        nameof(StartGapWidth),
        typeof(double),
        typeof(StockBar),
        new PropertyMetadata(0.0, OnStartGapWidthChanged));

    public static readonly DependencyProperty HeadTrimXProperty = DependencyProperty.Register(
        nameof(HeadTrimX),
        typeof(double),
        typeof(StockBar),
        new PropertyMetadata(0.0));

    public static readonly DependencyProperty HeadTrimWidthProperty = DependencyProperty.Register(
        nameof(HeadTrimWidth),
        typeof(double),
        typeof(StockBar),
        new PropertyMetadata(0.0, OnHeadTrimWidthChanged));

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

    public static readonly DependencyProperty RemnantTooltipProperty = DependencyProperty.Register(
        nameof(RemnantTooltip),
        typeof(string),
        typeof(StockBar),
        new PropertyMetadata("Reusable remnant"));

    public static readonly DependencyProperty IntermediateScrapXProperty = DependencyProperty.Register(
        nameof(IntermediateScrapX),
        typeof(double),
        typeof(StockBar),
        new PropertyMetadata(0.0));

    public static readonly DependencyProperty IntermediateScrapWidthProperty = DependencyProperty.Register(
        nameof(IntermediateScrapWidth),
        typeof(double),
        typeof(StockBar),
        new PropertyMetadata(0.0, OnIntermediateScrapWidthChanged));

    public static readonly DependencyProperty IntermediateGapTooltipProperty = DependencyProperty.Register(
        nameof(IntermediateGapTooltip),
        typeof(string),
        typeof(StockBar),
        new PropertyMetadata("Isolated intermediate scrap (drops ahead of chuck)"));

    public static readonly DependencyProperty HasTailPieceProperty = DependencyProperty.Register(
        nameof(HasTailPiece),
        typeof(bool),
        typeof(StockBar),
        new PropertyMetadata(false, OnRightClampStateChanged));

    private static readonly DependencyPropertyKey StartGapVisibilityPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(StartGapVisibility),
        typeof(Visibility),
        typeof(StockBar),
        new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty StartGapVisibilityProperty = StartGapVisibilityPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey HeadTrimVisibilityPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(HeadTrimVisibility),
        typeof(Visibility),
        typeof(StockBar),
        new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty HeadTrimVisibilityProperty = HeadTrimVisibilityPropertyKey.DependencyProperty;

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

    private static readonly DependencyPropertyKey IntermediateScrapVisibilityPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IntermediateScrapVisibility),
        typeof(Visibility),
        typeof(StockBar),
        new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty IntermediateScrapVisibilityProperty = IntermediateScrapVisibilityPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey ClampOverlayVisibilityPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(ClampOverlayVisibility),
        typeof(Visibility),
        typeof(StockBar),
        new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty ClampOverlayVisibilityProperty = ClampOverlayVisibilityPropertyKey.DependencyProperty;

    public StockBar()
    {
        InitializeComponent();
    }

    /// <summary>Raised when the operator clicks a part rectangle on the 2D bar.</summary>
    public event EventHandler<string>? SegmentClicked;

    public IEnumerable<StockBarItem>? Segments
    {
        get => (IEnumerable<StockBarItem>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    /// <summary>The instance id currently highlighted on this bar, if any.</summary>
    public string? SelectedInstanceId
    {
        get => (string?)GetValue(SelectedInstanceIdProperty);
        set => SetValue(SelectedInstanceIdProperty, value);
    }

    /// <summary>Optional command executed with the clicked segment's <see cref="StockBarItem.InstanceId"/>.</summary>
    public ICommand? SelectSegmentCommand
    {
        get => (ICommand?)GetValue(SelectSegmentCommandProperty);
        set => SetValue(SelectSegmentCommandProperty, value);
    }

    /// <summary>Zero or one segment matching <see cref="SelectedInstanceId"/>, drawn with the selection highlight.</summary>
    public IEnumerable<StockBarItem> SelectedSegments => (IEnumerable<StockBarItem>)GetValue(SelectedSegmentsProperty);

    /// <summary>The segments that start after the first, drawn with a white hairline at their left edge.</summary>
    public IEnumerable<StockBarItem> Separators => (IEnumerable<StockBarItem>)GetValue(SeparatorsProperty);

    /// <summary>The segments whose left boundary is a shared cut, drawn as a 2 px line.</summary>
    public IEnumerable<StockBarItem> CutMarks => (IEnumerable<StockBarItem>)GetValue(CutMarksProperty);

    /// <summary>
    /// The segments whose span tucks into the left neighbour's WITHOUT a shared cut (a separately cut
    /// profile interlock). Drawn as a striped band over the true overlap region, never as a cut mark.
    /// </summary>
    public IEnumerable<StockBarItem> Interlocks => (IEnumerable<StockBarItem>)GetValue(InterlocksProperty);

    public double StartGapWidth
    {
        get => (double)GetValue(StartGapWidthProperty);
        set => SetValue(StartGapWidthProperty, value);
    }

    public double HeadTrimX
    {
        get => (double)GetValue(HeadTrimXProperty);
        set => SetValue(HeadTrimXProperty, value);
    }

    public double HeadTrimWidth
    {
        get => (double)GetValue(HeadTrimWidthProperty);
        set => SetValue(HeadTrimWidthProperty, value);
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

    public string RemnantTooltip
    {
        get => (string)GetValue(RemnantTooltipProperty);
        set => SetValue(RemnantTooltipProperty, value);
    }

    public double IntermediateScrapX
    {
        get => (double)GetValue(IntermediateScrapXProperty);
        set => SetValue(IntermediateScrapXProperty, value);
    }

    public double IntermediateScrapWidth
    {
        get => (double)GetValue(IntermediateScrapWidthProperty);
        set => SetValue(IntermediateScrapWidthProperty, value);
    }

    public string IntermediateGapTooltip
    {
        get => (string)GetValue(IntermediateGapTooltipProperty);
        set => SetValue(IntermediateGapTooltipProperty, value);
    }

    public bool HasTailPiece
    {
        get => (bool)GetValue(HasTailPieceProperty);
        set => SetValue(HasTailPieceProperty, value);
    }

    public Visibility StartGapVisibility => (Visibility)GetValue(StartGapVisibilityProperty);

    public Visibility HeadTrimVisibility => (Visibility)GetValue(HeadTrimVisibilityProperty);

    public Visibility RightClampVisibility => (Visibility)GetValue(RightClampVisibilityProperty);

    public Visibility RemnantVisibility => (Visibility)GetValue(RemnantVisibilityProperty);

    public Visibility IntermediateScrapVisibility => (Visibility)GetValue(IntermediateScrapVisibilityProperty);

    public Visibility ClampOverlayVisibility => (Visibility)GetValue(ClampOverlayVisibilityProperty);

    private static void OnSegmentsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StockBar)d;
        StockBarItem[] items = e.NewValue is IEnumerable<StockBarItem> source
            ? source.ToArray()
            : Array.Empty<StockBarItem>();

        bar.SetValue(SeparatorsPropertyKey, items.Where(item => item.ShowLeftSeparator).ToArray());
        bar.SetValue(CutMarksPropertyKey, items.Where(item => item.SharedCutBefore).ToArray());
        bar.SetValue(InterlocksPropertyKey, items.Where(item => item.IsInterlock).ToArray());
        bar.UpdateSelectedSegments(items);
    }

    private static void OnSelectedInstanceIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StockBar)d;
        StockBarItem[] items = bar.Segments?.ToArray() ?? Array.Empty<StockBarItem>();
        bar.UpdateSelectedSegments(items);
    }

    private void UpdateSelectedSegments(StockBarItem[] items)
    {
        string? selected = SelectedInstanceId;
        if (string.IsNullOrEmpty(selected))
        {
            SetValue(SelectedSegmentsPropertyKey, Array.Empty<StockBarItem>());
            return;
        }

        SetValue(
            SelectedSegmentsPropertyKey,
            items.Where(item => string.Equals(item.InstanceId, selected, StringComparison.Ordinal)).ToArray());
    }

    private void PartRectangle_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StockBarItem item })
        {
            return;
        }

        SetCurrentValue(SelectedInstanceIdProperty, item.InstanceId);
        SegmentClicked?.Invoke(this, item.InstanceId);

        ICommand? command = SelectSegmentCommand;
        if (command is not null && command.CanExecute(item.InstanceId))
        {
            command.Execute(item.InstanceId);
        }

        e.Handled = true;
    }

    private static void OnStartGapWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StockBar)d;
        double width = e.NewValue is double v ? v : 0;
        bar.SetValue(StartGapVisibilityPropertyKey, width > 0 ? Visibility.Visible : Visibility.Collapsed);
    }

    private static void OnHeadTrimWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StockBar)d;
        double width = e.NewValue is double v ? v : 0;
        bar.SetValue(HeadTrimVisibilityPropertyKey, width > 0 ? Visibility.Visible : Visibility.Collapsed);
    }

    private static void OnRightClampWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((StockBar)d).UpdateClampVisibilities();
    }

    private static void OnRightClampStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((StockBar)d).UpdateClampVisibilities();
    }

    private void UpdateClampVisibilities()
    {
        bool hasClamp = RightClampWidth > 0;
        bool hasTail = HasTailPiece;
        SetValue(RightClampVisibilityPropertyKey, hasClamp && !hasTail ? Visibility.Visible : Visibility.Collapsed);
        SetValue(ClampOverlayVisibilityPropertyKey, hasClamp && hasTail ? Visibility.Visible : Visibility.Collapsed);
    }

    private static void OnRemnantWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StockBar)d;
        double width = e.NewValue is double v ? v : 0;
        bar.SetValue(RemnantVisibilityPropertyKey, width > 0 ? Visibility.Visible : Visibility.Collapsed);
    }

    private static void OnIntermediateScrapWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StockBar)d;
        double width = e.NewValue is double v ? v : 0;
        bar.SetValue(IntermediateScrapVisibilityPropertyKey, width > 0 ? Visibility.Visible : Visibility.Collapsed);
    }
}
