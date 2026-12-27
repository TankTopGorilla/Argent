using Argent.Domain.Toolpath;
using Argent.Geometry.Export;
using OcctSharp;
using Xunit;
using Xunit.Abstractions;

namespace Argent.Geometry.ImportTests;

[Collection(RealFixtureCollection.Name)]
public sealed class LaserContourExtractorTests
{
    private readonly ITestOutputHelper _output;

    public LaserContourExtractorTests(ITestOutputHelper output) => _output = output;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Argent.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Argent.sln not found above " + AppContext.BaseDirectory);
    }

    private static string Fixture(params string[] segments) =>
        Path.Combine(new[] { RepoRoot() }.Concat(segments).ToArray());

    private static void AssertAllSamplesValid(ExtractedPartContours result)
    {
        Assert.False(result.Contours.IsDefault);
        Assert.NotEmpty(result.Contours);
        foreach (ExtractedContour c in result.Contours)
        {
            Assert.False(string.IsNullOrWhiteSpace(c.ContourId));
            Assert.True(double.IsFinite(c.MinXMm) && double.IsFinite(c.MaxXMm));
            Assert.True(c.MaxXMm >= c.MinXMm - 1e-6);
            Assert.True(double.IsFinite(c.PerimeterMm) && c.PerimeterMm > 0.1,
                $"Contour {c.ContourId} perimeter must be positive, got {c.PerimeterMm}");
            Assert.True(c.IsClosed ? c.Points.Length >= 3 : c.Points.Length >= 2,
                $"Contour {c.ContourId} has too few points ({c.Points.Length})");
            Assert.True(c.MinXMm >= result.StartMm - 0.1,
                $"Contour {c.ContourId} MinX={c.MinXMm:F3} < StartMm={result.StartMm:F3}");
            Assert.True(c.MaxXMm <= result.StartMm + result.LengthMm + 0.1,
                $"Contour {c.ContourId} MaxX={c.MaxXMm:F3} > EndMm={result.StartMm + result.LengthMm:F3}");

            foreach (ContourSamplePoint pt in c.Points)
            {
                Assert.True(pt.PositionMm.IsFinite, $"Non-finite position in {c.ContourId}");
                Assert.True(pt.SurfaceNormal.IsFinite, $"Non-finite surface normal in {c.ContourId}");
                Assert.True(pt.CutFaceNormal.IsFinite, $"Non-finite cut normal in {c.ContourId}");
                Assert.True(double.IsFinite(pt.BevelAngleDeg), $"Non-finite bevel in {c.ContourId}");
                Assert.InRange(pt.SurfaceNormal.Length, 0.999, 1.001);
                Assert.InRange(pt.CutFaceNormal.Length, 0.999, 1.001);
                Assert.InRange(pt.BevelAngleDeg, -90.001, 90.001);
            }
        }
    }

    private void LogResult(string label, ExtractedPartContours result)
    {
        _output.WriteLine(
            $"{label}: family={result.ProfileFamily} X=[{result.StartMm:F2},{result.StartMm + result.LengthMm:F2}] " +
            $"contours={result.Contours.Length} warnings={result.Warnings.Length}");
        foreach (ExtractedContour c in result.Contours)
        {
            double minB = c.Points.Min(p => p.BevelAngleDeg);
            double maxB = c.Points.Max(p => p.BevelAngleDeg);
            double maxAbsB = c.Points.Max(p => Math.Abs(p.BevelAngleDeg));
            _output.WriteLine(
                $"  [{c.Kind,-11}] id={c.ContourId} closed={c.IsClosed} outer={c.IsOuterContour} " +
                $"pts={c.Points.Length,3} X=[{c.MinXMm:F2},{c.MaxXMm:F2}] perim={c.PerimeterMm:F2} " +
                $"bevel=[{minB:F1}..{maxB:F1}] maxAbs={maxAbsB:F1}");
        }

        foreach (string w in result.Warnings)
            _output.WriteLine("  WARN: " + w);
    }

    // ============================================================ 1. Round pipe (miter & cope)

    [Fact]
    public void RoundPipe_P1_miter_extracts_closed_end_cuts_with_45deg_bevel_and_radial_normals()
    {
        string path = Fixture("TestFiles", "32x2TubeProfileFrame", "naming", "STEP", "P1-32x2-TubeProfile.step");
        var input = new ExportPartInput("PipeP1#1", path, StartMm: 100.0, ExpectedLengthMm: 682.0);
        using ExportPartOutcome placed = PartExporter.LoadAndFrame(input);
        Assert.Null(placed.Failure);

        ExtractedPartContours result = LaserContourExtractor.ExtractPartContours(
            placed.Shape!, input, "RoundPipe", 32.0, 32.0, 2.0);

        LogResult("RoundPipe P1", result);
        Assert.Empty(result.Warnings);
        AssertAllSamplesValid(result);

        Assert.Equal(2, result.Contours.Length);
        ExtractedContour left = Assert.Single(result.Contours, c => c.Kind == ContourKind.EndCutLeft);
        ExtractedContour right = Assert.Single(result.Contours, c => c.Kind == ContourKind.EndCutRight);

        Assert.True(left.IsClosed && left.IsOuterContour);
        Assert.True(right.IsClosed && right.IsOuterContour);
        Assert.InRange(left.MinXMm, 99.95, 100.05);
        Assert.InRange(left.MaxXMm, 131.90, 132.10);
        Assert.InRange(right.MinXMm, 749.90, 750.10);
        Assert.InRange(right.MaxXMm, 781.95, 782.05);

        // 45° ellipse on Ø32 pipe has semi-axes 16*sqrt(2) and 16 -> perimeter ~122.02 mm.
        Assert.InRange(left.PerimeterMm, 120.5, 123.5);
        Assert.InRange(right.PerimeterMm, 120.5, 123.5);

        foreach (ExtractedContour end in new[] { left, right })
        {
            double maxAbsBevel = end.Points.Max(p => Math.Abs(p.BevelAngleDeg));
            double minAbsBevel = end.Points.Min(p => Math.Abs(p.BevelAngleDeg));
            Assert.InRange(maxAbsBevel, 44.5, 45.5);
            Assert.True(minAbsBevel < 5.0, $"Expected near-0° bevel on pipe sides, got minAbs={minAbsBevel:F2}°");

            foreach (ContourSamplePoint pt in end.Points)
            {
                double r = Math.Sqrt((pt.PositionMm.Y * pt.PositionMm.Y) + (pt.PositionMm.Z * pt.PositionMm.Z));
                Assert.InRange(r, 15.95, 16.05);
                double radialDot = ((pt.PositionMm.Y / r) * pt.SurfaceNormal.Y) +
                                   ((pt.PositionMm.Z / r) * pt.SurfaceNormal.Z);
                Assert.True(radialDot > 0.999, $"Expected outward radial normal, got dot={radialDot:F4}");
            }
        }
    }

    [Fact]
    public void RoundPipe_P3_coped_saddle_extracts_closed_end_cuts_with_varying_bevel()
    {
        string path = Fixture("TestFiles", "32x2TubeProfileFrame", "naming", "STEP", "P3-32x2-TubeProfile.step");
        var input = new ExportPartInput("PipeP3#1", path, StartMm: 50.0, ExpectedLengthMm: 790.6);
        using ExportPartOutcome placed = PartExporter.LoadAndFrame(input);
        Assert.Null(placed.Failure);

        ExtractedPartContours result = LaserContourExtractor.ExtractPartContours(
            placed.Shape!, input, "RoundPipe", 32.0, 32.0, 2.0);

        LogResult("RoundPipe P3", result);
        Assert.Empty(result.Warnings);
        AssertAllSamplesValid(result);

        Assert.Equal(2, result.Contours.Length);
        ExtractedContour left = Assert.Single(result.Contours, c => c.Kind == ContourKind.EndCutLeft);
        ExtractedContour right = Assert.Single(result.Contours, c => c.Kind == ContourKind.EndCutRight);

        Assert.True(left.IsClosed && left.IsOuterContour);
        Assert.True(right.IsClosed && right.IsOuterContour);
        Assert.InRange(left.MinXMm, 49.95, 50.05);
        Assert.True(left.MaxXMm - left.MinXMm > 40.0, "Coped saddle left end must flare > 40 mm along X");
        Assert.True(right.MaxXMm - right.MinXMm > 40.0, "Coped saddle right end must flare > 40 mm along X");

        foreach (ExtractedContour end in new[] { left, right })
        {
            double minB = end.Points.Min(p => p.BevelAngleDeg);
            double maxB = end.Points.Max(p => p.BevelAngleDeg);
            Assert.True(maxB - minB > 25.0,
                $"Coped saddle must exhibit varying bevel along saddle curve, got [{minB:F1}..{maxB:F1}]°");

            foreach (ContourSamplePoint pt in end.Points)
            {
                double r = Math.Sqrt((pt.PositionMm.Y * pt.PositionMm.Y) + (pt.PositionMm.Z * pt.PositionMm.Z));
                Assert.InRange(r, 15.95, 16.05);
                double radialDot = ((pt.PositionMm.Y / r) * pt.SurfaceNormal.Y) +
                                   ((pt.PositionMm.Z / r) * pt.SurfaceNormal.Z);
                Assert.True(radialDot > 0.999, $"Expected outward radial normal on cope, got dot={radialDot:F4}");
            }
        }
    }

    // ============================================================ 2. Square tube (90° & 45° miter)

    [Fact]
    public void SquareTube_P1_square_ends_and_P2_miter_extract_exact_bevels_and_perimeters()
    {
        // P1: 40x40x4, 260 mm, 90° / 90°
        string p1Path = Fixture("TestFiles", "40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP", "P1-40x40x4 x 2.step");
        var p1Input = new ExportPartInput("SqP1#1", p1Path, StartMm: 10.0, ExpectedLengthMm: 260.0);
        using (ExportPartOutcome placed = PartExporter.LoadAndFrame(p1Input))
        {
            Assert.Null(placed.Failure);
            ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
                placed.Shape!, p1Input, "Square", 40.0, 40.0, 4.0);

            LogResult("Square P1 (90/90)", res);
            Assert.Empty(res.Warnings);
            AssertAllSamplesValid(res);

            Assert.Equal(2, res.Contours.Length);
            ExtractedContour left = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutLeft);
            ExtractedContour right = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutRight);

            Assert.InRange(left.MinXMm, 9.95, 10.05);
            Assert.InRange(left.MaxXMm, 9.95, 10.05);
            Assert.InRange(right.MinXMm, 269.95, 270.05);
            Assert.InRange(right.MaxXMm, 269.95, 270.05);

            // 40x40 rounded square with R8 outer corner fillets: 4*24 + 2*pi*8 = 146.27 mm.
            Assert.InRange(left.PerimeterMm, 144.0, 148.5);
            Assert.InRange(right.PerimeterMm, 144.0, 148.5);

            Assert.All(left.Points, p => Assert.True(Math.Abs(p.BevelAngleDeg) <= 0.1));
            Assert.All(right.Points, p => Assert.True(Math.Abs(p.BevelAngleDeg) <= 0.1));
        }

        // P2: 40x40x4, 1840 mm, 45° / 45° miter
        string p2Path = Fixture("TestFiles", "40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP", "P2-40x40x4 x 2.step");
        var p2Input = new ExportPartInput("SqP2#1", p2Path, StartMm: 100.0, ExpectedLengthMm: 1840.0);
        using (ExportPartOutcome placed = PartExporter.LoadAndFrame(p2Input))
        {
            Assert.Null(placed.Failure);
            ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
                placed.Shape!, p2Input, "Square", 40.0, 40.0, 4.0);

            LogResult("Square P2 (45/45)", res);
            Assert.Empty(res.Warnings);
            AssertAllSamplesValid(res);

            Assert.Equal(2, res.Contours.Length);
            ExtractedContour left = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutLeft);
            ExtractedContour right = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutRight);

            Assert.InRange(left.MinXMm, 99.95, 100.05);
            Assert.InRange(left.MaxXMm, 139.90, 140.10);
            Assert.InRange(right.MinXMm, 1899.90, 1900.10);
            Assert.InRange(right.MaxXMm, 1939.95, 1940.05);

            foreach (ExtractedContour end in new[] { left, right })
            {
                var topBottomPts = end.Points.Where(p => Math.Abs(p.SurfaceNormal.Z) > 0.9999).ToList();
                var sidePts = end.Points.Where(p => Math.Abs(p.SurfaceNormal.Y) > 0.9999).ToList();
                var filletPts = end.Points.Where(p => Math.Abs(p.SurfaceNormal.Y) > 0.65 && Math.Abs(p.SurfaceNormal.Z) > 0.65).ToList();
                Assert.NotEmpty(topBottomPts);
                Assert.NotEmpty(sidePts);
                Assert.NotEmpty(filletPts);

                // On top/bottom flat walls, 45° miter plane produces ±45° laser head bevel.
                Assert.All(topBottomPts, p => Assert.InRange(Math.Abs(p.BevelAngleDeg), 44.5, 45.5));
                // On side flat walls, 45° miter is a diagonal cut line at 0° head tilt.
                Assert.All(sidePts, p => Assert.True(Math.Abs(p.BevelAngleDeg) <= 0.1,
                    $"Expected ~0° bevel on side flat wall, got {p.BevelAngleDeg:F2}°"));
                // On 45° corner fillet midpoints, exact machine-frame X-Z projection gives
                // B = atan(1/sqrt(2)) = 35.264° so n_cut_m · (sin B, 0, cos B) == 0.
                double maxFilletBevel = filletPts.Max(p => Math.Abs(p.BevelAngleDeg));
                Assert.InRange(maxFilletBevel, 34.5, 36.0);

                // Every point on the 45° miter satisfies n_cut_m · u_head(B) == 0.
                AssertCutPlaneBeamOrthogonality(end);
            }
        }
    }

    // ============================================================ 3. Rectangular tube (roll, reverse, compound V-miter)

    [Fact]
    public void RectangularTube_P1_roll_and_reverse_and_P6_compound_V_miter()
    {
        string p1Path = Fixture("TestFiles", "60x40x3.2RectangularTubeStairChasisParts", "naming", "STEP", "P1-40x60x3.2 x 2.step");

        // Standard orientation: wide face 60 in Y, thin 40 in Z.
        var stdInput = new ExportPartInput("RectP1#std", p1Path, StartMm: 0.0, ExpectedLengthMm: 3460.0);
        using (ExportPartOutcome placed = PartExporter.LoadAndFrame(stdInput))
        {
            Assert.Null(placed.Failure);
            ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
                placed.Shape!, stdInput, "RectangularTube", 60.0, 40.0, 3.2);

            LogResult("Rect P1 std", res);
            Assert.Empty(res.Warnings);
            AssertAllSamplesValid(res);
            Assert.Equal(2, res.Contours.Length);

            ExtractedContour left = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutLeft);
            double spanY = left.Points.Max(p => p.PositionMm.Y) - left.Points.Min(p => p.PositionMm.Y);
            double spanZ = left.Points.Max(p => p.PositionMm.Z) - left.Points.Min(p => p.PositionMm.Z);
            Assert.InRange(spanY, 59.8, 60.2);
            Assert.InRange(spanZ, 39.8, 40.2);
        }

        // Rolled 90° + Reversed: Y and Z swap cleanly to 40 x 60.
        var rolledInput = new ExportPartInput(
            "RectP1#roll90rev", p1Path, StartMm: 200.0, ExpectedLengthMm: 3460.0, IsReversed: true, RollDegrees: 90.0);
        using (ExportPartOutcome placed = PartExporter.LoadAndFrame(rolledInput))
        {
            Assert.Null(placed.Failure);
            ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
                placed.Shape!, rolledInput, "RectangularTube", 60.0, 40.0, 3.2);

            LogResult("Rect P1 roll90+rev", res);
            Assert.Empty(res.Warnings);
            AssertAllSamplesValid(res);
            Assert.True(res.IsReversed);
            Assert.Equal(90.0, res.RollDegrees);
            Assert.Equal(2, res.Contours.Length);

            ExtractedContour left = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutLeft);
            double spanY = left.Points.Max(p => p.PositionMm.Y) - left.Points.Min(p => p.PositionMm.Y);
            double spanZ = left.Points.Max(p => p.PositionMm.Z) - left.Points.Min(p => p.PositionMm.Z);
            Assert.InRange(spanY, 39.8, 40.2);
            Assert.InRange(spanZ, 59.8, 60.2);
        }

        // P6: compound V-miter on right end (54.14° + 35.86°), single miter on left end (54.14°).
        string p6Path = Fixture("TestFiles", "60x40x3.2RectangularTubeStairChasisParts", "naming", "STEP", "P6-40x60x3.2 x 2.step");
        var p6Input = new ExportPartInput("RectP6#1", p6Path, StartMm: 100.0, ExpectedLengthMm: 4280.5);
        using (ExportPartOutcome placed = PartExporter.LoadAndFrame(p6Input))
        {
            Assert.Null(placed.Failure);
            ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
                placed.Shape!, p6Input, "RectangularTube", 60.0, 40.0, 3.2);

            LogResult("Rect P6 compound V-miter", res);
            Assert.Empty(res.Warnings);
            AssertAllSamplesValid(res);

            Assert.Equal(2, res.Contours.Length);
            ExtractedContour left = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutLeft);
            ExtractedContour right = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutRight);
            Assert.True(left.IsClosed && right.IsClosed);

            // Right compound V-miter has two distinct non-zero bevel angles on +Z (~54.1°) vs -Z (~35.9°).
            double topBevel = right.Points.Where(p => p.SurfaceNormal.Z > 0.99).Max(p => Math.Abs(p.BevelAngleDeg));
            double botBevel = right.Points.Where(p => p.SurfaceNormal.Z < -0.99).Max(p => Math.Abs(p.BevelAngleDeg));
            Assert.InRange(topBevel, 53.0, 55.5);
            Assert.InRange(botBevel, 34.5, 37.0);
        }

        // Reversed P6 swaps the compound V-miter to the left end.
        var p6RevInput = new ExportPartInput("RectP6#rev", p6Path, StartMm: 100.0, ExpectedLengthMm: 4280.5, IsReversed: true);
        using (ExportPartOutcome placed = PartExporter.LoadAndFrame(p6RevInput))
        {
            Assert.Null(placed.Failure);
            ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
                placed.Shape!, p6RevInput, "RectangularTube", 60.0, 40.0, 3.2);

            Assert.Empty(res.Warnings);
            AssertAllSamplesValid(res);
            Assert.Equal(2, res.Contours.Length);
            ExtractedContour left = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutLeft);
            double maxBevelLeft = left.Points.Max(p => Math.Abs(p.BevelAngleDeg));
            Assert.InRange(maxBevelLeft, 53.0, 55.5);
        }
    }

    // ============================================================ 4. Open profiles (Channel, Angle, I-Beam)

    [Fact]
    public void Channel_U_80x8_extracts_one_open_contour_per_end_without_double_cutting()
    {
        string path = Fixture("TestFiles", "U profile - 80x8", "STEP", "P1-C channel 80 X 8 x 860.step");
        var input = new ExportPartInput("ChanP1#1", path, StartMm: 100.0, ExpectedLengthMm: 860.0);
        using ExportPartOutcome placed = PartExporter.LoadAndFrame(input);
        Assert.Null(placed.Failure);

        ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
            placed.Shape!, input, "Channel", 80.0, 45.0, 8.0);

        LogResult("Channel P1", res);
        Assert.Empty(res.Warnings);
        AssertAllSamplesValid(res);

        Assert.Equal(2, res.Contours.Length);
        ExtractedContour left = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutLeft);
        ExtractedContour right = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutRight);

        Assert.False(left.IsClosed);
        Assert.False(right.IsClosed);
        Assert.True(left.IsOuterContour && right.IsOuterContour);

        foreach (ExtractedContour end in new[] { left, right })
        {
            // Single U pass across left flange (45) + web (80) + right flange (45) angled at 60°: ~183.9 mm.
            Assert.InRange(end.PerimeterMm, 175.0, 200.0);
            Assert.Contains(end.Points, p => p.SurfaceNormal.Y < -0.99);
            Assert.Contains(end.Points, p => p.SurfaceNormal.Z > 0.99);
            Assert.Contains(end.Points, p => p.SurfaceNormal.Y > 0.99);

            // 60° miter cut across Z produces 30° bevel on the +Z web face.
            double webBevel = end.Points.Where(p => p.SurfaceNormal.Z > 0.99).Max(p => Math.Abs(p.BevelAngleDeg));
            Assert.InRange(webBevel, 29.0, 31.0);
        }
    }

    [Fact]
    public void Angle_L_110x110x9_extracts_one_open_contour_per_end()
    {
        string path = Fixture("TestFiles", "L Profile", "STEP", "P1-L L110X110X9(1)[11].step");
        var input = new ExportPartInput("AngP1#1", path, StartMm: 100.0, ExpectedLengthMm: 1700.0);
        using ExportPartOutcome placed = PartExporter.LoadAndFrame(input);
        Assert.Null(placed.Failure);

        ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
            placed.Shape!, input, "Angle", 110.0, 110.0, 9.0);

        LogResult("Angle P1", res);
        Assert.Empty(res.Warnings);
        AssertAllSamplesValid(res);

        Assert.Equal(2, res.Contours.Length);
        ExtractedContour left = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutLeft);
        ExtractedContour right = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutRight);

        Assert.False(left.IsClosed);
        Assert.False(right.IsClosed);
        Assert.True(left.IsOuterContour && right.IsOuterContour);

        // Left end is a steep 28.1° miter (flare ~206 mm); right end is 61.9° (flare ~58.7 mm).
        Assert.InRange(left.MaxXMm - left.MinXMm, 200.0, 212.0);
        Assert.InRange(right.MaxXMm - right.MinXMm, 55.0, 63.0);

        foreach (ExtractedContour end in new[] { left, right })
        {
            // Both outer legs (+Y vertical leg and -Z flat bottom leg) are traced in one pass.
            Assert.Contains(end.Points, p => p.SurfaceNormal.Y > 0.99);
            Assert.Contains(end.Points, p => p.SurfaceNormal.Z < -0.99);
            Assert.True(end.PerimeterMm >= 220.0 && end.PerimeterMm <= 360.0,
                $"Unexpected single-pass angle perimeter {end.PerimeterMm:F2} mm");
        }
    }

    [Fact]
    public void IBeam_HE100A_P1_miter_and_P3_coped_extract_flange_and_web_open_contours()
    {
        // P1: HE100A 45° / 45° miter
        string p1Path = Fixture("TestFiles", "I Profile", "STEP", "P1-Hea HE100A(1)[1].step");
        var p1Input = new ExportPartInput("IBmP1#1", p1Path, StartMm: 100.0, ExpectedLengthMm: 900.0);
        using (ExportPartOutcome placed = PartExporter.LoadAndFrame(p1Input))
        {
            Assert.Null(placed.Failure);
            ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
                placed.Shape!, p1Input, "IBeam", 100.0, 96.0, 8.0);

            LogResult("IBeam P1 (45/45)", res);
            Assert.Empty(res.Warnings);
            AssertAllSamplesValid(res);

            var leftCuts = res.Contours.Where(c => c.Kind == ContourKind.EndCutLeft).ToList();
            var rightCuts = res.Contours.Where(c => c.Kind == ContourKind.EndCutRight).ToList();
            Assert.Equal(3, leftCuts.Count);   // top flange + web/fillets + bottom flange
            Assert.Equal(3, rightCuts.Count);
            Assert.All(res.Contours, c => Assert.False(c.IsClosed));

            // Flanges have ~0° bevel (diagonal cut), while web has ~45° bevel.
            double maxWebBevel = leftCuts.SelectMany(c => c.Points)
                .Where(p => Math.Abs(p.SurfaceNormal.Y) > 0.99)
                .Max(p => Math.Abs(p.BevelAngleDeg));
            Assert.InRange(maxWebBevel, 44.5, 45.5);
        }

        // P3: HE100A coped at both ends (flanges recessed 64 mm back from web tips).
        // Verify both STEP and IGES emit accessible open-side web normals (never occluded flange-underside
        // normals (0,0,+-1) or bogus 90° bevels on horizontal cope floors).
        foreach (string p3Path in new[]
        {
            Fixture("TestFiles", "I Profile", "STEP", "P3-Hea HE100A(1)[5].step"),
            Fixture("TestFiles", "I Profile", "IGES", "P3-Hea HE100A(1)[5].igs"),
        })
        {
            var p3Input = new ExportPartInput("IBmP3#1", p3Path, StartMm: 100.0, ExpectedLengthMm: 1693.235);
            using ExportPartOutcome placed = PartExporter.LoadAndFrame(p3Input);
            Assert.Null(placed.Failure);
            ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
                placed.Shape!, p3Input, "IBeam", 100.0, 96.0, 8.0);

            LogResult($"IBeam P3 ({Path.GetExtension(p3Path)})", res);
            Assert.Empty(res.Warnings);
            AssertAllSamplesValid(res);

            var leftCuts = res.Contours.Where(c => c.Kind == ContourKind.EndCutLeft).ToList();
            var rightCuts = res.Contours.Where(c => c.Kind == ContourKind.EndCutRight).ToList();
            Assert.Equal(3, leftCuts.Count);
            Assert.Equal(3, rightCuts.Count);
            Assert.All(res.Contours, c => Assert.True(c.IsOuterContour && !c.IsClosed));

            // Horizontal cope-floor edges (cutNormal = (0,0,+-1)) must have 0° bevel and open-side
            // web approach normal (|surfN.Y| > 0.99), never occluded (0,0,+-1) / bogus 90° bevel.
            var copeFloorPts = res.Contours.SelectMany(c => c.Points)
                .Where(p => Math.Abs(p.CutFaceNormal.Z) > 0.99 && Math.Abs(p.CutFaceNormal.X) < 0.05)
                .ToList();
            Assert.NotEmpty(copeFloorPts);
            Assert.All(copeFloorPts, p =>
            {
                Assert.True(Math.Abs(p.SurfaceNormal.Y) > 0.99,
                    $"Expected open-side web normal on cope floor, got ({p.SurfaceNormal.X:F2},{p.SurfaceNormal.Y:F2},{p.SurfaceNormal.Z:F2})");
                Assert.True(Math.Abs(p.BevelAngleDeg) <= 0.1,
                    $"Expected 0° bevel on square cope floor, got {p.BevelAngleDeg:F2}°");
            });

            // No bogus 90° bevel anywhere on coped I-beam P3 (true steep miter is ~61.93°).
            double globalMaxBevel = res.Contours.SelectMany(c => c.Points).Max(p => Math.Abs(p.BevelAngleDeg));
            Assert.InRange(globalMaxBevel, 60.0, 64.0);
        }
    }

    private static void AssertCutPlaneBeamOrthogonality(ExtractedContour contour)
    {
        foreach (ContourSamplePoint pt in contour.Points)
        {
            double radialLen = Math.Sqrt((pt.SurfaceNormal.Y * pt.SurfaceNormal.Y) + (pt.SurfaceNormal.Z * pt.SurfaceNormal.Z));
            if (radialLen < 1e-6)
                continue;

            double sinA = pt.SurfaceNormal.Y / radialLen;
            double cosA = pt.SurfaceNormal.Z / radialLen;
            Vec3D cn = pt.CutFaceNormal.X < 0.0 ? -pt.CutFaceNormal : pt.CutFaceNormal;
            double nXM = cn.X;
            double nZM = (cn.Y * sinA) + (cn.Z * cosA);
            if (Math.Sqrt((nXM * nXM) + (nZM * nZM)) < 1e-4)
                continue;

            double bRad = pt.BevelAngleDeg * (Math.PI / 180.0);
            double dot = (nXM * Math.Sin(bRad)) + (nZM * Math.Cos(bRad));
            Assert.True(Math.Abs(dot) < 1e-3,
                $"Beam vector off cut plane: dot={dot:F6} at B={pt.BevelAngleDeg:F3}°");
        }
    }

    // ============================================================ 5. Synthetic holes, slots, cutouts

    [Fact]
    public void Synthetic_drilled_round_pipe_extracts_end_cuts_and_outer_InnerHole_loops_only()
    {
        using Shape solid = BuildDrilledPipeAlongX(odMm: 32.0, wallMm: 2.0, lengthMm: 300.0, holeRadiusMm: 6.0, holeXMm: 150.0);
        var input = new ExportPartInput("DrilledPipe#1", "synthetic", StartMm: 0.0, ExpectedLengthMm: 300.0);

        ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
            solid, input, "RoundPipe", 32.0, 32.0, 2.0);

        LogResult("Synthetic DrilledPipe", res);
        Assert.Empty(res.Warnings);
        AssertAllSamplesValid(res);

        Assert.Equal(4, res.Contours.Length);
        Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutLeft);
        Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutRight);

        var holes = res.Contours.Where(c => c.Kind == ContourKind.InnerHole).ToList();
        Assert.Equal(2, holes.Count); // +Z and -Z outer walls only; inner bore excluded!

        foreach (ExtractedContour hole in holes)
        {
            Assert.True(hole.IsClosed);
            Assert.False(hole.IsOuterContour);
            Assert.InRange(hole.MinXMm, 143.9, 144.1);
            Assert.InRange(hole.MaxXMm, 155.9, 156.1);
            // Ø12 circular hole wrapped onto Ø32 pipe has 3D perimeter ~38.06 mm.
            Assert.InRange(hole.PerimeterMm, 37.5, 38.7);

            foreach (ContourSamplePoint pt in hole.Points)
            {
                double r = Math.Sqrt((pt.PositionMm.Y * pt.PositionMm.Y) + (pt.PositionMm.Z * pt.PositionMm.Z));
                Assert.InRange(r, 15.95, 16.05);
            }
        }
    }

    [Fact]
    public void Synthetic_square_tube_classifies_InnerHole_InnerSlot_and_InnerCutout_cleanly()
    {
        using Shape solid = BuildFeaturedSquareTubeAlongX();
        var input = new ExportPartInput("FeaturedSq#1", "synthetic", StartMm: 0.0, ExpectedLengthMm: 400.0);

        ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
            solid, input, "Square", 40.0, 40.0, 4.0);

        LogResult("Synthetic FeaturedSquareTube", res);
        Assert.Empty(res.Warnings);
        AssertAllSamplesValid(res);

        Assert.Equal(5, res.Contours.Length);
        Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutLeft);
        Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutRight);

        ExtractedContour hole = Assert.Single(res.Contours, c => c.Kind == ContourKind.InnerHole);
        ExtractedContour slot = Assert.Single(res.Contours, c => c.Kind == ContourKind.InnerSlot);
        ExtractedContour cutout = Assert.Single(res.Contours, c => c.Kind == ContourKind.InnerCutout);

        // Ø10 circular hole at X = 80 on +Z outer wall (Z = +20).
        Assert.True(hole.IsClosed && !hole.IsOuterContour);
        Assert.InRange(hole.MinXMm, 74.9, 75.1);
        Assert.InRange(hole.MaxXMm, 84.9, 85.1);
        Assert.InRange(hole.PerimeterMm, 31.0, 31.9);
        Assert.All(hole.Points, p =>
        {
            Assert.InRange(p.PositionMm.Z, 19.95, 20.05);
            Assert.True(p.SurfaceNormal.Z > 0.999);
            Assert.True(Math.Abs(p.BevelAngleDeg) <= 0.1);
        });

        // 30 x 10 off-center rectangular slot at X in [160, 190], Y in [-2, +8] on +Z outer wall.
        Assert.True(slot.IsClosed && !slot.IsOuterContour);
        Assert.InRange(slot.MinXMm, 159.9, 160.1);
        Assert.InRange(slot.MaxXMm, 189.9, 190.1);
        Assert.InRange(slot.PerimeterMm, 79.5, 80.5);
        Assert.All(slot.Points, p =>
        {
            Assert.InRange(p.PositionMm.Z, 19.95, 20.05);
            Assert.True(p.SurfaceNormal.Z > 0.999);
            Assert.True(Math.Abs(p.BevelAngleDeg) <= 0.1);
        });

        // Non-rectangular L-shaped cutout at X in [270, 294] on +Z outer wall (24x20 outer minus 14x12 corner).
        Assert.True(cutout.IsClosed && !cutout.IsOuterContour);
        Assert.InRange(cutout.MinXMm, 269.9, 270.1);
        Assert.InRange(cutout.MaxXMm, 293.9, 294.1);
        Assert.InRange(cutout.PerimeterMm, 87.5, 88.5); // perimeter of 24x20 L-shape is 2*(24+20) = 88 mm
        Assert.All(cutout.Points, p =>
        {
            Assert.InRange(p.PositionMm.Z, 19.95, 20.05);
            Assert.True(p.SurfaceNormal.Z > 0.999);
            Assert.True(Math.Abs(p.BevelAngleDeg) <= 0.1);
        });
    }

    [Fact]
    public void Synthetic_channel_with_web_hole_extracts_single_InnerHole_and_open_end_cuts()
    {
        using Shape solid = BuildDrilledChannelAlongX();
        var input = new ExportPartInput("DrilledChan#1", "synthetic", StartMm: 0.0, ExpectedLengthMm: 300.0);

        ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
            solid, input, "Channel", 80.0, 45.0, 8.0);

        LogResult("Synthetic DrilledChannel", res);
        Assert.Empty(res.Warnings);
        AssertAllSamplesValid(res);

        Assert.Equal(3, res.Contours.Length);
        ExtractedContour left = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutLeft);
        ExtractedContour right = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutRight);
        ExtractedContour hole = Assert.Single(res.Contours, c => c.Kind == ContourKind.InnerHole);

        Assert.False(left.IsClosed);
        Assert.False(right.IsClosed);
        Assert.True(hole.IsClosed && !hole.IsOuterContour);
        Assert.InRange(hole.MinXMm, 143.9, 144.1);
        Assert.InRange(hole.MaxXMm, 155.9, 156.1);
        Assert.InRange(hole.PerimeterMm, 37.2, 38.2); // 12*pi = 37.70 mm
        Assert.All(hole.Points, p =>
        {
            Assert.InRange(p.PositionMm.Z, 22.45, 22.55);
            Assert.True(p.SurfaceNormal.Z > 0.999);
            Assert.True(Math.Abs(p.BevelAngleDeg) <= 0.1);
        });
    }

    // ============================================================ synthetic solid helpers (canonical +X frame)

    private static SketchCurveChain2d Polygon2d(params (double X, double Y)[] pts)
    {
        var curves = new List<SketchCurve2d>(pts.Length);
        for (int i = 0; i < pts.Length; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % pts.Length];
            curves.Add(SketchCurve2d.Segment(new SketchPoint2d(a.X, a.Y), new SketchPoint2d(b.X, b.Y)));
        }

        return SketchCurveChain2d.Create(curves, requireClosed: true, tolerance: 1e-7);
    }

    private static SketchCurveChain2d Circle2d(double cx, double cy, double r) =>
        SketchCurveChain2d.Create(
            new[] { SketchCurve2d.Circle(new SketchPoint2d(cx, cy), r) },
            requireClosed: true,
            tolerance: 1e-7);

    /// <summary>Rotates a +Z extruded solid so its extrusion axis maps onto +X: (x, y, z) -> (z, y, -x).</summary>
    private static Shape RotateZAxisToXAxis(Shape solidAlongZ)
    {
        using GpTrsf rotY = GpTrsf.Create(0, 0, 0, 0, 1, 0, Math.PI / 2.0);
        return solidAlongZ.Transformed(rotY);
    }

    private static Shape BuildDrilledPipeAlongX(double odMm, double wallMm, double lengthMm, double holeRadiusMm, double holeXMm)
    {
        using Shape pipeZ = SketchProfile2d.Create(
                Circle2d(0, 0, odMm / 2.0),
                new[] { Circle2d(0, 0, (odMm / 2.0) - wallMm) },
                1e-7)
            .Extrude(SketchPlane.XY, lengthMm);
        using Shape pipeX = RotateZAxisToXAxis(pipeZ);

        // Drill along Z through both +Z and -Z walls at X = holeXMm.
        using Shape drill = ShapeFactory.CreateCylinder(holeRadiusMm, odMm * 4.0);
        using GpTrsf shift = GpTrsf.Create(holeXMm, 0.0, -odMm * 2.0);
        using Shape placedDrill = drill.Transformed(shift);
        return pipeX.Cut(placedDrill);
    }

    private static Shape BuildFeaturedSquareTubeAlongX()
    {
        const double side = 40.0, wall = 4.0, length = 400.0;
        double h = side / 2.0;
        double ih = h - wall;

        using Shape tubeZ = SketchProfile2d.Create(
                Polygon2d((-h, -h), (h, -h), (h, h), (-h, h)),
                new[] { Polygon2d((-ih, -ih), (ih, -ih), (ih, ih), (-ih, ih)) },
                1e-7)
            .Extrude(SketchPlane.XY, length);
        using Shape tubeX = RotateZAxisToXAxis(tubeZ);

        // 1) Ø10 circular through-hole through +Z top wall only (Z in [10, 30]) at X = 80, Y = 0.
        using Shape holeToolRaw = ShapeFactory.CreateCylinder(5.0, 20.0);
        using GpTrsf holeTrsf = GpTrsf.Create(80.0, 0.0, 10.0);
        using Shape holeTool = holeToolRaw.Transformed(holeTrsf);
        using Shape withHole = tubeX.Cut(holeTool);

        // 2) Off-center 30 x 10 rectangular slot at X in [160, 190], Y in [-2, +8] through +Z top wall.
        using Shape slotTool = SketchProfile2d.Create(
                Polygon2d((160.0, -2.0), (190.0, -2.0), (190.0, 8.0), (160.0, 8.0)),
                null,
                1e-7)
            .Extrude(SketchPlane.XY, 20.0);
        using GpTrsf slotRaise = GpTrsf.Create(0.0, 0.0, 10.0);
        using Shape slotPlaced = slotTool.Transformed(slotRaise);
        using Shape withSlot = withHole.Cut(slotPlaced);

        // 3) L-shaped cutout at X in [270, 294], Y in [-10, +10] (24x20 outer minus 14x12 inner corner).
        using Shape lTool = SketchProfile2d.Create(
                Polygon2d(
                    (270.0, -10.0), (294.0, -10.0), (294.0, -2.0),
                    (280.0, -2.0), (280.0, 10.0), (270.0, 10.0)),
                null,
                1e-7)
            .Extrude(SketchPlane.XY, 20.0);
        using Shape lPlaced = lTool.Transformed(slotRaise);
        return withSlot.Cut(lPlaced);
    }

    private static Shape BuildDrilledChannelAlongX()
    {
        // Channel 80 (Y) x 45 (Z) x 8 wall, web at +Z (Z = +22.5), mouth at -Z (Z = -22.5), X in [0, 300].
        // Before RotateZAxisToXAxis: (x, y, z) -> (z, y, -x), so sketch X = -Z_final, sketch Y = Y_final.
        const double length = 300.0;
        using Shape chanZ = SketchProfile2d.Create(
                Polygon2d(
                    (-22.5, -40.0), (-22.5, 40.0), (22.5, 40.0), (22.5, 32.0),
                    (-14.5, 32.0), (-14.5, -32.0), (22.5, -32.0), (22.5, -40.0)),
                null,
                1e-7)
            .Extrude(SketchPlane.XY, length);
        using Shape chanX = RotateZAxisToXAxis(chanZ);

        // Ø12 through-hole through web (+Z wall: Z in [14.5, 22.5]) at X = 150, Y = 0.
        using Shape drill = ShapeFactory.CreateCylinder(6.0, 20.0);
        using GpTrsf shift = GpTrsf.Create(150.0, 0.0, 10.0);
        using Shape placedDrill = drill.Transformed(shift);
        return chanX.Cut(placedDrill);
    }

    [Fact]
    public void Synthetic_stepped_end_and_30deg_bevel_square_tubes_extract_exact_end_geometry()
    {
        // Stepped-end 40x40x4 square tube from Gap5Solids (rotated to canonical +X frame).
        using (Shape steppedZ = Gap5Solids.SteppedEndSquareTube())
        using (Shape steppedX = RotateZAxisToXAxis(steppedZ))
        {
            var input = new ExportPartInput("SteppedSq#1", "synthetic", StartMm: 0.0, ExpectedLengthMm: 200.0);
            ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
                steppedX, input, "Square", 40.0, 40.0, 4.0);

            LogResult("Synthetic SteppedEndSquareTube", res);
            Assert.Empty(res.Warnings);
            AssertAllSamplesValid(res);

            Assert.Equal(2, res.Contours.Length);
            ExtractedContour left = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutLeft);
            ExtractedContour right = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutRight);
            Assert.True(left.IsClosed && right.IsClosed);
            Assert.InRange(left.MaxXMm - left.MinXMm, 0.0, 0.05);
            // Right end has a 15 mm step notch -> wraps all the way around with 15 mm axial span.
            Assert.InRange(right.MinXMm, 184.9, 185.1);
            Assert.InRange(right.MaxXMm, 199.9, 200.1);
        }

        // 30° bevelled 40x40x4 square tube from Gap5Solids (rotated to canonical +X frame).
        using (Shape bevelZ = Gap5Solids.BevelledSquareTube())
        using (Shape bevelX = RotateZAxisToXAxis(bevelZ))
        {
            var input = new ExportPartInput("Bevel30Sq#1", "synthetic", StartMm: 0.0, ExpectedLengthMm: 200.0);
            ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
                bevelX, input, "Square", 40.0, 40.0, 4.0);

            LogResult("Synthetic BevelledSquareTube (30°)", res);
            Assert.Empty(res.Warnings);
            AssertAllSamplesValid(res);

            Assert.Equal(2, res.Contours.Length);
            ExtractedContour right = Assert.Single(res.Contours, c => c.Kind == ContourKind.EndCutRight);
            double maxBevel = right.Points.Max(p => Math.Abs(p.BevelAngleDeg));
            Assert.InRange(maxBevel, 29.5, 30.5);
        }
    }

    [Fact]
    public void All_approved_multi_family_STEP_fixtures_extract_clean_end_cuts_with_zero_warnings()
    {
        var fixtures = new (string Family, string RelPath, double LengthMm, double W, double H, double Wall, bool Closed)[]
        {
            // Round pipes
            ("RoundPipe", Path.Combine("32x2TubeProfileFrame", "naming", "STEP", "P2-32x2-TubeProfile.step"), 482.0, 32, 32, 2, true),
            // Square tubes (40x40x4 + 45x45x2)
            ("Square", Path.Combine("40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP", "P3-40x40x4 x 4.step"), 1320.0, 40, 40, 4, true),
            ("Square", Path.Combine("40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP", "P4-40x40x4 x 2.step"), 1040.0, 40, 40, 4, true),
            ("Square", Path.Combine("40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP", "P7-40x40x4 x 4.step"), 500.0, 40, 40, 4, true),
            ("Square", Path.Combine("45x45x2SquareTubeFrame", "naming", "STEP", "P1-45x45x2.step"), 345.0, 45, 45, 2, true),
            // Rectangular tubes (various miters)
            ("RectangularTube", Path.Combine("60x40x3.2RectangularTubeStairChasisParts", "naming", "STEP", "P2-40x60x3.2 x 2.step"), 4368.0, 60, 40, 3.2, true),
            ("RectangularTube", Path.Combine("60x40x3.2RectangularTubeStairChasisParts", "naming", "STEP", "P3-40x60x3.2 x 2.step"), 1480.2, 60, 40, 3.2, true),
            ("RectangularTube", Path.Combine("60x40x3.2RectangularTubeStairChasisParts", "naming", "STEP", "P4-40x60x3.2 x 2.step"), 4039.1, 60, 40, 3.2, true),
            ("RectangularTube", Path.Combine("60x40x3.2RectangularTubeStairChasisParts", "naming", "STEP", "P5-40x60x3.2 x 2.step"), 4298.2, 60, 40, 3.2, true),
            // Channels (all 4 parts)
            ("Channel", Path.Combine("U profile - 80x8", "STEP", "P2-C channel 80 X 8 x 890.step"), 890.0, 80, 45, 8, false),
            ("Channel", Path.Combine("U profile - 80x8", "STEP", "P3-C channel 80 X 8 x 1590.step"), 1590.0, 80, 45, 8, false),
            ("Channel", Path.Combine("U profile - 80x8", "STEP", "P4-C channel 80 X 8 x 1700.step"), 1700.0, 80, 45, 8, false),
            // Angles (all 4 poses)
            ("Angle", Path.Combine("L Profile", "STEP", "P2-L L110X110X9(1)[1].step"), 1020.0, 110, 110, 9, false),
            ("Angle", Path.Combine("L Profile", "STEP", "P3-L L110X110X9(1)[2].step"), 1720.0, 110, 110, 9, false),
            ("Angle", Path.Combine("L Profile", "STEP", "P4-L L110X110X9(1)[8].step"), 1300.0, 110, 110, 9, false),
            // I-Beams (remaining parts)
            ("IBeam", Path.Combine("I Profile", "STEP", "P2-Hea HE100A(1)[2].step"), 1600.0, 100, 96, 8, false),
            ("IBeam", Path.Combine("I Profile", "STEP", "P4-Hea HE100A(1)[7].step"), 1357.735, 100, 96, 8, false),
        };

        foreach (var fx in fixtures)
        {
            string fullPath = Path.Combine(RepoRoot(), "TestFiles", fx.RelPath);
            Assert.True(File.Exists(fullPath), $"Missing fixture: {fullPath}");

            string id = Path.GetFileNameWithoutExtension(fullPath);
            var input = new ExportPartInput(id, fullPath, StartMm: 25.0, ExpectedLengthMm: fx.LengthMm);
            using ExportPartOutcome placed = PartExporter.LoadAndFrame(input);
            Assert.True(placed.Failure is null, $"{id}: LoadAndFrame failed: {placed.Failure}");

            ExtractedPartContours res = LaserContourExtractor.ExtractPartContours(
                placed.Shape!, input, fx.Family, fx.W, fx.H, fx.Wall);

            LogResult($"{fx.Family}:{id}", res);
            Assert.Empty(res.Warnings);
            AssertAllSamplesValid(res);
            Assert.Contains(res.Contours, c => c.Kind == ContourKind.EndCutLeft && c.IsClosed == fx.Closed);
            Assert.Contains(res.Contours, c => c.Kind == ContourKind.EndCutRight && c.IsClosed == fx.Closed);
        }
    }
}
