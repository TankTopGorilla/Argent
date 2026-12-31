using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Argent.Application;
using Argent.Desktop.Controls;
using Argent.Desktop.Localization;
using Argent.Desktop.Themes;
using Argent.Desktop.ViewModels;
using Argent.Desktop.Views;
using Argent.Domain;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.Tests;

/// <summary>
/// Regression tests for Cluster E UI remediation:
/// - PreviewView Placed parts ListBox stretches items into a 2-column Grid with ToolTip so CharacterEllipsis trims cleanly.
/// - ResultsViewModel.HasInterlocks gates the ResultsView interlock legend swatch and StockBar uses InterlockOverlapBrush.
/// - StockBarItem.FormatLabel localizes interlock tooltips in both English and Turkish.
/// </summary>
[Collection("WpfSta")]
public sealed class InterlockUiRemediationTests
{
    [Fact]
    public void PreviewView_placed_parts_listbox_stretches_into_grid_with_tooltip_and_ellipsis()
    {
        RunOnSta(() =>
        {
            string prior = Loc.Current.Language;
            try
            {
                Loc.Current.Language = Loc.English;
                var result = CreateTuckedResult();
                var meshFile = PreviewMeshFile.Create(new[]
                {
                    new PreviewStockMesh(
                        JobId: "TUCK-JOB",
                        Index: 1,
                        File: "stock_001.step",
                        LengthMm: 6000,
                        Bodies: new[]
                        {
                            BoxBody("P3#1", "P3", 0, 0, 790.57),
                            BoxBody("P3#2", "P3", 0, 765.42, 790.57),
                        }),
                });

                var vm = new PreviewViewModel(
                    load: () => PreviewMeshLoad.Ok(meshFile),
                    result: () => result);
                vm.Refresh();

                var view = new PreviewView { DataContext = vm };
                var host = new Border
                {
                    Width = 1160,
                    Height = 800,
                    Child = view,
                };
                host.Measure(new Size(1160, 800));
                host.Arrange(new Rect(0, 0, 1160, 800));
                host.UpdateLayout();

                ListBox placedPartsList = FindVisualChildren<ListBox>(view)
                    .Single(lb => string.Equals(lb.Tag as string, "preview-placed-parts", StringComparison.Ordinal));

                Assert.Equal(HorizontalAlignment.Stretch, placedPartsList.HorizontalContentAlignment);
                Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(placedPartsList));

                ListBoxItem[] containers = FindVisualChildren<ListBoxItem>(placedPartsList).ToArray();
                Assert.Equal(2, containers.Length);

                for (int i = 0; i < containers.Length; i++)
                {
                    Grid itemGrid = FindVisualChildren<Grid>(containers[i])
                        .First(g => g.ColumnDefinitions.Count == 2);

                    Assert.True(itemGrid.ColumnDefinitions[0].Width.IsAuto, "Swatch column must be Auto.");
                    Assert.True(itemGrid.ColumnDefinitions[1].Width.IsStar, "Label column must be *.");
                    Assert.Equal(vm.Bodies[i].Label, itemGrid.ToolTip as string);

                    // Ensure we did not fall back to a horizontal StackPanel inside the item template.
                    Assert.Empty(FindVisualChildren<StackPanel>(itemGrid));

                    TextBlock labelBlock = FindVisualChildren<TextBlock>(itemGrid).Single();
                    Assert.Equal(TextTrimming.CharacterEllipsis, labelBlock.TextTrimming);
                    Assert.Equal(vm.Bodies[i].Label, labelBlock.Text);
                }
            }
            finally
            {
                Loc.Current.Language = prior;
            }
        });
    }

    [Fact]
    public void ResultsViewModel_HasInterlocks_gates_legend_swatch_and_stockbar_uses_dedicated_interlock_brush()
    {
        RunOnSta(() =>
        {
            string prior = Loc.Current.Language;
            try
            {
                Loc.Current.Language = Loc.English;

                // 1. Empty and non-interlocked (including shared-cut) runs report HasInterlocks == false.
                var emptyVm = new ResultsViewModel(null);
                Assert.False(emptyVm.HasInterlocks);

                var sharedOnlyVm = new ResultsViewModel(CreateSharedOnlyResult());
                Assert.False(sharedOnlyVm.HasInterlocks);

                var sharedView = RenderResultsView(sharedOnlyVm);
                StackPanel sharedLegend = FindVisualChildren<StackPanel>(sharedView)
                    .Single(sp => string.Equals(sp.Tag as string, "legend-interlock", StringComparison.Ordinal));
                Assert.Equal(Visibility.Collapsed, sharedLegend.Visibility);

                // 2. Tucked run reports HasInterlocks == true, shows legend swatch, and uses InterlockOverlapBrush.
                var tuckedVm = new ResultsViewModel(CreateTuckedResult());
                Assert.True(tuckedVm.HasInterlocks);

                var tuckedView = RenderResultsView(tuckedVm);
                StackPanel tuckedLegend = FindVisualChildren<StackPanel>(tuckedView)
                    .Single(sp => string.Equals(sp.Tag as string, "legend-interlock", StringComparison.Ordinal));
                Assert.Equal(Visibility.Visible, tuckedLegend.Visibility);

                TextBlock legendText = FindVisualChildren<TextBlock>(tuckedLegend).Single();
                Assert.Equal("interlocked tuck", legendText.Text);

                Rectangle interlockBand = FindVisualChildren<Rectangle>(tuckedView)
                    .Single(r => string.Equals(r.Tag as string, "interlock-overlap", StringComparison.Ordinal));

                Color interlockColor = ((SolidColorBrush)Palette.Brush("InterlockOverlapBrush")).Color;
                Color selectedColor = ((SolidColorBrush)Palette.Brush("SelectedPartBrush")).Color;
                Color borderColor = ((SolidColorBrush)Palette.Brush("InterlockOverlapBorderBrush")).Color;

                Assert.NotEqual(selectedColor, interlockColor);
                Assert.Equal(interlockColor, ((SolidColorBrush)interlockBand.Fill).Color);
                Assert.Equal(borderColor, ((SolidColorBrush)interlockBand.Stroke).Color);

                // Switching to Turkish updates the legend label live.
                Loc.Current.Language = Loc.Turkish;
                tuckedView.UpdateLayout();
                Assert.Equal("geçmeli profil", legendText.Text);
            }
            finally
            {
                Loc.Current.Language = prior;
            }
        });
    }

    [Fact]
    public void StockBarItem_FormatLabel_localizes_interlock_tooltip_in_english_and_turkish()
    {
        string prior = Loc.Current.Language;
        try
        {
            var segment = new StockBarSegment(
                X: 105.4,
                Width: 102.0,
                InstanceId: "P3#2",
                StartMm: 765.42,
                LengthMm: 790.57,
                SharedCutBefore: false,
                IsTailPiece: false,
                OverlapX: 102.0,
                OverlapWidth: 3.4);

            Loc.Current.Language = Loc.English;
            string enLabel = StockBarItem.FormatLabel(segment, overlapMm: 25.15);
            Assert.Contains("INTERLOCK (separate cuts)", enLabel, StringComparison.Ordinal);
            Assert.Contains("overlaps previous by 25.15 mm", enLabel, StringComparison.Ordinal);

            Loc.Current.Language = Loc.Turkish;
            string trLabel = StockBarItem.FormatLabel(segment, overlapMm: 25.15);
            Assert.Contains("GEÇMELİ PROFİL (ayrı kesim)", trLabel, StringComparison.Ordinal);
            Assert.Contains("25.15 mm", trLabel, StringComparison.Ordinal);
            Assert.DoesNotContain("overlaps previous", trLabel, StringComparison.Ordinal);
        }
        finally
        {
            Loc.Current.Language = Loc.English;
            if (!string.Equals(prior, Loc.English, StringComparison.Ordinal))
            {
                Loc.Current.Language = prior;
            }
        }
    }

    // ------------------------------------------------------------------ helpers

    private static ResultsView RenderResultsView(ResultsViewModel vm)
    {
        var view = new ResultsView { DataContext = vm };
        var host = new Border
        {
            Width = 1160,
            Height = 960,
            Child = view,
        };
        host.Measure(new Size(1160, 960));
        host.Arrange(new Rect(0, 0, 1160, 960));
        host.UpdateLayout();
        return view;
    }

    private static PrototypeResult CreateTuckedResult()
    {
        var copeCut = new EndCutDto(EndCutDto.ComplexKind, null, ImmutableArray<CutFaceDto>.Empty, null);
        var stock = new StockRow(
            Index: 1,
            Placements: ImmutableArray.Create(
                new PlacedRow("P3#1", "P3", 790.57, 0, CommonCutPartnerId: null, LeftEnd: copeCut, RightEnd: copeCut, RollDegrees: 0),
                new PlacedRow("P3#2", "P3", 790.57, 765.42, CommonCutPartnerId: null, LeftEnd: copeCut, RightEnd: copeCut, ProfileAdvanceMm: -29.15, RollDegrees: 90)),
            WasteMm: 6000 - (765.42 + 790.57),
            CommonCutCount: 0,
            StockLengthMm: 6000);

        var job = new JobReport("TUCK-JOB", "Ø32x2", ImmutableArray.Create(stock), ImmutableArray<UnplacedPart>.Empty, 0.26);
        return new PrototypeResult(
            new PrototypeRunSettings("ffd", 6000, 0, 3.0, 0, "STEP", 1.0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);
    }

    private static PrototypeResult CreateSharedOnlyResult()
    {
        var miterCut = new EndCutDto(EndCutDto.SimpleKind, 45, ImmutableArray<CutFaceDto>.Empty, null);
        var stock = new StockRow(
            Index: 1,
            Placements: ImmutableArray.Create(
                new PlacedRow("P1#1", "P1", 500, 0, CommonCutPartnerId: null, LeftEnd: miterCut, RightEnd: miterCut),
                new PlacedRow("P2#1", "P2", 500, 469.41, CommonCutPartnerId: "P1#1", LeftEnd: miterCut, RightEnd: miterCut, ProfileAdvanceMm: -32.0)),
            WasteMm: 6000 - 969.41,
            CommonCutCount: 1,
            StockLengthMm: 6000);

        var job = new JobReport("SHARED-JOB", "Ø32x2", ImmutableArray.Create(stock), ImmutableArray<UnplacedPart>.Empty, 0.16);
        return new PrototypeResult(
            new PrototypeRunSettings("ffd", 6000, 0, 3.0, 0, "STEP", 1.0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);
    }

    private static PreviewBodyMesh BoxBody(string instanceId, string partId, int colourKey, double startMm, double lengthMm)
    {
        double x0 = startMm;
        double x1 = startMm + lengthMm;
        double[] vertices =
        {
            x0, -16, -16,
            x1, -16, -16,
            x1,  16, -16,
            x0,  16, -16,
            x0, -16,  16,
            x1, -16,  16,
            x1,  16,  16,
            x0,  16,  16,
        };
        int[] indices = { 0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 7, 6 };
        return new PreviewBodyMesh(instanceId, partId, colourKey, startMm, lengthMm, vertices, indices);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) yield return typed;
            foreach (T nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
