using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Argent.Application;
using Argent.Desktop.Controls;
using Argent.Desktop.ViewModels;
using Argent.Desktop.Views;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.Tests;

/// <summary>
/// Renders the real Preview screen offscreen, the way <c>SelfTest</c> does, and reads the viewport
/// the screen actually built. This is the test that covers the seam <see cref="PreviewViewModelTests"/>
/// cannot see: a payload going into the view model is not the same thing as geometry reaching the
/// viewport. If the <c>Scene</c> binding is removed, a well-tested view model still passes and this
/// fails — which is exactly the HD-1 failure mode.
/// </summary>
[Collection("WpfSta")]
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
                    Path.Combine(Path.GetTempPath(), "argent-absent-" + Guid.NewGuid().ToString("N"), "preview.json")));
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

    [Fact]
    public void Nest_viewport_pan_by_mm_moves_target_and_clamps_to_bar_bounds()
    {
        double initial = 0;
        double panned = 0;
        double clampedHigh = 0;
        double clampedLow = 0;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var scene = PreviewSceneBuilder.Build(PreviewMeshSynthetic.CreateMesh().Stocks[0], Array.Empty<double>());
                var viewport = new NestViewport { Scene = scene };
                var host = new Border { Width = 900, Height = 560, Child = viewport };
                host.Measure(new Size(900, 560));
                host.Arrange(new Rect(0, 0, 900, 560));
                host.UpdateLayout();

                initial = viewport.TargetXMm;
                viewport.PanByMm(120);
                panned = viewport.TargetXMm;

                viewport.PanByMm(10000);
                clampedHigh = viewport.TargetXMm;

                viewport.PanByMm(-10000);
                clampedLow = viewport.TargetXMm;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        Run(thread);

        Assert.Null(failure);
        Assert.Equal(300d, initial, 3);
        Assert.Equal(420d, panned, 3);
        Assert.Equal(600d, clampedHigh, 3);
        Assert.Equal(0d, clampedLow, 3);
    }

    [Fact]
    public void FitDetail_frames_part_frame_and_short_bars_inside_axis_bounds()
    {
        double partTarget = double.NaN;
        double partDist = double.NaN;
        double shortTarget = double.NaN;
        double shortDist = double.NaN;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                // Single-part frame centered on [-LengthMm/2, +LengthMm/2].
                PreviewMeshFile partPayload = PreviewMeshFile.Create(
                    new PreviewStockMesh("part", 1, "part.step", 1200, new[] { PreviewMeshSynthetic.CreateMesh().Stocks[0].Bodies[0] }));
                PreviewSceneView partScene = PreviewSceneBuilder.BuildPart(partPayload);
                var partViewport = new NestViewport { Scene = partScene };
                var partHost = new Border { Width = 900, Height = 560, Child = partViewport };
                partHost.Measure(new Size(900, 560));
                partHost.Arrange(new Rect(0, 0, 900, 560));
                partHost.UpdateLayout();
                partViewport.FitDetail();
                partTarget = partViewport.TargetXMm;
                partDist = partViewport.CameraDistance;

                // Short bar shorter than MinimumDetailWindowMm (600 mm).
                PreviewMeshFile shortPayload = PreviewMeshFile.Create(
                    new PreviewStockMesh("short", 1, "short.step", 240, new[] { PreviewMeshSynthetic.CreateMesh().Stocks[0].Bodies[0] }));
                PreviewSceneView shortScene = PreviewSceneBuilder.Build(shortPayload.Stocks[0], Array.Empty<double>());
                var shortViewport = new NestViewport { Scene = shortScene };
                var shortHost = new Border { Width = 900, Height = 560, Child = shortViewport };
                shortHost.Measure(new Size(900, 560));
                shortHost.Arrange(new Rect(0, 0, 900, 560));
                shortHost.UpdateLayout();
                shortViewport.FitDetail();
                shortTarget = shortViewport.TargetXMm;
                shortDist = shortViewport.CameraDistance;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        Run(thread);

        Assert.Null(failure);
        Assert.InRange(partTarget, -600d, 600d);
        Assert.True(double.IsFinite(partDist) && partDist > 0);
        Assert.Equal(120d, shortTarget, 3);
        Assert.True(double.IsFinite(shortDist) && shortDist > 0);
    }

    [Fact]
    public void Nest_viewport_focus_interval_frames_parts_along_the_bar_and_zooms_in()
    {
        double wholeDistance = 0;
        double part2Target = 0;
        double part2Distance = 0;
        double part3Target = 0;
        double part3Distance = 0;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                PreviewBodyMesh template = PreviewMeshSynthetic.CreateMesh().Stocks[0].Bodies[1];
                var stock = new PreviewStockMesh(
                    "job-long", 1, "long_001.step", 6000,
                    new[]
                    {
                        new PreviewBodyMesh("P1#1", "P1", 0, 0, 500, template.Vertices, template.Indices),
                        new PreviewBodyMesh("P2#1", "P2", 0, 1200, 500, template.Vertices, template.Indices),
                        new PreviewBodyMesh("P3#1", "P3", 0, 3500, 100, template.Vertices, template.Indices),
                    });
                var viewport = new NestViewport { Scene = PreviewSceneBuilder.Build(stock, Array.Empty<double>()) };
                var host = new Border { Width = 900, Height = 560, Child = viewport };
                host.Measure(new Size(900, 560));
                host.Arrange(new Rect(0, 0, 900, 560));
                host.UpdateLayout();

                wholeDistance = viewport.CameraDistance;

                viewport.FocusInterval(1200, 500);
                part2Target = viewport.TargetXMm;
                part2Distance = viewport.CameraDistance;

                viewport.FocusInterval(3500, 100);
                part3Target = viewport.TargetXMm;
                part3Distance = viewport.CameraDistance;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        Run(thread);

        Assert.Null(failure);
        Assert.Equal(1450d, part2Target, 3);
        Assert.True(part2Distance < wholeDistance * 0.4, $"FocusInterval did not zoom to part 2: {part2Distance} vs {wholeDistance}");
        Assert.Equal(3550d, part3Target, 3);
        Assert.True(part3Distance < wholeDistance * 0.25, $"FocusInterval did not zoom to short part 3: {part3Distance} vs {wholeDistance}");
    }

    [Fact]
    public void Nest_viewport_highlights_selected_instance_and_part_and_supports_color_by_part()
    {
        int initialHighlighted = -1;
        int instanceHighlighted = -1;
        int partHighlighted = -1;
        int colorByPartBodies = -1;
        int colorByPartTriangles = -1;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var scene = PreviewSceneBuilder.Build(PreviewMeshSynthetic.CreateMesh().Stocks[0], new[] { 300d });
                var viewport = new NestViewport { Scene = scene };

                initialHighlighted = viewport.HighlightedBodyCount;

                viewport.SelectedInstanceId = scene.Bodies[1].InstanceId;
                instanceHighlighted = viewport.HighlightedBodyCount;

                viewport.SelectedInstanceId = null;
                viewport.SelectedPartId = scene.Bodies[1].PartId; // 2 tube instances share this PartId
                partHighlighted = viewport.HighlightedBodyCount;

                viewport.SelectedPartId = null;
                viewport.ColorByPart = true;
                colorByPartBodies = viewport.BodyCount;
                colorByPartTriangles = viewport.TriangleCount;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        Run(thread);

        Assert.Null(failure);
        Assert.Equal(0, initialHighlighted);
        Assert.Equal(1, instanceHighlighted);
        Assert.Equal(2, partHighlighted);
        Assert.Equal(3, colorByPartBodies);
        Assert.Equal(76, colorByPartTriangles);
    }

    [Fact]
    public void Preview_view_wires_focus_interval_from_view_model_to_viewport()
    {
        double targetAfterNext = 0;
        int highlightedAfterNext = -1;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var viewModel = new PreviewViewModel(
                    () => PreviewMeshLoad.Ok(PreviewMeshSynthetic.CreateMesh()),
                    PreviewMeshSynthetic.CreateResult);
                viewModel.Refresh();

                var view = new PreviewView { DataContext = viewModel };
                var host = new Border { Width = Width, Height = Height, Background = Brushes.White, Child = view };
                host.Measure(new Size(Width, Height));
                host.Arrange(new Rect(0, 0, Width, Height));
                host.UpdateLayout();

                // Synthetic bodies: [0]=start 0 len 120, [1]=start 140 len 160 (center 220), [2]=start 300 len 160 (center 380).
                viewModel.NextPartCommand.Execute(null);
                viewModel.NextPartCommand.Execute(null);

                targetAfterNext = view.Viewport3DControl.TargetXMm;
                highlightedAfterNext = view.Viewport3DControl.HighlightedBodyCount;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        Run(thread);

        Assert.Null(failure);
        Assert.Equal(220d, targetAfterNext, 3);
        Assert.Equal(1, highlightedAfterNext);
    }

    [Fact]
    public void Nest_viewport_uses_rgb_scaled_non_white_ambient_light_and_studio_directional_rig()
    {
        Color? ambientColor = null;
        int directionalCount = 0;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var scene = PreviewSceneBuilder.Build(PreviewMeshSynthetic.CreateMesh().Stocks[0], new[] { 300d });
                var viewport = new NestViewport { Scene = scene };

                foreach (Model3D model in viewport.SceneRoot.Children)
                {
                    if (model is AmbientLight ambient)
                    {
                        ambientColor = ambient.Color;
                    }
                    else if (model is DirectionalLight)
                    {
                        directionalCount++;
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        Run(thread);

        Assert.Null(failure);
        Assert.NotNull(ambientColor);
        Assert.True(
            ambientColor!.Value.R < 128 && ambientColor.Value.G < 128 && ambientColor.Value.B < 128,
            $"ambient light RGB must be attenuated (WPF Media3D ignores alpha), got {ambientColor.Value}");
        Assert.True(directionalCount >= 3, $"expected 3-point studio directional rig, got {directionalCount}");
    }

    [Fact]
    public void Nest_viewport_build_body_mesh_unshares_vertices_and_computes_finite_unit_normals()
    {
        int positionCount = 0;
        int normalCount = 0;
        bool allUnitAndFinite = false;
        Vector3D firstNormal = default;
        Vector3D secondNormal = default;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                // Two perpendicular triangles sharing vertices 0 & 1 (a 90° corner), plus a degenerate triangle.
                float[] positions =
                {
                    0, 0, 0,
                    10, 0, 0,
                    0, 10, 0,
                    0, 0, 10,
                };
                int[] indices =
                {
                    0, 1, 2, // +Z face
                    0, 3, 1, // +Y face (shares edge 0-1)
                    0, 0, 0, // degenerate
                };
                var body = new PreviewBodyView("P1#1", "P1", 0, 0, 10, positions, indices);
                MeshGeometry3D mesh = NestViewport.BuildBodyMesh(body);

                positionCount = mesh.Positions.Count;
                normalCount = mesh.Normals.Count;
                firstNormal = mesh.Normals[0];
                secondNormal = mesh.Normals[3];

                allUnitAndFinite = mesh.Normals.All(n =>
                    double.IsFinite(n.X) && double.IsFinite(n.Y) && double.IsFinite(n.Z) &&
                    Math.Abs(n.Length - 1.0) < 1e-6);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        Run(thread);

        Assert.Null(failure);
        Assert.Equal(9, positionCount); // 3 triangles * 3 unshared vertices
        Assert.Equal(9, normalCount);
        Assert.True(allUnitAndFinite, "every triangle vertex must have a finite unit normal");
        Assert.Equal(1.0, firstNormal.Z, 5);
        Assert.Equal(1.0, secondNormal.Y, 5);
    }

    [Fact]
    public void Nest_viewport_horizontal_orbit_drag_right_decreases_yaw_and_pitch_stays_natural()
    {
        double initialYaw = 0;
        double yawAfterRightDrag = 0;
        double initialPitch = 0;
        double pitchAfterDownDrag = 0;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var scene = PreviewSceneBuilder.Build(PreviewMeshSynthetic.CreateMesh().Stocks[0], Array.Empty<double>());
                var viewport = new NestViewport { Scene = scene };
                var host = new Border { Width = 900, Height = 560, Child = viewport };
                host.Measure(new Size(900, 560));
                host.Arrange(new Rect(0, 0, 900, 560));
                host.UpdateLayout();

                initialYaw = viewport.YawDegrees;
                initialPitch = viewport.PitchDegrees;

                viewport.ApplyOrbitDrag(deltaX: 50, deltaY: 0);
                yawAfterRightDrag = viewport.YawDegrees;

                viewport.ApplyOrbitDrag(deltaX: 0, deltaY: 30);
                pitchAfterDownDrag = viewport.PitchDegrees;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        Run(thread);

        Assert.Null(failure);
        Assert.True(
            yawAfterRightDrag < initialYaw,
            $"dragging right (deltaX > 0) must decrease YawDegrees so the part turns right, got {initialYaw} -> {yawAfterRightDrag}");
        Assert.Equal(initialYaw - 20.0, yawAfterRightDrag, 5);
        Assert.True(
            pitchAfterDownDrag > initialPitch,
            $"dragging down (deltaY > 0) must increase PitchDegrees, got {initialPitch} -> {pitchAfterDownDrag}");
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
        string path = Path.Combine(Path.GetTempPath(), "argent-preview-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            using (FileStream stream = File.Create(path))
            {
                encoder.Save(stream);
            }

            return (int)new FileInfo(path).Length;
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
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
