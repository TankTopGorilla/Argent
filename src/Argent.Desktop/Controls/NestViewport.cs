using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Argent.Desktop.Themes;
using Argent.Desktop.ViewModels;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.Controls;

/// <summary>
/// The 3D viewport: one stock bar with its real part geometry, drawn with WPF's own
/// <see cref="Viewport3D"/> — no third-party renderer, no CAD kernel, no package reference.
///
/// <para><b>What it knows.</b> Nothing but floats. <see cref="Scene"/> is a
/// <see cref="PreviewSceneView"/> built from the worker's payload; this control turns those numbers
/// into <see cref="MeshGeometry3D"/>s and never asks where they came from. That is the whole isolation
/// argument in one sentence: the UI cannot load a STEP file because it has no code that could.</para>
///
/// <para><b>Frame.</b> The stock runs along <c>+X</c> from 0 to its length, the section is centred on
/// Y/Z, and Z is up — the frame the payload states (axis "x", up "z").</para>
/// </summary>
public sealed class NestViewport : Grid
{
    /// <summary>Camera field of view (horizontal), in degrees.</summary>
    public const double FieldOfViewDegrees = 45;

    /// <summary>Margin around the opening distance, so the bar never touches the frame.</summary>
    private const double FitMargin = 1.25;

    /// <summary>How far the envelope stands off the section, so it reads as an envelope.</summary>
    private const double EnvelopeMarginMm = 2;

    /// <summary>Thickness of an envelope edge bar and of a shared-cut slab (mm).</summary>
    private const double EdgeThicknessMm = 1.2;
    private const double CutThicknessMm = 2.5;

    /// <summary>Default orbit angles: a three-quarter view from above and to one side.</summary>
    private const double DefaultYawDegrees = -62;
    private const double DefaultPitchDegrees = 26;

    private const double MinPitchDegrees = -85;
    private const double MaxPitchDegrees = 85;

    public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(
        nameof(Scene),
        typeof(PreviewSceneView),
        typeof(NestViewport),
        new PropertyMetadata(null, OnSceneChanged));

    public static readonly DependencyProperty SelectedInstanceIdProperty = DependencyProperty.Register(
        nameof(SelectedInstanceId),
        typeof(string),
        typeof(NestViewport),
        new PropertyMetadata(null, OnVisualOptionsChanged));

    public static readonly DependencyProperty SelectedPartIdProperty = DependencyProperty.Register(
        nameof(SelectedPartId),
        typeof(string),
        typeof(NestViewport),
        new PropertyMetadata(null, OnVisualOptionsChanged));

    public static readonly DependencyProperty ColorByPartProperty = DependencyProperty.Register(
        nameof(ColorByPart),
        typeof(bool),
        typeof(NestViewport),
        new PropertyMetadata(false, OnVisualOptionsChanged));

    private enum DragMode
    {
        None,
        Orbit,
        Pan,
    }

    private readonly Viewport3D _viewport = new();
    private readonly PerspectiveCamera _camera = new() { FieldOfView = FieldOfViewDegrees };
    private readonly Model3DGroup _root = new();
    private double _yawDegrees = DefaultYawDegrees;
    private double _pitchDegrees = DefaultPitchDegrees;

    /// <summary>Shortest bar window "zoom to parts" ever fits, so a small part still reads (mm).</summary>
    private const double MinimumDetailWindowMm = 240;

    /// <summary>How many section heights the detail window spans.</summary>
    private const double DetailSectionSpan = 8;

    private double _distance = 1000;
    private double _fitDistance = 1000;
    private double _windowStartMm;
    private double _windowMm = 1;
    private bool _fitted;

    private Point _dragOrigin;
    private double _dragYaw;
    private double _dragPitch;
    private double _dragTargetX;
    private DragMode _dragMode;
    private MouseButton _dragButton;

    public NestViewport()
    {
        Background = Palette.Brush("ViewportBackgroundBrush"); // hit-testable: the viewport itself takes no input
        ClipToBounds = true;

        _viewport.Camera = _camera;
        _viewport.IsHitTestVisible = false;
        _viewport.Children.Add(new ModelVisual3D { Content = _root });
        Children.Add(_viewport);
    }

    /// <summary>The 3D scene graph root, exposed internally so unit tests can inspect lights and meshes.</summary>
    internal Model3DGroup SceneRoot => _root;

    /// <summary>The stock on screen; null shows nothing (the view reports why instead).</summary>
    public PreviewSceneView? Scene
    {
        get => (PreviewSceneView?)GetValue(SceneProperty);
        set => SetValue(SceneProperty, value);
    }

