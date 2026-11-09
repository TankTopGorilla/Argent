using System.Windows;
using System.Windows.Controls;

namespace TPNA_V2.Desktop.Views;

/// <summary>Results screen: summary tiles, native stock bars and the attention list.</summary>
public partial class ResultsView : UserControl
{
    /// <summary>Column count of the summary tiles at the 1200 px results width.</summary>
    public const int WideColumns = 7;

    /// <summary>Below this width the tiles use <see cref="NarrowColumns"/> instead.</summary>
    private const double WideThreshold = 1080;

    /// <summary>Four columns over two rows keeps seven cards from leaving one alone.</summary>
    private const int NarrowColumns = 4;

    public static readonly DependencyProperty SummaryColumnsProperty = DependencyProperty.Register(
        nameof(SummaryColumns),
        typeof(int),
        typeof(ResultsView),
        new PropertyMetadata(WideColumns));

    public ResultsView()
    {
        InitializeComponent();
    }

    /// <summary>How many summary tiles share a row; the tile panel binds to this.</summary>
    public int SummaryColumns
    {
        get => (int)GetValue(SummaryColumnsProperty);
        set => SetValue(SummaryColumnsProperty, value);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        SummaryColumns = ActualWidth >= WideThreshold ? WideColumns : NarrowColumns;
    }
}
