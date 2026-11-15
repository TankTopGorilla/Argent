using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Controls;
using TPNA_V2.Desktop.ViewModels;
using TPNA_V2.Desktop.Views;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Desktop.Tests;

/// <summary>
/// Renders the real Preview screen offscreen, the way <c>SelfTest</c> does, and reads the viewport
/// the screen actually built. This is the test that covers the seam <see cref="PreviewViewModelTests"/>
/// cannot see: a payload going into the view model is not the same thing as geometry reaching the
/// viewport. If the <c>Scene</c> binding is removed, a well-tested view model still passes and this
/// fails — which is exactly the HD-1 failure mode.
/// </summary>
public sealed class PreviewViewRenderTests
{
    private const int Width = 1200;
    private const int Height = 800;

    [Fact]
    public void Preview_view_renders_the_payload_bodies_onto_the_viewport()
    {
        var scene = new SceneRender();

        var thread = new Thread(() =>
        {
            try
            {
                var viewModel = new PreviewViewModel(
                    () => PreviewMeshLoad.Ok(PreviewMeshSynthetic.CreateMesh()),
                    PreviewMeshSynthetic.CreateResult);
                viewModel.Refresh();

                var view = new PreviewView { DataContext = viewModel };
                var host = new Border
                {
                    Width = Width,
                    Height = Height,
                    Background = Brushes.White,
                    Child = view,
                };

                host.Measure(new Size(Width, Height));
                host.Arrange(new Rect(0, 0, Width, Height));
                host.UpdateLayout();

                scene.Bodies = view.Viewport3DControl.BodyCount;
                scene.Cuts = view.Viewport3DControl.CutCount;
                scene.Triangles = view.Viewport3DControl.TriangleCount;
                scene.CameraDistance = view.Viewport3DControl.CameraDistance;

                var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);
                scene.NonWhitePixels = CountNonWhite(bitmap);
                scene.PngBytes = SaveAndMeasure(bitmap);
                scene.LegendRows = Descendants<StackPanel>(view)
                    .Count(p => string.Equals(p.Tag as string, "preview-legend", StringComparison.Ordinal));
                scene.StockRows = Descendants<ListBox>(view)
                    .Count(l => string.Equals(l.Tag as string, "preview-stock-list", StringComparison.Ordinal));
            }
            catch (Exception ex)
            {
                scene.Failure = ex;
            }
        });

        Run(thread);