    /// <summary>Optional placed instance id to highlight in <c>SelectedPartBrush</c>.</summary>
    public string? SelectedInstanceId
    {
        get => (string?)GetValue(SelectedInstanceIdProperty);
        set => SetValue(SelectedInstanceIdProperty, value);
    }

    /// <summary>Optional part id whose instances should be highlighted in <c>SelectedPartBrush</c>.</summary>
    public string? SelectedPartId
    {
        get => (string?)GetValue(SelectedPartIdProperty);
        set => SetValue(SelectedPartIdProperty, value);
    }

    /// <summary>When true, each distinct part id draws in its own colour from <see cref="PreviewPalette.DistinctArgbAt"/>.</summary>
    public bool ColorByPart
    {
        get => (bool)GetValue(ColorByPartProperty);
        set => SetValue(ColorByPartProperty, value);
    }

    /// <summary>Bodies actually built into the viewport — the invariant a render test can read.</summary>
    public int BodyCount { get; private set; }

    /// <summary>Bodies currently rendered with the selection highlight material.</summary>
    public int HighlightedBodyCount { get; private set; }

    /// <summary>Shared-cut slabs built into the viewport.</summary>
    public int CutCount { get; private set; }

    /// <summary>Bodies currently rendered as clamp-recovered tail pieces.</summary>
    public int TailBodyCount { get; private set; }

    /// <summary>True when the physical right clamp boundary wireframe is drawn on the bar.</summary>
    public bool HasClampBoundaryMarker { get; private set; }

    /// <summary>Triangles in the part geometry only (envelope and cut slabs excluded).</summary>
    public int TriangleCount { get; private set; }

    /// <summary>The camera's orbit yaw in degrees, for tests and the reset button.</summary>
    public double YawDegrees
    {
        get => _yawDegrees;
        private set
        {
            _yawDegrees = value;
            UpdateCamera();
        }
    }

    /// <summary>The camera's orbit pitch in degrees.</summary>
    public double PitchDegrees
    {
        get => _pitchDegrees;
        private set
        {
            _pitchDegrees = value;
            UpdateCamera();
        }
    }

    /// <summary>Distance from the camera to the middle of the bar.</summary>
    public double CameraDistance
    {
        get => _distance;
        private set
        {
            _distance = value;
            UpdateCamera();
        }
    }

    /// <summary>
    /// Back to a level three-quarter view of the WHOLE bar — remnant included. This is the button an
    /// operator presses when they have zoomed themselves somewhere unhelpful.
    /// </summary>
    public void ResetView()
    {
        _yawDegrees = DefaultYawDegrees;
        _pitchDegrees = DefaultPitchDegrees;
        FitWholeBar();
    }

    /// <summary>
    /// The view a scene OPENS on: always the WHOLE bar.
    ///
    /// <para><b>Changed 2026-11-15 after looking at the render, not at the tests.</b> This used to
    /// open on the parts for any bar above a 40:1 length-to-section ratio, on the argument that a
    /// 6 m bar of 40 mm section is 150:1 and a whole-bar view is a hairline. Rendering the real
    /// 19-part job showed what that actually looks like: the camera frames a 320 mm window while the
    /// drawing still contains the full 1840 mm first part, so both the bar and the stock outline
    /// leave the viewport at the right edge - no end face, no remnant, indistinguishable from a
    /// rendering bug. The overview also happens to be where the information is: the layout and the
    /// 60 mm remnant. A hairline is the honest picture of a 150:1 bar, and "Zoom to parts" is one
    /// button away for a cope or a miter.</para>
    /// </summary>
    public void FitOpening()
    {
        _yawDegrees = DefaultYawDegrees;
        _pitchDegrees = DefaultPitchDegrees;

        if (Scene is null) return;

        FitWholeBar();
    }

    /// <summary>
    /// Frames the whole bar. At 6000 mm long and 40 mm wide, one pixel of this view is about
    /// 8 mm of steel: the overview is where the remnant lives, not where a cope is legible.
    /// </summary>
    public void FitWholeBar()
    {
        PreviewSceneView? scene = Scene;
        if (scene is null) return;

        double length = Math.Max(1, scene.LengthMm);
        double start = scene.IsPartFrame ? -length / 2 : 0;
        FitWindow(start, length);
    }

