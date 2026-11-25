using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Controls;
using TPNA_V2.Desktop.Themes;
using TPNA_V2.Desktop.ViewModels;
using TPNA_V2.Desktop.Views;
using TPNA_V2.Domain;
using TPNA_V2.Recognition.Isolation.Export;
using Path = System.IO.Path;

namespace TPNA_V2.Desktop;

/// <summary>
/// Headless smoke check for the desktop host: renders the render spike and the Setup screen with
/// default settings offscreen and proves both PNGs are non-blank. Because the app is a WinExe,
/// results go to <c>selftest/selftest.txt</c> (exit code 0/1 is the machine-readable verdict).
/// </summary>
internal static class SelfTest
{
    private const int Width = 1200;
    private const int Height = 800;
    private const long MinimumPngBytes = 1024;

    public static int Run()
    {
        string artifactDirectory = Path.Combine(RepoRoot.Locate(), "selftest");
        Directory.CreateDirectory(artifactDirectory);
        string renderPngPath = Path.Combine(artifactDirectory, "render.png");
        string setupPngPath = Path.Combine(artifactDirectory, "setup.png");
        string resultsPngPath = Path.Combine(artifactDirectory, "results.png");
        string exportPngPath = Path.Combine(artifactDirectory, "export.png");
        string previewPngPath = Path.Combine(artifactDirectory, "preview.png");
        string reportPath = Path.Combine(artifactDirectory, "selftest.txt");

        var lines = new List<string>();
        int exitCode = 1;
        try
        {
            RenderResult render = Render(BuildContent(), renderPngPath);

            var setup = new SetupViewModel(() => null, new AppSettings());
            RenderResult setupRender = Render(new SetupView { DataContext = setup }, setupPngPath);

            var resultsView = new ResultsView { DataContext = new ResultsViewModel(CreateResultsFixture()) };
            RenderResult resultsRender = Render(resultsView, resultsPngPath);
            int stockBars = Descendants<StockBar>(resultsView).Count();
            int partRects = CountTagged<Rectangle>(resultsView, "part");
            int trackRects = CountTagged<Rectangle>(resultsView, "track");
            int sharedCutMarks = CountTagged<Rectangle>(resultsView, "cut-mark");

            var export = new ExportViewModel(
                (_, _) => throw new InvalidOperationException("selftest never exports"),
                string.Empty);
            RenderResult exportRender = Render(new ExportView { DataContext = export }, exportPngPath);

            // The 3D screen, drawn from an IN-CODE mesh: no CAD, no worker, no payload file. This is
            // what keeps the smoke contract honest on a machine where the kernel never loads.
            var previewViewModel = new PreviewViewModel(
                () => PreviewMeshLoad.Ok(PreviewMeshSynthetic.CreateMesh()),
                PreviewMeshSynthetic.CreateResult);
            previewViewModel.Refresh();
            var previewView = new PreviewView { DataContext = previewViewModel };
            RenderResult previewRender = Render(previewView, previewPngPath);
            int previewBodies = previewView.Viewport3DControl.BodyCount;
            int previewTriangles = previewView.Viewport3DControl.TriangleCount;
            int previewCuts = previewView.Viewport3DControl.CutCount;

            bool countsMatch = stockBars == 4 && partRects == 19 && trackRects == 4 && sharedCutMarks == 1;
            bool previewCountsMatch =
                previewBodies == PreviewMeshSynthetic.BodyCount &&
                previewTriangles == PreviewMeshSynthetic.TotalTriangles &&
                previewCuts == 1;
            bool pass = render.Pass && setupRender.Pass && resultsRender.Pass && exportRender.Pass &&
                        previewRender.Pass && countsMatch && previewCountsMatch;
            lines.Add(pass ? "selftest: PASS" : "selftest: FAIL");
            lines.Add($"size: {Width}x{Height}");
            AddArtifact(lines, "render", renderPngPath, render);
            AddArtifact(lines, "setup", setupPngPath, setupRender);
            AddArtifact(lines, "results", resultsPngPath, resultsRender);
            AddArtifact(lines, "export", exportPngPath, exportRender);
            AddArtifact(lines, "preview", previewPngPath, previewRender);
            lines.Add($"results-stock-bars: {stockBars.ToString(CultureInfo.InvariantCulture)} (expected 4)");
            lines.Add($"results-part-rects: {partRects.ToString(CultureInfo.InvariantCulture)} (expected 19)");
            lines.Add($"results-track-rects: {trackRects.ToString(CultureInfo.InvariantCulture)} (expected 4)");
            lines.Add($"results-shared-cut-marks: {sharedCutMarks.ToString(CultureInfo.InvariantCulture)} (expected 1)");
            lines.Add(
                $"preview-bodies: {previewBodies.ToString(CultureInfo.InvariantCulture)} " +
                $"(expected {PreviewMeshSynthetic.BodyCount.ToString(CultureInfo.InvariantCulture)})");
            lines.Add(
                $"preview-triangles: {previewTriangles.ToString(CultureInfo.InvariantCulture)} " +
                $"(expected {PreviewMeshSynthetic.TotalTriangles.ToString(CultureInfo.InvariantCulture)})");
            lines.Add($"preview-shared-cuts: {previewCuts.ToString(CultureInfo.InvariantCulture)} (expected 1)");
            lines.Add($"preview-stats: {previewViewModel.Stats}");
            if (pass)
            {
                exitCode = 0;
            }
        }
        catch (Exception ex)
        {
            lines.Add("selftest: FAIL");
            lines.Add($"exception: {ex.GetType().FullName}: {ex.Message}");
        }
        finally
        {
            lines.Add($"exit: {exitCode.ToString(CultureInfo.InvariantCulture)}");
            File.WriteAllLines(reportPath, lines);
            foreach (string line in lines)
            {
                Console.WriteLine(line);
            }
            Console.WriteLine($"report: {reportPath}");
        }

        return exitCode;
    }