        Assert.Null(scene.Failure);
        Assert.Equal(3, scene.Bodies);
        Assert.Equal(1, scene.Cuts);
        Assert.Equal(PreviewMeshSynthetic.TotalTriangles, scene.Triangles);
        Assert.Equal(76, scene.Triangles);
        Assert.True(scene.CameraDistance > 0, "the camera was never fitted to the bar");
        Assert.True(scene.PngBytes > 1024, $"the render produced {scene.PngBytes} bytes");
        Assert.True(scene.NonWhitePixels > 5000, $"the render was nearly blank: {scene.NonWhitePixels} non-white pixels");
        Assert.Equal(2, scene.LegendRows);
        Assert.Equal(1, scene.StockRows);
    }

    [Fact]
    public void Preview_view_shows_the_unavailable_message_and_no_bodies()
    {
        string message = string.Empty;
        int bodies = -1;
        int nonWhite = 0;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var viewModel = new PreviewViewModel(() => PreviewMeshJson.Read(
                    Path.Combine(Path.GetTempPath(), "tpna-absent-" + Guid.NewGuid().ToString("N"), "preview.json")));
                viewModel.Refresh();

                var view = new PreviewView { DataContext = viewModel };
                var host = new Border
                {
                    Width = Width,
                    Height = Height,
                    Background = Brushes.White,
                    Child = view,
                };

                host.Measure(new Size(Width, Height));
                host.Arrange(new Rect(0, 0, Width, Height));
                host.UpdateLayout();

                bodies = view.Viewport3DControl.BodyCount;
                message = Descendants<TextBlock>(view)
                    .Where(t => string.Equals(t.Tag as string, "preview-unavailable", StringComparison.Ordinal))
                    .Select(t => t.Text)
                    .FirstOrDefault() ?? string.Empty;

                var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);
                nonWhite = CountNonWhite(bitmap);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        Run(thread);

        Assert.Null(failure);
        Assert.Equal(0, bodies);
        Assert.StartsWith(PreviewMeshLoad.UnavailableMessage, message, StringComparison.Ordinal);
        Assert.True(nonWhite > 1000, $"the screen drew nothing at all: {nonWhite} non-white pixels");
    }

    [Fact]
    public void Nest_viewport_zooms_to_the_parts_and_back_to_the_whole_bar()
    {
        double whole = 0;
        double detail = 0;
        double reset = 0;
        double wholeTarget = 0;
        double detailTarget = 0;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var viewport = new NestViewport { Scene = PreviewSceneBuilder.Build(PreviewMeshSynthetic.CreateMesh().Stocks[0], new[] { 300d }) };
                var host = new Border { Width = 900, Height = 560, Child = viewport };
                host.Measure(new Size(900, 560));
                host.Arrange(new Rect(0, 0, 900, 560));
                host.UpdateLayout();

                whole = viewport.CameraDistance;
                wholeTarget = viewport.TargetXMm;

                viewport.FitDetail();
                detail = viewport.CameraDistance;
                detailTarget = viewport.TargetXMm;

                viewport.ResetView();
                reset = viewport.CameraDistance;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        Run(thread);

        Assert.Null(failure);
        Assert.True(whole > 0, "the whole-bar view never got a distance");
        Assert.True(detail < whole * 0.75, $"zoom to parts did not zoom in: {detail} vs {whole}");
        Assert.True(reset > detail, $"reset did not go back out: {reset} vs {detail}");
        Assert.Equal(300d, wholeTarget, 3);
        Assert.True(detailTarget < wholeTarget, "the detail view did not move towards the parts");
    }

    [Fact]
    public void A_long_bar_opens_whole_and_zooms_to_its_parts_on_request()
    {
        // CONTRACT CHANGED 2026-11-15 after rendering the real 19-part job. The opening view used to
        // be the parts, on the argument that a 150:1 bar whole is a hairline. The render showed the
        // actual cost: the camera framed a 320 mm window while the drawing still held the full
        // 1840 mm first part, so the bar and the stock outline both left the viewport at the right
        // edge - no end face and no remnant, which reads as a rendering bug in a view whose whole
        // purpose is showing the nest. The overview is also where the information is.
        // What must stay true: "Zoom to parts" really is closer than the overview.
        double opening = 0;
        double whole = 0;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var stock = new PreviewStockMesh(
                    "job-long", 1, "long_001.step", 6000,
                    new[]
                    {
                        new PreviewBodyMesh("P1#1", "P1", 0, 0, 160,
                            PreviewMeshSynthetic.CreateMesh().Stocks[0].Bodies[1].Vertices,
                            PreviewMeshSynthetic.CreateMesh().Stocks[0].Bodies[1].Indices),
                    });
                var scene = PreviewSceneBuilder.Build(stock, Array.Empty<double>());
                var viewport = new NestViewport { Scene = scene };
                var host = new Border { Width = 900, Height = 560, Child = viewport };
                host.Measure(new Size(900, 560));
                host.Arrange(new Rect(0, 0, 900, 560));
                host.UpdateLayout();

                opening = viewport.CameraDistance;
                viewport.FitWholeBar();
                whole = viewport.CameraDistance;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        Run(thread);

        Assert.Null(failure);
        Assert.True(whole > 0, "the whole-bar view never got a distance");
        Assert.Equal(whole, opening, 3);

        // The button is not decorative: Framing the parts must actually get closer than the overview.
        double detail = 0;
        var detailThread = new Thread(() =>
        {
            var stock = new PreviewStockMesh(
                "job-long", 1, "long_001.step", 6000,
                new[]
                {
                    new PreviewBodyMesh("P1#1", "P1", 0, 0, 160,
                        PreviewMeshSynthetic.CreateMesh().Stocks[0].Bodies[1].Vertices,
                        PreviewMeshSynthetic.CreateMesh().Stocks[0].Bodies[1].Indices),
                });
            var scene = PreviewSceneBuilder.Build(stock, Array.Empty<double>());
            var viewport = new NestViewport { Scene = scene };
            var host = new Border { Width = 900, Height = 560, Child = viewport };
            host.Measure(new Size(900, 560));
            host.Arrange(new Rect(0, 0, 900, 560));
            host.UpdateLayout();
            viewport.FitDetail();
            detail = viewport.CameraDistance;
        });
        Run(detailThread);
        Assert.True(detail < whole * 0.5, $"\"Zoom to parts\" did not get closer than the overview: {detail} vs {whole}");
    }

    private static void Run(Thread thread)
    {
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    private static int CountNonWhite(RenderTargetBitmap bitmap)
    {
        byte[] pixels = new byte[Width * Height * 4];
        bitmap.CopyPixels(pixels, Width * 4, 0);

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

    private static int SaveAndMeasure(RenderTargetBitmap bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string path = Path.Combine(Path.GetTempPath(), "tpna-preview-" + Guid.NewGuid().ToString("N") + ".png");
        using (FileStream stream = File.Create(path))
        {
            encoder.Save(stream);
        }

        int bytes = (int)new FileInfo(path).Length;
        File.Delete(path);
        return bytes;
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

    private sealed class SceneRender
    {
        public int Bodies { get; set; } = -1;

        public int Cuts { get; set; } = -1;

        public int Triangles { get; set; } = -1;

        public int LegendRows { get; set; } = -1;

        public int StockRows { get; set; } = -1;

        public int NonWhitePixels { get; set; }

        public int PngBytes { get; set; }

        public double CameraDistance { get; set; }

        public Exception? Failure { get; set; }
    }
}