    /// <summary>
    /// Frames the first part closely enough that its geometry is legible (a cope, a miter, a bore).
    /// The wheel zooms from here; this exists because the whole-bar view of a 6 m bar is 150:1 and
    /// nothing about a 40 mm section survives that scale.
    /// </summary>
    public void FitDetail()
    {
        PreviewSceneView? scene = Scene;
        if (scene is null) return;

        (double minX, double maxX) = AxisBounds(scene);
        double barSpan = Math.Max(1, maxX - minX);
        double sectionMm = Math.Max(scene.HalfYMm, scene.HalfZMm) * 2;
        double windowMm = Math.Min(barSpan, Math.Max(MinimumDetailWindowMm, sectionMm * DetailSectionSpan));

        double desiredStart = scene.Bodies.Length > 0
            ? scene.Bodies[0].StartMm - (windowMm * 0.1)
            : minX;
        double maxStart = Math.Max(minX, maxX - windowMm);
        FitWindow(Math.Clamp(desiredStart, minX, maxStart), windowMm);
    }

    /// <summary>Station the camera looks at, in stock-local millimetres.</summary>
    public double TargetXMm => _targetX;

    private double _targetX;

    /// <summary>Frames a station window: [<paramref name="startMm"/>, start + length].</summary>
    public void FitWindow(double startMm, double windowMm)
    {
        PreviewSceneView? scene = Scene;
        if (scene is null) return;

        _windowStartMm = startMm;
        _windowMm = Math.Max(1, windowMm);
        _targetX = startMm + (_windowMm / 2);
        _fitted = true;
        FitCamera();
    }

    /// <summary>
    /// Pans the camera target along the bar's X axis by <paramref name="deltaXMm"/>,
    /// clamped to the bar bounds so the camera never drifts off into empty space.
    /// </summary>
    public void PanByMm(double deltaXMm)
    {
        PreviewSceneView? scene = Scene;
        if (scene is null || !double.IsFinite(deltaXMm)) return;

        (double minX, double maxX) = AxisBounds(scene);
        _targetX = Math.Clamp(_targetX + deltaXMm, minX, maxX);
        UpdateCamera();
    }