    private static void AddArtifact(List<string> lines, string name, string pngPath, RenderResult result)
    {
        lines.Add($"{name}: {pngPath}");
        lines.Add($"  png-bytes: {result.Bytes.ToString(CultureInfo.InvariantCulture)}");
        lines.Add($"  non-white-pixels: {result.NonWhitePixels.ToString(CultureInfo.InvariantCulture)}");
        lines.Add($"  reason: {(result.Pass ? "ok" : "blank or trivial render")}");
    }

    private static RenderResult Render(FrameworkElement content, string pngPath)
    {
        var host = new Border
        {
            Width = Width,
            Height = Height,
            Background = Palette.Brush("SurfaceBrush"),
            Child = content,
        };

        host.Measure(new Size(Width, Height));
        host.Arrange(new Rect(0, 0, Width, Height));
        host.UpdateLayout();

        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (FileStream fs = File.Create(pngPath))
        {
            encoder.Save(fs);
        }

        long pngBytes = new FileInfo(pngPath).Length;
        int nonWhitePixels = CountNonWhitePixels(bitmap);
        return new RenderResult(pngBytes, nonWhitePixels, pngBytes > MinimumPngBytes && nonWhitePixels > 0);
    }

    private static FrameworkElement BuildContent()
    {
        var panel = new Grid();
        panel.Children.Add(new Rectangle
        {
            Width = 480,
            Height = 260,
            Fill = new SolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xEB)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(48, 48, 0, 0),
        });
        panel.Children.Add(new TextBlock
        {
            Text = "TPNA_V2 offscreen render self-test",
            FontSize = 28,
            Foreground = Palette.Brush("TextPrimaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(48, 0, 0, 48),
        });
        return panel;
    }

    private static PrototypeResult CreateResultsFixture()
    {
        var stocks = ImmutableArray.Create(
            Stock(1, 5, sharedCut: true),
            Stock(2, 5, sharedCut: false),
            Stock(3, 5, sharedCut: false),
            Stock(4, 4, sharedCut: false));

        return new PrototypeResult(
            new PrototypeRunSettings("ffd", 6000, 12, 4, 25, "STEP", 2),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(new JobReport(
                "job-1", "40x40x4", stocks, ImmutableArray.Create<UnplacedPart>(), 19000.0 / 24000.0)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);
    }

    private static StockRow Stock(int index, int count, bool sharedCut)
    {
        var rows = ImmutableArray.CreateBuilder<PlacedRow>(count);
        for (int i = 0; i < count; i++)
        {
            rows.Add(new PlacedRow(
                $"s{index}p{i + 1}",
                $"def-{index}",
                1000,
                i * 1000,
                sharedCut && i == 1 ? $"s{index}p1" : null));
        }

        return new StockRow(index, rows.ToImmutable(), 6000 - count * 1000, sharedCut ? 1 : 0);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T descendant in Descendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>
    /// Counts only the elements the bar template tags: the capacity track, the part rectangles
    /// and the shared-cut marks share one visual tree, so the tag is what tells them apart.
    /// </summary>
    private static int CountTagged<T>(ResultsView resultsView, string tag)
        where T : FrameworkElement =>
        Descendants<StockBar>(resultsView)
            .SelectMany(bar => Descendants<T>(bar))
            .Count(element => string.Equals(element.Tag as string, tag, StringComparison.Ordinal));

    private static int CountNonWhitePixels(RenderTargetBitmap bitmap)
    {
        int stride = Width * 4;
        byte[] pixels = new byte[stride * Height];
        bitmap.CopyPixels(pixels, stride, 0);

        int nonWhite = 0;
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            // Pbgra32: B, G, R, A.
            if (pixels[offset] != 0xFF || pixels[offset + 1] != 0xFF || pixels[offset + 2] != 0xFF)
            {
                nonWhite++;
            }
        }

        return nonWhite;
    }

    private readonly record struct RenderResult(long Bytes, int NonWhitePixels, bool Pass);
}
