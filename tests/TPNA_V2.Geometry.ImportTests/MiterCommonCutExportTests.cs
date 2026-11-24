using OcctSharp;
using TPNA_V2.Geometry.Export;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// Fast synthetic CAD verification for Phase 6: two 45°-mitered 60x40x4 rectangular tubes exported
/// via <see cref="PartExporter.WriteStock"/> with <c>IsReversed = true</c> and
/// <c>AllowedOverlapBeforeMm = 60</c> recover the triangular miter overlap while having ZERO 3D
/// pairwise intersection volume in the exported STEP compound.
/// </summary>
[Collection(RealFixtureCollection.Name)]
public sealed class MiterCommonCutExportTests : IDisposable
{
    private readonly ImportTestFiles files = new();

    public void Dispose() => files.Dispose();

    [Fact]
    public void PartExporter_writes_two_45deg_mitered_tubes_with_reversed_mate_and_zero_3d_collision()
    {
        const double wide = 60.0;
        const double thin = 40.0;
        const double wall = 4.0;
        const double length = 500.0;
        const double kerf = 2.0;

        string partStep = files.At("trapezoid-60x40x4-45deg.step");
        using (Shape trapezoid = BuildTrapezoidMiterTube(wide, thin, wall, length))
        {
            Assert.True(ParametricSectionReader.TryRead(trapezoid, out _, out string? paramWhy), paramWhy);
            ShapeExchange.WriteStep(trapezoid, partStep);
        }

        // Miter flare across the 60 mm wide face at 45 deg is 60 mm.
        // Axial kerf for a 2 mm blade at 45 deg is 2 / cos(45 deg) = 2.828427 mm.
        double axialKerf = kerf / Math.Cos(45.0 * Math.PI / 180.0);
        double secondStartMm = length - wide + axialKerf; // 242.828427 mm (< 300 mm!)

        var items = new[]
        {
            new ExportPartInput("M#1", partStep, StartMm: 0, ExpectedLengthMm: length, IsReversed: false, AllowedOverlapBeforeMm: 0),
            new ExportPartInput("M#2", partStep, StartMm: secondStartMm, ExpectedLengthMm: length, IsReversed: true, AllowedOverlapBeforeMm: wide),
        };

        string stockStep = files.At("miter_stock_001.step");
        ExportStockOutcome outcome = PartExporter.WriteStock(1, "MITER", stockStep, items, stockLengthMm: 6000.0);

        Assert.Null(outcome.FailureReason);
        Assert.Equal(ExportStockOutcome.Written, outcome.Status);
        Assert.Equal(2, outcome.SolidCount);
        Assert.True(File.Exists(stockStep));

        // Total axial span recovers the triangular miter overlap (542.828 mm instead of 600+ mm).
        Assert.Equal(0.0, outcome.BBoxXMin, 2);
        Assert.Equal(secondStartMm + length, outcome.BBoxXMax, 2);
        Assert.Equal(wide, outcome.BBoxYMax - outcome.BBoxYMin, 2);
        Assert.Equal(thin, outcome.BBoxZMax - outcome.BBoxZMin, 2);

        // Re-open the exported STEP compound and prove ZERO 3D pairwise intersection volume!
        using Shape compound = ShapeExchange.ReadStep(stockStep);
        Shape[] solids = compound.GetSubShapes(ShapeKind.Solid);
        Assert.Equal(2, solids.Length);
        try
        {
            Assert.True(VolumeOf(solids[0]) > 1000.0, "solid 0 should have positive tube volume");
            Assert.Equal(VolumeOf(solids[0]), VolumeOf(solids[1]), 1);

            using Shape common = solids[0].Common(solids[1]);
            double intersectionVolume = VolumeOf(common);
            Assert.True(
                intersectionVolume <= 1e-6,
                $"Expected zero 3D intersection between reversed miter-mated solids, got {intersectionVolume:F6} mm^3");
        }
        finally
        {
            foreach (Shape s in solids)
                s.Dispose();
        }
    }

    /// <summary>
    /// Builds a 60x40x4 rectangular tube extruded along +Z (0..length), with symmetric 45° miters
    /// cut across the wide (X) face at both ends (trapezoid shape /___\ in the Z-X plane):
    /// at X = -wide/2 the tube spans [0, length]; at X = +wide/2 it spans [wide, length - wide].
    /// </summary>
    private static Shape BuildTrapezoidMiterTube(double wide, double thin, double wall, double length)
    {
        using Shape outerBox = ShapeFactory.CreateBox(wide, thin, length)
            .Transformed(ShapeTransform.CreateTranslation(-wide / 2, -thin / 2, 0));
        using Shape innerBox = ShapeFactory.CreateBox(wide - 2 * wall, thin - 2 * wall, length + 20)
            .Transformed(ShapeTransform.CreateTranslation(-(wide / 2 - wall), -(thin / 2 - wall), -10));
        using Shape rawTube = outerBox.Cut(innerBox);

        // Top 45 deg miter plane: z = (length - wide/2) - x, so at x = -wide/2 => z = length
        // and at x = +wide/2 => z = length - wide. Overshoot the cutting prism past +x and +z
        // to avoid coplanar boolean tangencies.
        double topAtRightOver = length - 2.0 * wide; // at x = +1.5*wide
        using Shape topWedge = Prism(new[]
        {
            new GpPoint(-wide / 2, -thin, length),
            new GpPoint(1.5 * wide, -thin, length + wide),
            new GpPoint(1.5 * wide, -thin, topAtRightOver),
        }, GpVec.Create(0, 2 * thin, 0));

        // Bottom 45 deg miter plane: z = wide/2 + x, so at x = -wide/2 => z = 0
        // and at x = +wide/2 => z = wide.
        double bottomAtRightOver = 2.0 * wide; // at x = +1.5*wide
        using Shape bottomWedge = Prism(new[]
        {
            new GpPoint(-wide / 2, -thin, 0),
            new GpPoint(1.5 * wide, -thin, bottomAtRightOver),
            new GpPoint(1.5 * wide, -thin, -wide),
        }, GpVec.Create(0, 2 * thin, 0));

        using Shape afterTop = rawTube.Cut(topWedge);
        return afterTop.Cut(bottomWedge);
    }

    private static Shape Prism(IReadOnlyList<GpPoint> polygon, GpVec direction)
    {
        using Shape wire = ShapeFactory.CreatePolygonWire(polygon, close: true);
        using Shape face = ShapeFactory.CreatePlanarFace(wire);
        return face.Extrude(direction);
    }

    private static double VolumeOf(Shape shape)
    {
        if (shape.GetSubShapes(ShapeKind.Solid).Length == 0)
            return 0;
        double mass = shape.InspectProperties(InspectionPropertyKind.Volume).Mass;
        return double.IsFinite(mass) ? Math.Abs(mass) : 0;
    }
}