    /// <summary>
    /// Frames an axial interval [<paramref name="startMm"/>, start + length] with padding and a
    /// sensible minimum detail window so miters and copes on any part along the bar are legible.
    /// </summary>
    public void FocusInterval(double startMm, double lengthMm)
    {
        PreviewSceneView? scene = Scene;
        if (scene is null) return;

        double safeLength = Math.Max(0, lengthMm);
        double center = startMm + (safeLength / 2.0);
        double sectionMm = Math.Max(scene.HalfYMm, scene.HalfZMm) * 2.0;
        double minWindow = Math.Max(MinimumDetailWindowMm, sectionMm * 4.0);
        double pad = Math.Max(sectionMm * 0.75, safeLength * 0.15);
        double windowMm = Math.Max(minWindow, safeLength + (2.0 * pad));

        (double minX, double maxX) = AxisBounds(scene);
        double barLength = Math.Max(1, maxX - minX);
        windowMm = Math.Min(windowMm, barLength);

        double clampedCenter = Math.Clamp(center, minX, maxX);
        FitWindow(clampedCenter - (windowMm / 2.0), windowMm);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_fitted) FitCamera();
        else FitWholeBar();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Scene is null) return;

        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            BeginPan(e, MouseButton.Left);
        }
        else
        {
            BeginOrbit(e, MouseButton.Left);
        }
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (Scene is null) return;

        BeginPan(e, MouseButton.Right);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton == MouseButton.Middle && Scene is not null)
        {
            BeginPan(e, MouseButton.Middle);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragMode == DragMode.None) return;

        Point now = e.GetPosition(this);
        if (_dragMode == DragMode.Orbit)
        {
            ApplyOrbitDrag(_dragYaw, _dragPitch, now.X - _dragOrigin.X, now.Y - _dragOrigin.Y);
            e.Handled = true;
            return;
        }

        PreviewSceneView? scene = Scene;
        if (scene is null) return;

        double dx = now.X - _dragOrigin.X;
        double hHalf = Math.PI * FieldOfViewDegrees / 360.0;
        double visibleWidthMm = 2.0 * Math.Max(1, _distance) * Math.Tan(hHalf);
        double mmPerPixel = visibleWidthMm / Math.Max(1, ActualWidth);
        double yawRad = _yawDegrees * Math.PI / 180.0;
        // Continuous X projection of the camera's right vector (-sin(yaw), cos(yaw), 0):
        // smoothly scales to 0 when viewing end-on instead of flipping sign abruptly at 0°/180°.
        double rightX = -Math.Sin(yawRad);

        (double minX, double maxX) = AxisBounds(scene);
        _targetX = Math.Clamp(_dragTargetX - (rightX * dx * mmPerPixel), minX, maxX);
        UpdateCamera();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        EndDrag(e, MouseButton.Left);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        EndDrag(e, MouseButton.Right);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton == MouseButton.Middle)
        {
            EndDrag(e, MouseButton.Middle);
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragMode = DragMode.None;
    }

    /// <summary>
    /// Applies a mouse orbit drag delta from the current camera orientation: dragging right
    /// (<paramref name="deltaX"/> &gt; 0) decreases yaw so the part rotates right on screen, and
    /// dragging down (<paramref name="deltaY"/> &gt; 0) increases pitch to tilt the top toward the viewer.
    /// </summary>
    internal void ApplyOrbitDrag(double deltaX, double deltaY) =>
        ApplyOrbitDrag(_yawDegrees, _pitchDegrees, deltaX, deltaY);

    private void ApplyOrbitDrag(double startYaw, double startPitch, double deltaX, double deltaY)
    {
        _yawDegrees = startYaw - (deltaX * 0.4);
        _pitchDegrees = Math.Clamp(startPitch + (deltaY * 0.3), MinPitchDegrees, MaxPitchDegrees);
        UpdateCamera();
    }

    private void BeginOrbit(MouseButtonEventArgs e, MouseButton button)
    {
        _dragMode = DragMode.Orbit;
        _dragButton = button;
        _dragOrigin = e.GetPosition(this);
        _dragYaw = _yawDegrees;
        _dragPitch = _pitchDegrees;
        CaptureMouse();
        e.Handled = true;
    }

    private void BeginPan(MouseButtonEventArgs e, MouseButton button)
    {
        _dragMode = DragMode.Pan;
        _dragButton = button;
        _dragOrigin = e.GetPosition(this);
        _dragTargetX = _targetX;
        CaptureMouse();
        e.Handled = true;
    }

    private void EndDrag(MouseButtonEventArgs e, MouseButton button)
    {
        if (_dragMode == DragMode.None || _dragButton != button) return;

        _dragMode = DragMode.None;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (Scene is null) return;

        double factor = Math.Pow(0.85, e.Delta / 120.0);
        CameraDistance = Math.Clamp(_distance * factor, _fitDistance * 0.05, _fitDistance * 12);
        e.Handled = true;
    }

    private static void OnSceneChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (NestViewport)d;
        viewport.Rebuild();
        viewport.FitOpening();
    }

    private static void OnVisualOptionsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((NestViewport)d).Rebuild();
    }

    /// <summary>
    /// Rebuilds the whole 3D tree from the scene. Called on a scene change only: the vertex arrays
    /// are copied into frozen WPF geometry once, so orbiting never touches them again.
    /// </summary>
    private void Rebuild()
    {
        _root.Children.Clear();
        BodyCount = 0;
        HighlightedBodyCount = 0;
        TailBodyCount = 0;
        HasClampBoundaryMarker = false;
        CutCount = 0;
        TriangleCount = 0;

        PreviewSceneView? scene = Scene;
        if (scene is null) return;

        double halfY = scene.HalfYMm + EnvelopeMarginMm;
        double halfZ = scene.HalfZMm + EnvelopeMarginMm;

        // Studio 3-point CAD lighting + subtle rim bounce. WPF Media3D lights ignore the alpha
        // channel completely, so intensity MUST be encoded in RGB values (never ARGB with 0xFF RGB).
        _root.Children.Add(new AmbientLight(Color.FromRgb(0x34, 0x3B, 0x48)));
        _root.Children.Add(new DirectionalLight(Color.FromRgb(0xD8, 0xDF, 0xEC), new Vector3D(-0.45, -0.75, -0.85)));
        _root.Children.Add(new DirectionalLight(Color.FromRgb(0x5A, 0x6A, 0x82), new Vector3D(0.75, 0.55, -0.25)));
        _root.Children.Add(new DirectionalLight(Color.FromRgb(0x30, 0x3C, 0x4E), new Vector3D(0.15, 0.35, 0.90)));

        // A single un-placed part preview (Frame="part") has no stock bar, no remnant, and no
        // neighbour seams — drawing a stock envelope or remnant over it would describe a bar that
        // does not exist (PartPreviewMesher.cs remarks).
        if (!scene.IsPartFrame)
        {
            // The stock as an OUTLINE, not a glass volume. A translucent box drawn over the parts is
            // opaque to them in WPF's painter-sorted 3D (measured: the bodies vanished the moment the
            // 10 % surface was added), and an outline reads better anyway: the empty tail inside it IS
            // the remnant.
            AddEdges(0, scene.LengthMm, halfY, halfZ);
            AddRemnant(scene, halfY, halfZ);
            if (scene.RightClampDeadzoneMm > 0 && scene.LengthMm > 0)
            {
                AddClampBoundary(scene, halfY, halfZ);
            }

            Material cut = Solid(Palette.Color("CutMarkBrush"));
            foreach (double station in scene.SharedCutsXmm)
            {
                _root.Children.Add(Box(
                    station - (CutThicknessMm / 2), station + (CutThicknessMm / 2),
                    -(halfY + 1), halfY + 1, -(halfZ + 1), halfZ + 1,
                    cut));
                CutCount++;
            }

            // Seams between adjacent non-shared bodies: draw a thin hollow perimeter ring (never a
            // solid slab across the cross-section) so hollow bores stay open, miter overlaps aren't
            // plugged, and shared-cut stations never Z-fight with the red shared-cut marker.
            Material seam = Solid(Palette.Color("NestedSeamBrush"));
            for (int i = 1; i < scene.Bodies.Length; i++)
            {
                PreviewBodyView body = scene.Bodies[i];
                if (body.StartMm <= 0.5) continue;
                if (scene.SharedCutsXmm.Any(cutX => Math.Abs(cutX - body.StartMm) <= 1.5)) continue;

                PreviewBodyView prev = scene.Bodies[i - 1];
                double gap = body.StartMm - (prev.StartMm + prev.LengthMm);
                if (gap < -0.5) continue;

                AddSeamRing(body.StartMm, 0.3, scene.HalfYMm, scene.HalfZMm, seam);
            }
        }

        string? selectedInstanceId = SelectedInstanceId;
        string? selectedPartId = SelectedPartId;
        bool colorByPart = ColorByPart;

        Color defaultColor = Palette.Color("NestedFillBrush");
        Color tailColor = Palette.Color("TailPieceFillBrush");
        Color selectedColor = Palette.Color("SelectedPartBrush");
        Material defaultMaterial = ShadedPart(defaultColor);
        Material defaultBackMaterial = ShadedBack(defaultColor);
        Material tailMaterial = ShadedPart(tailColor);
        Material tailBackMaterial = ShadedBack(tailColor);
        Material selectedMaterial = ShadedPart(selectedColor);
        Material selectedBackMaterial = ShadedBack(selectedColor);
        var partOrder = new Dictionary<string, int>(StringComparer.Ordinal);
        var distinctMaterials = new Dictionary<int, (Material Front, Material Back)>();

        foreach (PreviewBodyView body in scene.Bodies)
        {
            if (!partOrder.TryGetValue(body.PartId, out int partIndex))
            {
                partIndex = partOrder.Count;
                partOrder[body.PartId] = partIndex;
            }

            bool matchesInstance = !string.IsNullOrEmpty(selectedInstanceId) &&
                string.Equals(body.InstanceId, selectedInstanceId, StringComparison.Ordinal);
            bool matchesPart = !string.IsNullOrEmpty(selectedPartId) &&
                string.Equals(body.PartId, selectedPartId, StringComparison.Ordinal);
            bool isSelected = matchesInstance || matchesPart;

            if (body.IsTailPiece)
            {
                TailBodyCount++;
            }

            Material material;
            Material backMaterial;
            if (isSelected)
            {
                material = selectedMaterial;
                backMaterial = selectedBackMaterial;
                HighlightedBodyCount++;
            }
            else if (colorByPart)
            {
                int argb = PreviewPalette.DistinctArgbAt(partIndex);
                if (!distinctMaterials.TryGetValue(argb, out (Material Front, Material Back) pair))
                {
                    Color color = ColorFromArgb(argb);
                    pair = (ShadedPart(color), ShadedBack(color));
                    distinctMaterials[argb] = pair;
                }

                material = pair.Front;
                backMaterial = pair.Back;
            }
            else if (body.IsTailPiece)
            {
                material = tailMaterial;
                backMaterial = tailBackMaterial;
            }
            else
            {
                material = defaultMaterial;
                backMaterial = defaultBackMaterial;
            }

            _root.Children.Add(new GeometryModel3D(BuildBodyMesh(body), material) { BackMaterial = backMaterial });
            BodyCount++;
            TriangleCount += body.TriangleCount;
        }
    }

    /// <summary>
    /// The empty tail at the right-hand end, tinted and outlined: the remnant is the number an
    /// operator actually checks, so it gets its own mark rather than being "the absence of parts".
    /// </summary>
    private void AddRemnant(PreviewSceneView scene, double halfY, double halfZ)
    {
        if (scene.HasTailPiece)
        {
            // Tail piece sits flush at LengthMm: any unused stock sits as an isolated intermediate
            // gap ahead of the tail piece. Draw it as non-occluding wireframe rails coloured by
            // scrap vs reusable remnant.
            if (scene.IntermediateGapMm <= 0.5) return;

            double gapStart = Math.Clamp(scene.IntermediateGapStartMm, 0, scene.LengthMm);
            double gapEnd = Math.Clamp(gapStart + scene.IntermediateGapMm, gapStart, scene.LengthMm);
            if (gapEnd - gapStart <= 0.5) return;

            Material gapMat = Solid(Palette.Color(
                scene.IntermediateGapIsRemnant ? "RemnantZoneBrush" : "IntermediateScrapBrush"));
            double gt = EdgeThicknessMm * 0.85;
            foreach (double y in new[] { -halfY, halfY })
            {
                foreach (double z in new[] { -halfZ, halfZ })
                {
                    _root.Children.Add(Box(gapStart, gapEnd, y - gt, y + gt, z - gt, z + gt, gapMat));
                }
            }

            foreach (double x in new[] { gapStart, gapEnd })
            {
                foreach (double z in new[] { -halfZ, halfZ })
                {
                    _root.Children.Add(Box(x - gt, x + gt, -halfY, halfY, z - gt, z + gt, gapMat));
                }

                foreach (double y in new[] { -halfY, halfY })
                {
                    _root.Children.Add(Box(x - gt, x + gt, y - gt, y + gt, -halfZ, halfZ, gapMat));
                }
            }

            return;
        }

        double usedEnd = 0;
        foreach (PreviewBodyView body in scene.Bodies)
        {
            usedEnd = Math.Max(usedEnd, body.StartMm + body.LengthMm);
        }

        double remnantMm = scene.LengthMm - usedEnd;
        if (remnantMm <= 0.5) return;

        Material leaf = Solid(Palette.Color("WasteFillBrush"));
        double t = EdgeThicknessMm / 2;

        // A thin leaf at the very end of the bar, so the leftover length is visibly bounded.
        _root.Children.Add(Box(scene.LengthMm - t, scene.LengthMm + t, -halfY, halfY, -halfZ, halfZ, leaf));

        // ... and four bars along it, at the same height as the other edges.
        foreach (double y in new[] { -halfY, halfY })
        {
            foreach (double z in new[] { -halfZ, halfZ })
            {
                _root.Children.Add(Box(usedEnd, scene.LengthMm, y - (t / 2), y + (t / 2), z - (t / 2), z + (t / 2), leaf));
            }
        }
    }

    /// <summary>
    /// Draws a non-occluding wireframe cage for the physical right clamp zone
    /// <c>[LengthMm - RightClampDeadzoneMm, LengthMm]</c>, standing slightly outside the stock
    /// envelope so a tail piece inside the chuck remains 100% visible.
    /// </summary>
    private void AddClampBoundary(PreviewSceneView scene, double halfY, double halfZ)
    {
        double clampStart = Math.Clamp(scene.LengthMm - scene.RightClampDeadzoneMm, 0, scene.LengthMm);
        double clampEnd = scene.LengthMm;
        if (clampEnd - clampStart <= 0.5) return;

        Material clampMat = Solid(Palette.Color("ClampBoundaryStrokeBrush"));
        double cy = halfY + 1.6;
        double cz = halfZ + 1.6;
        double t = EdgeThicknessMm * 0.75;
        double ringT = EdgeThicknessMm * 1.1;

        // Four longitudinal rails spanning the clamp deadzone outside the envelope.
        foreach (double y in new[] { -cy, cy })
        {
            foreach (double z in new[] { -cz, cz })
            {
                _root.Children.Add(Box(clampStart, clampEnd, y - t, y + t, z - t, z + t, clampMat));
            }
        }

        // Bold vertical boundary ring at X = clampStart (chuck jaw plane) + lighter end ring at X = clampEnd.
        foreach (double z in new[] { -cz, cz })
        {
            _root.Children.Add(Box(clampStart - ringT, clampStart + ringT, -cy, cy, z - ringT, z + ringT, clampMat));
            _root.Children.Add(Box(clampEnd - t, clampEnd + t, -cy, cy, z - t, z + t, clampMat));
        }

        foreach (double y in new[] { -cy, cy })
        {
            _root.Children.Add(Box(clampStart - ringT, clampStart + ringT, y - ringT, y + ringT, -cz, cz, clampMat));
            _root.Children.Add(Box(clampEnd - t, clampEnd + t, y - t, y + t, -cz, cz, clampMat));
        }

        HasClampBoundaryMarker = true;
    }

    /// <summary>
    /// Hollow 4-bar perimeter ring around the outer section envelope so adjacent square-cut bodies
    /// stay visually distinct without plugging hollow bores.
    /// </summary>
    private void AddSeamRing(double stationX, double halfThicknessX, double halfY, double halfZ, Material seam)
    {
        double ring = Math.Max(0.4, Math.Min(1.2, Math.Min(halfY, halfZ) * 0.08));
        double x0 = stationX - halfThicknessX;
        double x1 = stationX + halfThicknessX;
        double oy = halfY + 0.15;
        double oz = halfZ + 0.15;

        _root.Children.Add(Box(x0, x1, -oy, oy, oz - ring, oz, seam));
        _root.Children.Add(Box(x0, x1, -oy, oy, -oz, -oz + ring, seam));
        _root.Children.Add(Box(x0, x1, oy - ring, oy, -oz, oz, seam));
        _root.Children.Add(Box(x0, x1, -oy, -oy + ring, -oz, oz, seam));
    }

    private void AddEdges(double x0, double x1, double halfY, double halfZ)
    {
        // The stock envelope, not the 2D capacity-track hairline: it is the boundary that makes the
        // remnant visible, so it gets its own key rather than borrowing the decorative track stroke
        // (1.5:1). The old shared value was #DDE3E8, effectively invisible on a white card.
        Material edge = Solid(Palette.Color("EnvelopeBrush"));
        double t = EdgeThicknessMm / 2;

        foreach (double y in new[] { -halfY, halfY })
        {
            foreach (double z in new[] { -halfZ, halfZ })
            {
                _root.Children.Add(Box(x0, x1, y - t, y + t, z - t, z + t, edge));
            }
        }

        foreach (double x in new[] { x0, x1 })
        {
            foreach (double z in new[] { -halfZ, halfZ })
            {
                _root.Children.Add(Box(x - t, x + t, -halfY, halfY, z - t, z + t, edge));
            }

            foreach (double y in new[] { -halfY, halfY })
            {
                _root.Children.Add(Box(x - t, x + t, y - t, y + t, -halfZ, halfZ, edge));
            }
        }
    }

    /// <summary>
    /// One frozen flat-shaded triangle mesh built from the payload's floats: vertices are unshared
    /// per triangle with explicit unit face normals so sharp 90° edges, miters, copes, and hollow
    /// bores stay crisp instead of bleeding normals across adjacent faces.
    /// </summary>
    internal static MeshGeometry3D BuildBodyMesh(PreviewBodyView body)
    {
        float[] source = body.Positions;
        int[] sourceIndices = body.Indices;
        int vertexCount = source.Length / 3;
        int triangleCount = sourceIndices.Length / 3;

        var positions = new Point3DCollection(triangleCount * 3);
        var normals = new Vector3DCollection(triangleCount * 3);
        var indices = new Int32Collection(triangleCount * 3);

        int outIndex = 0;
        for (int t = 0; t + 2 < sourceIndices.Length; t += 3)
        {
            int i0 = sourceIndices[t];
            int i1 = sourceIndices[t + 1];
            int i2 = sourceIndices[t + 2];
            if ((uint)i0 >= (uint)vertexCount || (uint)i1 >= (uint)vertexCount || (uint)i2 >= (uint)vertexCount)
            {
                continue;
            }

            var p0 = new Point3D(source[i0 * 3], source[(i0 * 3) + 1], source[(i0 * 3) + 2]);
            var p1 = new Point3D(source[i1 * 3], source[(i1 * 3) + 1], source[(i1 * 3) + 2]);
            var p2 = new Point3D(source[i2 * 3], source[(i2 * 3) + 1], source[(i2 * 3) + 2]);

            Vector3D cross = Vector3D.CrossProduct(p1 - p0, p2 - p0);
            double lengthSquared = cross.LengthSquared;
            Vector3D normal = lengthSquared > 1e-18 && double.IsFinite(lengthSquared)
                ? cross / Math.Sqrt(lengthSquared)
                : new Vector3D(0, 0, 1);

            positions.Add(p0);
            positions.Add(p1);
            positions.Add(p2);
            normals.Add(normal);
            normals.Add(normal);
            normals.Add(normal);
            indices.Add(outIndex++);
            indices.Add(outIndex++);
            indices.Add(outIndex++);
        }

        var mesh = new MeshGeometry3D
        {
            Positions = positions,
            Normals = normals,
            TriangleIndices = indices,
        };

        mesh.Freeze();
        return mesh;
    }

    /// <summary>A closed axis-aligned box as one frozen mesh — the envelope and its edges.</summary>
    private static GeometryModel3D Box(
        double x0, double x1, double y0, double y1, double z0, double z1, Material material)
    {
        var positions = new Point3DCollection(24)
        {
            // -X, +X
            new(x0, y0, z0), new(x0, y1, z0), new(x0, y1, z1), new(x0, y0, z1),
            new(x1, y0, z0), new(x1, y0, z1), new(x1, y1, z1), new(x1, y1, z0),
            // -Y, +Y
            new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1),
            new(x0, y1, z0), new(x0, y1, z1), new(x1, y1, z1), new(x1, y1, z0),
            // -Z, +Z
            new(x0, y0, z0), new(x0, y1, z0), new(x1, y1, z0), new(x1, y0, z0),
            new(x0, y0, z1), new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1),
        };

        var indices = new Int32Collection(36);
        for (int face = 0; face < 6; face++)
        {
            int b = face * 4;
            indices.Add(b); indices.Add(b + 1); indices.Add(b + 2);
            indices.Add(b); indices.Add(b + 2); indices.Add(b + 3);
        }

        var mesh = new MeshGeometry3D { Positions = positions, TriangleIndices = indices };
        mesh.Freeze();
        return new GeometryModel3D(mesh, material) { BackMaterial = material };
    }

    private static Material Solid(Color colour)
    {
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        var material = new DiffuseMaterial(brush);
        material.Freeze();
        return material;
    }

    /// <summary>
    /// Machined steel part material: diffuse base colour plus a subtle white specular sheen so
    /// corners, fillets, copes, and miter bevels read unmistakably 3D under the studio rig.
    /// </summary>
    private static Material ShadedPart(Color colour)
    {
        var diffuseBrush = new SolidColorBrush(colour);
        diffuseBrush.Freeze();
        var specularBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        specularBrush.Freeze();

        var group = new MaterialGroup();
        group.Children.Add(new DiffuseMaterial(diffuseBrush));
        group.Children.Add(new SpecularMaterial(specularBrush, specularPower: 42));
        group.Freeze();
        return group;
    }

    /// <summary>
    /// Darker matte back-face material so the interior walls of hollow bores look visually deeper
    /// and distinct from outer walls.
    /// </summary>
    private static Material ShadedBack(Color colour)
    {
        Color darker = Color.FromArgb(
            colour.A,
            (byte)(colour.R * 0.62),
            (byte)(colour.G * 0.62),
            (byte)(colour.B * 0.62));
        return Solid(darker);
    }

    private static Color ColorFromArgb(int argb) => Color.FromArgb(
        (byte)((argb >> 24) & 0xFF),
        (byte)((argb >> 16) & 0xFF),
        (byte)((argb >> 8) & 0xFF),
        (byte)(argb & 0xFF));

    private static (double MinX, double MaxX) AxisBounds(PreviewSceneView scene)
    {
        double length = Math.Max(1, scene.LengthMm);
        return scene.IsPartFrame ? (-length / 2.0, length / 2.0) : (0.0, length);
    }

    /// <summary>
    /// Distance that fits the current station window into the viewport, whatever its aspect. The
    /// section height is fitted too, so a short window does not turn a tube into a hairline.
    /// </summary>
    private void FitCamera()
    {
        PreviewSceneView? scene = Scene;
        if (scene is null) return;

        double width = Math.Max(1, ActualWidth);
        double height = Math.Max(1, ActualHeight);
        double aspect = Math.Max(0.2, width / height);

        double hHalf = Math.PI * FieldOfViewDegrees / 360.0;
        double vHalf = Math.Atan(Math.Tan(hHalf) / aspect);

        double needX = (_windowMm / 2) / Math.Tan(hHalf);
        double needZ = Math.Max(scene.HalfZMm, scene.HalfYMm) / Math.Tan(vHalf);

        _fitDistance = Math.Max(needX, needZ) * FitMargin;
        _distance = _fitDistance;
        UpdateCamera();
    }

    /// <summary>Places the camera on an orbit around the middle of the bar, Z up.</summary>
    private void UpdateCamera()
    {
        PreviewSceneView? scene = Scene;
        if (scene is null) return;

        (double minX, double maxX) = AxisBounds(scene);
        double centreX = Math.Clamp(_targetX, minX, maxX);
        double yaw = _yawDegrees * Math.PI / 180.0;
        double pitch = _pitchDegrees * Math.PI / 180.0;

        var offset = new Vector3D(
            Math.Cos(pitch) * Math.Cos(yaw),
            Math.Cos(pitch) * Math.Sin(yaw),
            Math.Sin(pitch)) * Math.Max(1, _distance);

        var target = new Point3D(centreX, 0, 0);
        _camera.Position = target + offset;
        _camera.LookDirection = target - _camera.Position;
        _camera.UpDirection = new Vector3D(0, 0, 1);
        _camera.FarPlaneDistance = Math.Max(1000, _distance * 8);
        _camera.NearPlaneDistance = Math.Max(0.1, _distance / 500);
    }
}
