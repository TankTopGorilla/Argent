using System.Collections.Immutable;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Argent.Application;
using Argent.Desktop.Controls;
using Argent.Desktop.Localization;
using Argent.Desktop.ViewModels;
using Argent.Desktop.Views;
using Argent.Domain;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.Tests;

/// <summary>
/// Desktop rendering and ViewModel verification for non-common-cut profile interlock ("tuck"):
/// proves a tucked bar renders cleanly offscreen with 0 shared-cut marks, non-overlapping clamped
/// part rects, distinct interlock overlap bands, roll + interlock info in ResultsViewModel rows,
/// and overlapping-span handling in PreviewViewModel.
/// </summary>
[Collection("WpfSta")]
public sealed class InterlockRenderTests : IDisposable
{
    private const double StockLengthMm = 6000;
    private const double PartLengthMm = 790.57;
    private const double TuckAdvanceMm = -29.15;
    private const double GapMm = 3.0;
    private const double KerfMm = 1.0;

    private readonly string _priorLanguage = Loc.Current.Language;

    public InterlockRenderTests()
    {
        Loc.Current.Language = Loc.English;
    }

    public void Dispose()
    {
        Loc.Current.Language = _priorLanguage;
    }

    [Fact]
    public void ResultsView_offscreen_render_of_tucked_bar_has_zero_cut_marks_distinct_interlock_band_and_non_overlapping_part_rects()
    {
        RunOnSta(() =>
        {
            PrototypeResult result = CreateTuckedAndSharedResult();
            var vm = new ResultsViewModel(result);

            var view = new ResultsView { DataContext = vm };
            var host = new Border
            {
                Width = 1160,
                Height = 960,
                Background = Brushes.White,
                Child = view,
            };
            host.Measure(new Size(1160, 960));
            host.Arrange(new Rect(0, 0, 1160, 960));
            host.UpdateLayout();

            // Offscreen rasterization must succeed with non-trivial pixels and zero NaN geometry.
            var bitmap = new RenderTargetBitmap(1160, 960, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(host);
            Assert.True(CountNonWhitePixels(bitmap) > 5000, "ResultsView rendered blank.");

            StockBar[] bars = FindVisualChildren<StockBar>(view).ToArray();
            Assert.Equal(2, bars.Length);

            // Bar 0: tucked pair (CommonCutPartnerId == null, ProfileAdvanceMm < 0, roll 90°).
            StockBar tuckedBar = bars[0];
            Rectangle[] tuckedCutMarks = FindTaggedRectangles(tuckedBar, "cut-mark");
            Rectangle[] tuckedParts = FindTaggedRectangles(tuckedBar, "part");
            Rectangle[] tuckedBands = FindTaggedRectangles(tuckedBar, "interlock-overlap");

            Assert.Empty(tuckedCutMarks);
            Assert.Equal(2, tuckedParts.Length);
            Assert.Single(tuckedBands);

            // Every drawn rectangle has finite, positive, non-NaN geometry.
            foreach (Rectangle rect in tuckedParts.Concat(tuckedBands))
            {
                double left = CanvasLeftOf(rect);
                Assert.True(double.IsFinite(left) && left >= 0, $"invalid Canvas.Left={left}");
                Assert.True(double.IsFinite(rect.Width) && rect.Width > 0, $"invalid Width={rect.Width}");
                Assert.True(double.IsFinite(rect.Height) && rect.Height > 0, $"invalid Height={rect.Height}");
            }

            // Clamped part rects do NOT paint on top of each other even though their mm spans overlap.
            double left0 = CanvasLeftOf(tuckedParts[0]);
            double right0 = left0 + tuckedParts[0].Width;
            double left1 = CanvasLeftOf(tuckedParts[1]);
            Assert.True(left1 >= right0 - 1e-6, $"tucked part rects overlap on canvas: part0 ends at {right0:F2}, part1 starts at {left1:F2}");

            // The interlock band sits inside the true overlap region before part 1's clamped edge.
            double bandLeft = CanvasLeftOf(tuckedBands[0]);
            Assert.True(bandLeft < right0, $"interlock band left {bandLeft:F2} should sit inside part 0's span (< {right0:F2})");

            // Bar 1: true shared cut control — still draws 1 cut mark and 0 interlock bands.
            StockBar sharedBar = bars[1];
            Assert.Single(FindTaggedRectangles(sharedBar, "cut-mark"));
            Assert.Empty(FindTaggedRectangles(sharedBar, "interlock-overlap"));
            Assert.Equal(2, FindTaggedRectangles(sharedBar, "part").Length);
        });
    }

    [Fact]
    public void ResultsViewModel_rows_and_stock_meta_show_roll_and_interlock_without_marking_shared_cut()
    {
        PrototypeResult result = CreateTuckedAndSharedResult();
        var vm = new ResultsViewModel(result);

        Assert.Equal(2, vm.Stocks.Length);

        StockResultView tuckedStock = vm.Stocks[0];
        Assert.Contains("0 shared cuts", tuckedStock.Meta, StringComparison.Ordinal);
        Assert.Contains("1 interlock", tuckedStock.Meta, StringComparison.Ordinal);
        Assert.Contains("29.2", tuckedStock.Meta, StringComparison.Ordinal);

        PlacementLine first = tuckedStock.Placements[0];
        PlacementLine second = tuckedStock.Placements[1];

        Assert.False(first.HasOrientation);
        Assert.False(first.IsInterlocked);
        Assert.Equal(string.Empty, first.SharedCut);

        Assert.True(second.HasOrientation);
        Assert.Equal("⟲ 90°", second.Orientation);
        Assert.Equal(90.0, second.RollDegrees);
        Assert.Equal(string.Empty, second.SharedCut);
        Assert.True(second.IsInterlocked);
        Assert.Equal(29.15, second.InterlockRecoveredMm, 2);
        Assert.Contains("interlock", second.LeftCut, StringComparison.OrdinalIgnoreCase);

        // Segment metadata carries the interlock flag and tooltip note, never SharedCutBefore.
        StockBarItem seg1 = tuckedStock.Segments[1];
        Assert.False(seg1.SharedCutBefore);
        Assert.True(seg1.HasOverlapBefore);
        Assert.True(seg1.IsInterlock);
        Assert.True(seg1.OverlapMm > 20.0);
        Assert.Contains("INTERLOCK", seg1.Label, StringComparison.Ordinal);

        // Turkish localization switches cleanly.
        Loc.Current.Language = Loc.Turkish;
        Assert.Contains("1 geçme", vm.Stocks[0].Meta, StringComparison.Ordinal);
        Assert.Contains("geçme", vm.Stocks[0].Placements[1].LeftCut, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("⟲ 90°", vm.Stocks[0].Placements[1].Orientation);
        Assert.Equal(string.Empty, vm.Stocks[0].Placements[1].SharedCut);
    }

    [Fact]
    public void PreviewViewModel_handles_overlapping_tucked_spans_without_shared_cut_planes_and_shows_roll_info()
    {
        PrototypeResult result = CreateTuckedAndSharedResult();
        double secondStart = PartLengthMm + TuckAdvanceMm + GapMm + KerfMm; // 765.42 mm < 790.57 mm

        var meshFile = PreviewMeshFile.Create(
            new[]
            {
                new PreviewStockMesh(
                    JobId: "TUCK-JOB",
                    Index: 1,
                    File: "stock_001.step",
                    LengthMm: StockLengthMm,
                    Bodies: new[]
                    {
                        BoxBody("P3#1", "P3", colourKey: 0, startMm: 0, lengthMm: PartLengthMm),
                        BoxBody("P3#2", "P3", colourKey: 0, startMm: secondStart, lengthMm: PartLengthMm),
                    }),
                new PreviewStockMesh(
                    JobId: "TUCK-JOB",
                    Index: 2,
                    File: "stock_002.step",
                    LengthMm: StockLengthMm,
                    Bodies: new[]
                    {
                        BoxBody("P1#1", "P1", colourKey: 0, startMm: 0, lengthMm: 500),
                        BoxBody("P2#1", "P2", colourKey: 1, startMm: 469.41, lengthMm: 500),
                    }),
            });

        Assert.True(PreviewViewModel.Matches(result, meshFile));

        var vm = new PreviewViewModel(
            load: () => PreviewMeshLoad.Ok(meshFile),
            result: () => result);
        vm.Refresh();

        Assert.NotNull(vm.Scene);
        Assert.Equal(1, vm.Scene!.Index);
        Assert.Equal(2, vm.Scene.BodyCount);
        // NO shared-cut plane on the tucked stock!
        Assert.Empty(vm.Scene.SharedCutsXmm);
        Assert.True(double.IsFinite(vm.Scene.RemnantMm) && vm.Scene.RemnantMm >= 0);

        // Second body carries its 90° roll and interlock flag into the scene and body selector list.
        Assert.Equal(0.0, vm.Scene.Bodies[0].RollDegrees);
        Assert.False(vm.Scene.Bodies[0].IsInterlocked);
        Assert.Equal(90.0, vm.Scene.Bodies[1].RollDegrees);
        Assert.True(vm.Scene.Bodies[1].IsInterlocked);

        Assert.Equal(2, vm.Bodies.Length);
        Assert.Contains("⟲ 90°", vm.Bodies[1].Label, StringComparison.Ordinal);
        Assert.Contains("INTERLOCK", vm.Bodies[1].Label, StringComparison.Ordinal);

        // Switching to stock 2 (shared miter) still shows the 1 shared-cut plane.
        vm.SelectedStock = vm.Stocks[1];
        Assert.NotNull(vm.Scene);
        Assert.Single(vm.Scene!.SharedCutsXmm);
        Assert.Equal(469.41, vm.Scene.SharedCutsXmm[0], 2);

        // Even a standalone overlapping scene where body lengths sum past stock length stays non-negative/finite.
        var tightOverlapping = new PreviewStockMesh(
            JobId: "TIGHT",
            Index: 1,
            File: "tight.step",
            LengthMm: 1560,
            Bodies: new[]
            {
                BoxBody("P3#1", "P3", 0, 0, PartLengthMm),
                BoxBody("P3#2", "P3", 0, secondStart, PartLengthMm),
            });
        PreviewSceneView tightScene = PreviewSceneBuilder.Build(tightOverlapping, sharedCutsXmm: null);
        Assert.True(double.IsFinite(tightScene.RemnantMm) && tightScene.RemnantMm >= 0);
        Assert.Empty(tightScene.SharedCutsXmm);
    }

    // ------------------------------------------------------------------ fixtures & helpers

    private static PrototypeResult CreateTuckedAndSharedResult()
    {
        double tuckedSecondStart = PartLengthMm + TuckAdvanceMm + GapMm + KerfMm; // 765.42 mm
        var copeCut = new EndCutDto(EndCutDto.ComplexKind, null, ImmutableArray<CutFaceDto>.Empty, null);
        var miterCut = new EndCutDto(EndCutDto.SimpleKind, 45, ImmutableArray<CutFaceDto>.Empty, null);

        var tuckedStock = new StockRow(
            Index: 1,
            Placements: ImmutableArray.Create(
                new PlacedRow("P3#1", "P3", PartLengthMm, 0, CommonCutPartnerId: null, LeftEnd: copeCut, RightEnd: copeCut, RollDegrees: 0),
                new PlacedRow("P3#2", "P3", PartLengthMm, tuckedSecondStart, CommonCutPartnerId: null, LeftEnd: copeCut, RightEnd: copeCut, ProfileAdvanceMm: TuckAdvanceMm, RollDegrees: 90)),
            WasteMm: StockLengthMm - (tuckedSecondStart + PartLengthMm),
            CommonCutCount: 0,
            StockLengthMm: StockLengthMm);

        var sharedStock = new StockRow(
            Index: 2,
            Placements: ImmutableArray.Create(
                new PlacedRow("P1#1", "P1", 500, 0, CommonCutPartnerId: null, LeftEnd: miterCut, RightEnd: miterCut),
                new PlacedRow("P2#1", "P2", 500, 469.41, CommonCutPartnerId: "P1#1", LeftEnd: miterCut, RightEnd: miterCut, ProfileAdvanceMm: -32.0)),
            WasteMm: StockLengthMm - 969.41,
            CommonCutCount: 1,
            StockLengthMm: StockLengthMm);

        var job = new JobReport(
            JobId: "TUCK-JOB",
            CrossSection: "Ø32x2",
            Stocks: ImmutableArray.Create(tuckedStock, sharedStock),
            Unplaced: ImmutableArray<UnplacedPart>.Empty,
            Utilization: 0.21);

        return new PrototypeResult(
            new PrototypeRunSettings("ffd", StockLengthMm, 0, GapMm, 0, "STEP", KerfMm),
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

    private static Rectangle[] FindTaggedRectangles(DependencyObject root, string tag) =>
        FindVisualChildren<Rectangle>(root)
            .Where(r => string.Equals(r.Tag as string, tag, StringComparison.Ordinal))
            .ToArray();

    private static double CanvasLeftOf(Rectangle rect)
    {
        double own = Canvas.GetLeft(rect);
        if (double.IsFinite(own)) return own;

        DependencyObject? parent = VisualTreeHelper.GetParent(rect);
        while (parent is not null)
        {
            if (parent is UIElement element)
            {
                double pLeft = Canvas.GetLeft(element);
                if (double.IsFinite(pLeft)) return pLeft;
            }
            parent = VisualTreeHelper.GetParent(parent);
        }

        return double.NaN;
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

    private static int CountNonWhitePixels(RenderTargetBitmap bitmap)
    {
        int stride = bitmap.PixelWidth * 4;
        byte[] pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        int count = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] > 0 && (pixels[i] < 250 || pixels[i + 1] < 250 || pixels[i + 2] < 250))
                count++;
        }

        return count;
    }
}
